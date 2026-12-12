using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ActVoicevox
{
    // Owned by a single worker. Replacing the worker also invalidates all synthesized audio.
    internal sealed class AudioCache
    {
        private readonly Dictionary<string, byte[]> items = new Dictionary<string, byte[]>();
        private readonly Queue<string> order = new Queue<string>();
        private int bytes;
        internal int Count { get { return items.Count; } }

        internal byte[] Get(string text)
        {
            byte[] data;
            return items.TryGetValue(text, out data) ? data : null;
        }

        internal void Add(string text, byte[] pcm)
        {
            const int limit = 16 * 1024 * 1024;
            if (pcm.Length > limit || items.ContainsKey(text)) return;
            while (bytes + pcm.Length > limit || items.Count >= 256)
            {
                string oldest = order.Dequeue();
                bytes -= items[oldest].Length;
                items.Remove(oldest);
            }
            items.Add(text, pcm);
            order.Enqueue(text);
            bytes += pcm.Length;
        }
    }

    internal sealed class Speech : IDisposable
    {
        private sealed class Call
        {
            internal readonly Stopwatch Elapsed = Stopwatch.StartNew();
            internal string Text;
        }

        private readonly BlockingCollection<Call> queue = new BlockingCollection<Call>(5);
        private readonly CancellationTokenSource cancel = new CancellationTokenSource();
        private readonly ISynthesis engine;
        private readonly IAudio audio;
        private readonly Action<string> fallback;
        internal volatile bool FallbackEnabled;
        private readonly Action<string> status;
        private readonly Action<CancellationToken> startup;
        private readonly Settings settings;
        private readonly AudioCache cache = new AudioCache();
        private Stopwatch unavailable;
        private int dropped;

        internal Speech(Settings settings, ISynthesis engine, IAudio audio, Action<string> fallback, Action<string> status,
            Action<CancellationToken> startup = null)
        {
            this.settings = settings;
            this.engine = engine;
            this.audio = audio;
            this.fallback = fallback;
            FallbackEnabled = settings.Fallback;
            this.status = status;
            this.startup = startup;
            var thread = new Thread(Run) { IsBackground = true, Name = "ActVoicevox" };
            thread.Start();
        }

        internal void Enqueue(string text)
        {
            if (cancel.IsCancellationRequested || string.IsNullOrWhiteSpace(text)) return;
            var call = new Call { Text = text.Trim() };
            if (!queue.TryAdd(call))
            {
                Call old;
                if (queue.TryTake(out old)) Interlocked.Increment(ref dropped);
                if (!queue.TryAdd(call)) Interlocked.Increment(ref dropped);
            }
        }

        private void Warm(CancellationToken stop)
        {
            try
            {
                if (startup != null)
                {
                    status("VOICEVOX の起動を待っています…");
                    var starting = Task.Run(() => startup(stop), stop);
                    while (!starting.IsCompleted)
                    {
                        Call call;
                        if (queue.TryTake(out call, 100, stop))
                            UseFallback(call.Text, "VOICEVOX 起動中", stop);
                    }
                    starting.GetAwaiter().GetResult();
                    stop.ThrowIfCancellationRequested();
                    status("音声を準備しています…");
                }
                audio.Open();
                engine.Initialize(stop);
                foreach (var line in settings.Phrases.Split('\n'))
                {
                    if (queue.Count != 0 || cache.Count >= 256) break;
                    string phrase = line.Trim();
                    if (phrase.Length == 0 || cache.Get(phrase) != null) continue;
                    cache.Add(phrase, engine.Speak(phrase, null, stop));
                }
                status("準備完了　事前合成 " + cache.Count + " 件");
            }
            catch (Exception ex)
            {
                if (ex is System.Net.WebException) unavailable = Stopwatch.StartNew();
                if (!stop.IsCancellationRequested) status("準備に失敗しました。接続先を確認してください。 " + ex.Message);
            }
        }

        private void Run()
        {
            var stop = cancel.Token;
            try
            {
                Warm(stop);
                while (!stop.IsCancellationRequested)
                    Play(queue.Take(stop), stop);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { status("再生処理が停止しました。 " + ex.Message); }
            finally { audio.Dispose(); }
        }

        private void Play(Call call, CancellationToken stop)
        {
            var cached = cache.Get(call.Text);
            bool started = false;
            Action<byte[], int, int> send = (data, offset, length) =>
            {
                stop.ThrowIfCancellationRequested();
                // Synthesize the next message while the previous one is playing.
                if (!started) audio.Drain(stop);
                audio.Write(data, offset, length);
                if (started) return;
                started = true;
                status((cached == null ? "新規合成" : "キャッシュ") + "　受付から再生要求まで " +
                    call.Elapsed.ElapsedMilliseconds + " ms　待機 " + queue.Count + " 件　破棄 " + dropped + " 件");
            };

            try
            {
                if (cached != null) send(cached, 0, cached.Length);
                else if (unavailable != null && unavailable.ElapsedMilliseconds < 2000)
                    UseFallback(call.Text, "VOICEVOX 再接続待ち", stop);
                else
                {
                    cache.Add(call.Text, engine.Speak(call.Text, send, stop));
                    unavailable = null;
                }
            }
            catch (Exception ex)
            {
                if (stop.IsCancellationRequested) return;
                if (started) status("音声が途中で停止しました。 " + ex.Message);
                else
                {
                    if (ex is System.Net.WebException) unavailable = Stopwatch.StartNew();
                    UseFallback(call.Text, ex.Message, stop);
                }
            }
        }

        private void UseFallback(string text, string reason, CancellationToken stop)
        {
            if (stop.IsCancellationRequested) return;
            if (!FallbackEnabled || fallback == null) { status("読み上げ失敗　" + reason); return; }
            try
            {
                audio.Drain(stop);
                stop.ThrowIfCancellationRequested();
                fallback(text);
                status("元の TTS を使用　" + reason);
            }
            catch (Exception ex) { status("元の TTS も失敗しました。 " + ex.Message); }
        }

        public void Dispose()
        {
            cancel.Cancel();
        }
    }
}
