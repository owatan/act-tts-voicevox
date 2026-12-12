using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using ActVoicevox;
using Advanced_Combat_Tracker;

internal static class Tests
{
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    private static void WaveTests()
    {
        var memory = new MemoryStream();
        var w = new BinaryWriter(memory);
        w.Write(0x46464952); w.Write(40036); w.Write(0x45564157); w.Write(0x20746d66); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(24000); w.Write(48000);
        w.Write((short)2); w.Write((short)16); w.Write(0x61746164); w.Write(40000);
        var data = new byte[40000];
        new Random(42).NextBytes(data);
        w.Write(data);
        memory.Position = 0;
        var played = new MemoryStream();
        bool early = false;
        var result = Wave.Read(memory, (b, offset, count) => {
            if (memory.Position < memory.Length) early = true;
            played.Write(b, offset, count);
        }, CancellationToken.None);
        Check(early && result.SequenceEqual(data) && played.ToArray().SequenceEqual(data), "incremental PCM");
        memory.Position = 0;
        memory.SetLength(memory.Length - 1);
        try { Wave.Read(memory, null, CancellationToken.None); throw new Exception("truncated accepted"); }
        catch (EndOfStreamException) { Console.WriteLine("PASS truncated WAV rejected"); }
    }

    private sealed class Fake : ISynthesis, IAudio
    {
        internal int Calls, Writes;
        internal readonly List<string> Spoken = new List<string>();
        internal readonly ManualResetEvent Entered = new ManualResetEvent(false);
        internal readonly ManualResetEvent Continue = new ManualResetEvent(false);
        internal readonly ManualResetEvent Released = new ManualResetEvent(false);
        public void Open() {}
        public void Drain(CancellationToken stop) {}
        public void Dispose() { Released.Set(); }
        public void Write(byte[] data, int offset, int count) { Writes++; }
        public void Initialize(CancellationToken stop) {}
        public byte[] Speak(string text, Action<byte[], int, int> output, CancellationToken stop)
        {
            Calls++;
            Spoken.Add(text);
            if (text == "hold")
            {
                Entered.Set();
                WaitHandle.WaitAny(new[] { Continue, stop.WaitHandle });
                stop.ThrowIfCancellationRequested();
            }
            if (text == "offline") throw new IOException("offline");
            var pcm = new byte[2];
            if (output != null) output(pcm, 0, 2);
            if (text == "partial") throw new EndOfStreamException();
            return pcm;
        }
    }

    private static void SpeechTests()
    {
        var cache = new AudioCache();
        for (int i = 0; i < 300; i++) cache.Add(i.ToString(), new byte[1]);
        Check(cache.Count == 256 && cache.Get("0") == null, "cache item limit");
        var large = new byte[8 * 1024 * 1024];
        cache.Add("a", large);
        cache.Add("b", large);
        cache.Add("c", large);
        Check(cache.Count == 2 && cache.Get("a") == null, "cache byte limit");

        var fake = new Fake();
        var logs = new List<string>();
        var fallbacks = new List<string>();
        var ready = new ManualResetEvent(false);
        var done = new ManualResetEvent(false);
        using (var speech = new Speech(new Settings { Phrases = "予習\n予習" }, fake, fake, fallbacks.Add, line => {
            logs.Add(line);
            if (logs.Count == 1) ready.Set();
            if (logs.Count == 7) done.Set();
        }))
        {
            Check(ready.WaitOne(2000), "warmup");
            foreach (string text in new[] { " 予習 ", "初回", "初回", "offline", "partial" }) speech.Enqueue(text);
            Check(done.WaitOne(2000) && fake.Calls == 4 && fake.Writes == 4 &&
                fallbacks.SequenceEqual(new[] { "offline" }), "preload, reuse, fallback, no replay after partial audio");
        }
        Check(fake.Released.WaitOne(1000), "worker stopped");
        var slow = new Fake();
        var finished = new ManualResetEvent(false);
        using (var speech = new Speech(new Settings { Phrases = "" }, slow, slow, null, line => {
            if (slow.Writes == 6) finished.Set();
        }))
        {
            speech.Enqueue("hold");
            Check(slow.Entered.WaitOne(1000), "worker started");
            for (int i = 0; i < 7; i++) speech.Enqueue(i.ToString());
            slow.Continue.Set();
            Check(finished.WaitOne(1500) && string.Join(",", slow.Spoken) == "hold,2,3,4,5,6",
                "burst keeps newest five pending calls in order");
        }
        var blocked = new Fake();
        using (var speech = new Speech(new Settings { Phrases = "" }, blocked, blocked, fallbacks.Add, line => { }))
        {
            speech.Enqueue("hold");
            Check(blocked.Entered.WaitOne(1000), "in-flight synthesis");
            speech.Enqueue("queued");
        }
        Check(blocked.Released.WaitOne(1000) && blocked.Writes == 0 && fallbacks.Count == 1,
            "disable cancels active and pending speech without fallback");
    }

    private static void StartupTests()
    {
        Settings saved = null;
        int writes = 0, applies = 0, previews = 0;
        using (var panel = new PanelView(new Settings(), value => { saved = value; writes++; },
            (value, force) => applies++, text => { if (saved.Phrases == "試聴前" && applies == writes) previews++; },
            () => true))
        {
            var grid = (TableLayoutPanel)panel.Controls[0];
            var controls = grid.Controls.OfType<FlowLayoutPanel>().SelectMany(row => row.Controls.Cast<Control>()).ToList();
            var start = controls.OfType<CheckBox>().Single(box => box.Text.Contains("自動起動"));
            var wipe = controls.OfType<CheckBox>().Single(box => box.Text.Contains("End Encounter"));
            var browse = controls.OfType<Button>().Single(button => button.Text.Contains("参照"));
            Check(writes == 0 && !start.Checked && !wipe.Checked && !browse.Enabled, "no settings writes on load");
            start.Checked = true;
            Check(writes == 1 && saved.AutoStartVoicevox && !saved.EndEncounterOnWipe && browse.Enabled, "auto-save startup immediately");
            start.Checked = false;
            wipe.Checked = true;
            Check(writes == 3 && !saved.AutoStartVoicevox && saved.EndEncounterOnWipe && !browse.Enabled, "auto-save end encounter immediately");
            var styles = controls.OfType<ComboBox>().Single();
            styles.Items.Add(new Style { Id = 8, Title = "Test" });
            styles.SelectedIndex = 1;
            Check(writes == 4 && saved.Style == 8 && applies == writes, "speaker selected and applied immediately");
            var phrases = controls.OfType<TextBox>().Single(box => box.Multiline);
            var speed = controls.OfType<NumericUpDown>().Single(number => number.Value == 1.15m);
            speed.Value = 1.2m;
            speed.Value = 1.3m;
            phrases.Text = "散";
            phrases.Text = "散開";
            Check(writes == 4, "typing does not save every keystroke");
            var watch = Stopwatch.StartNew();
            while (writes == 4 && watch.ElapsedMilliseconds < 2000) { Application.DoEvents(); Thread.Sleep(10); }
            Check(writes == 5 && saved.Phrases == "散開" && saved.Speed == 1.3m && applies == writes,
                "debounced text and numeric auto-save");
            phrases.Text = "試聴前";
            var preview = controls.OfType<Button>().Single(button => button.Text.Contains("試聴"));
            typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(preview, new object[] { EventArgs.Empty });
            Check(writes == 6 && previews == 1, "apply pending edits before preview");
            phrases.Text = "終了直前";
        }
        Check(writes == 7 && applies == 6 && saved.Phrases == "終了直前", "flush on close without restarting audio");
        bool fail = true;
        Settings retried = null;
        using (var panel = new PanelView(new Settings(), value => {
            if (fail) throw new IOException("test write failure");
            retried = value;
        }, (value, force) => { }, text => { }, () => true))
        {
            var controls = panel.Controls[0].Controls.OfType<FlowLayoutPanel>()
                .SelectMany(row => row.Controls.Cast<Control>()).ToList();
            var port = controls.OfType<NumericUpDown>().Single(number => number.Maximum == 65535);
            port.Text = "50025";
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 800) { Application.DoEvents(); Thread.Sleep(10); }
            Check(controls.OfType<Label>().Any(item => item.Text.Contains("test write failure")),
                "numeric keyboard edit triggers save and reports failure");
            fail = false;
            controls.OfType<CheckBox>().Single(box => box.Text.Contains("End Encounter")).Checked = true;
            Check(retried != null && retried.Port == 50025 && retried.EndEncounterOnWipe,
                "failed edits retained for next save");
        }
        int launches = 0;
        VoicevoxStartup.EnsureReady(() => true, () => false, () => launches++, CancellationToken.None);
        int probes = 0;
        VoicevoxStartup.EnsureReady(() => ++probes == 2, () => true, () => launches++, CancellationToken.None);
        Check(launches == 0, "running engine or starting editor is reused");
        VoicevoxStartup.EnsureReady(() => launches > 0, () => false, () => launches++, CancellationToken.None);
        Check(launches == 1, "launch once, wait for engine");
        var stop = new CancellationTokenSource();
        stop.Cancel();
        try { VoicevoxStartup.EnsureReady(() => false, () => false, () => launches++, stop.Token); }
        catch (OperationCanceledException) { }
        Check(launches == 1, "cancel prevents launch");
        var found = VoicevoxStartup.FindExecutable();
        if (found != "") Check(File.Exists(found), "installed VOICEVOX detected");

        var fake = new Fake();
        var fallback = new ManualResetEvent(false);
        var ready = new ManualResetEvent(false);
        using (var speech = new Speech(new Settings { Phrases = "" }, fake, fake, text => fallback.Set(),
            line => { if (line.StartsWith("準備完了")) ready.Set(); },
            token => fake.Continue.WaitOne(3000)))
        {
            speech.Enqueue("起動待ち");
            Check(fallback.WaitOne(1500) && fake.Calls == 0, "fallback while editor starts");
            fake.Continue.Set();
            Check(ready.WaitOne(1500), "initialize after editor ready");
        }
    }

    private static void WipeTests(FormActMain host)
    {
        const uint me = 0x10FF0001, ally = 0x10FF0002;
        var both = new HashSet<uint> { me, ally };
        var self = new { ID = me, PartyType = "Party", CurrentHP = 0u, MaxHP = 500u };
        var live = new { ID = ally, PartyType = "Party", CurrentHP = 1u, MaxHP = 600u };
        var fallen = new { ID = ally, PartyType = "Party", CurrentHP = 0u, MaxHP = 600u };
        var unknown = new { ID = ally, PartyType = "Party", CurrentHP = 0u, MaxHP = 0u };
        var outside = new { ID = 0x10FF0003u, PartyType = "Alliance", CurrentHP = 1u, MaxHP = 700u };
        Check(PartyHealth.AllDead(me, ally, both, new[] { self, fallen, outside }) &&
            !PartyHealth.AllDead(me, me, both, new[] { self, live }) &&
            !PartyHealth.AllDead(me, me, both, new[] { self, unknown }) &&
            !PartyHealth.AllDead(me, me, both, new[] { self }) &&
            !PartyHealth.AllDead(me, me, null, new[] { self }), "only a complete dead party qualifies");

        host.ActiveZone = (ZoneData)FormatterServices.GetUninitializedObject(typeof(ZoneData));
        Func<EncounterData> encounter = () => (EncounterData)FormatterServices.GetUninitializedObject(typeof(EncounterData));
        host.ActiveZone.ActiveEncounter = encounter();
        int ends = 0;
        var jobs = new Queue<Action>();
        bool dead = false;
        Func<string, LogLineEventArgs> log = text => new LogLineEventArgs(text, 0, DateTime.Now, "", true);
        var reset = log("[17:23:28.678] Director 21:80034E6C:40000005:00:00:00:00");
        var raw = log("33|2026-12-12T12:34:56.000+09:00|80034E6C|4000000F|00|00|00|00|hash");
        using (var monitor = new WipeMonitor(host, jobs.Enqueue, () => ends++,
            (id, roster) => dead && id == ally && both.SetEquals(roster), 0))
        {
            host.InCombat = false;
            monitor.Read(false, reset);
            host.InCombat = true;
            monitor.Read(true, reset);
            monitor.Read(false, log("[17:23:28.678] ChatLog 00:0038::21:80034E6C:40000005:00"));
            monitor.Read(false, log("21:80034E6C:40000003:00"));
            monitor.Read(false, log("21:80034E6C:40000011:00"));
            monitor.Read(false, log("[17:23:28.678] PartyList 0B:2:10FF0001:10FF0002"));
            monitor.Read(false, log("25|timestamp|10FF0003|other|40000001|boss|hash"));
            Check(jobs.Count == 0, "ignore import, idle, chat, clear, barrier and non-party death");
            monitor.Read(false, log("[17:23:28.678] Death 19:10FF0002:Test:40000001:Boss"));
            jobs.Dequeue()();
            Check(ends == 0, "one party member dies");
            monitor.Read(false, reset);
            host.ActiveZone.ActiveEncounter = encounter();
            jobs.Dequeue()();
            Check(ends == 0, "new encounter protected");
            dead = true;
            monitor.Read(false, log("25|timestamp|10FF0002|Test|40000001|boss|hash"));
            jobs.Dequeue()();
            Check(ends == 1, "party wipe triggers end");
            monitor.Read(false, raw);
            jobs.Dequeue()();
            Check(ends == 1, "duplicate wipe suppressed");
        }
        foreach (var line in new[] { reset, raw })
        {
            using (var monitor = new WipeMonitor(host, jobs.Enqueue, () => ends++, (id, roster) => false, 0))
            {
                monitor.Read(false, line);
                jobs.Dequeue()();
                monitor.Read(false, line);
            }
            jobs.Dequeue()();
        }
        Check(ends == 3, "director reset in both formats, pending end cancelled on disable");
        host.InCombat = false;
    }

    // Run the actual plugin with ACT's delegate fields, without starting the parser or reading user config.
    private static void PluginTests()
    {
        var host = (FormActMain)FormatterServices.GetUninitializedObject(typeof(FormActMain));
        GC.SuppressFinalize(host);
        var dir = new DirectoryInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-config"));
        dir.CreateSubdirectory("Config");
        typeof(FormActMain).GetField("<AppDataFolder>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(host, dir);
        ActGlobals.oFormActMain = host;
        WipeTests(host);
        var config = new Settings { Port = 1, Phrases = "テスト", Speed = 1.25m };
        var json = new JavaScriptSerializer();
        var legacy = json.Deserialize<Settings>("{\"Style\":8}");
        Check(!legacy.AutoStartVoicevox && !legacy.EndEncounterOnWipe && legacy.Style == 8, "legacy settings preserved, opt-in defaults");
        var both = json.Deserialize<Settings>(json.Serialize(new Settings { AutoStartVoicevox = true,
            EndEncounterOnWipe = true, VoicevoxPath = @"D:\Apps\VOICEVOX.exe" }));
        Check(both.AutoStartVoicevox && both.EndEncounterOnWipe && both.VoicevoxPath == @"D:\Apps\VOICEVOX.exe",
            "startup path and options round trip");
        string file = Path.Combine(dir.FullName, "Config", "ActVoicevox.json");
        File.WriteAllText(file, json.Serialize(config));
        Check(json.Deserialize<Settings>(File.ReadAllText(file)).Speed == 1.25m, "settings round trip");
        var called = new ManualResetEvent(false);
        FormActMain.PlayTtsDelegate original = text => called.Set();
        host.PlayTtsMethod = original;
        var plugin = new Plugin();
        var logEvent = typeof(FormActMain).GetField("OnLogLineRead", BindingFlags.Instance | BindingFlags.NonPublic);
        using (var tab = new TabPage())
        using (var label = new Label())
        {
            plugin.InitPlugin(tab, label);
            Check(logEvent.GetValue(host) == null, "no log subscriber when disabled");
            Check(host.PlayTtsMethod != original && tab.Controls.Count == 1, "ACT plugin initialized");
            host.PlayTtsMethod("テスト");
            Check(called.WaitOne(6000), "unreachable engine uses original ACT delegate");
            var field = typeof(Plugin).GetField("speech", BindingFlags.Instance | BindingFlags.NonPublic);
            var worker = (Speech)field.GetValue(plugin);
            var controls = tab.Controls[0].Controls[0].Controls.OfType<FlowLayoutPanel>()
                .SelectMany(row => row.Controls.Cast<Control>()).ToList();
            controls.OfType<CheckBox>().Single(box => box.Text.Contains("End Encounter")).Checked = true;
            controls.OfType<CheckBox>().Single(box => box.Text.Contains("元の TTS")).Checked = false;
            Check(worker == field.GetValue(plugin) && !worker.FallbackEnabled && logEvent.GetValue(host) != null,
                "fallback and wipe options apply without restarting speech");
            var updated = json.Deserialize<Settings>(File.ReadAllText(file));
            Check(updated.EndEncounterOnWipe && !updated.Fallback, "options persisted to ACT settings file");
            controls.OfType<TextBox>().Single(box => box.Multiline).Text = "最終設定";
            plugin.DeInitPlugin();
            Check(json.Deserialize<Settings>(File.ReadAllText(file)).Phrases == "最終設定", "ACT unload persists last edit");
            Check(host.PlayTtsMethod == original && tab.Controls.Count == 0, "ACT delegate restored");
            plugin.InitPlugin(tab, label);
            Check(logEvent.GetValue(host) != null, "wipe option subscribes to live logs");
            FormActMain.PlayTtsDelegate other = text => { };
            host.PlayTtsMethod = other;
            plugin.DeInitPlugin();
            Check(logEvent.GetValue(host) == null, "wipe option unsubscribed");
            Check(host.PlayTtsMethod == other, "other plugin preserved");
        }
    }

    private static void EngineTests(int port, bool audioTest)
    {
        var settings = new Settings { Port = port, Phrases = "" };
        var engine = new Engine(settings);
        var stop = CancellationToken.None;
        Check(engine.IsReady(stop), "VOICEVOX readiness probe");
        Check(engine.Styles(stop).Any(s => s.Id == 3), "style ID 3 present");
        var timer = Stopwatch.StartNew();
        engine.Initialize(stop);
        Console.WriteLine("Initialize: {0} ms", timer.ElapsedMilliseconds);
        foreach (var text in new[] { "散開", "頭割り", "全体攻撃", "右に移動", "ボスから離れて、次に四人ずつ頭割りです。" })
        {
            timer.Restart();
            long first = -1;
            int length = 0;
            var data = engine.Speak(text, (b, offset, count) => {
                if (first == -1) first = timer.ElapsedMilliseconds;
                length += count;
            }, stop);
            Console.WriteLine("{0}: first {1} ms, complete {2} ms, PCM {3} bytes", text, first, timer.ElapsedMilliseconds, length);
            Check(data.Length == length && data.Any(x => x != 0), "live PCM");
        }
        var standard = new Engine(new Settings { Port = port, Streaming = false });
        Check(standard.Speak("散開", null, stop).Length > 0, "standard synthesis");
        // Silence only the output. Do not change the query or the timing of the HTTP requests.
        IAudio device = audioTest ? (IAudio)new SilentOutput() : new Fake();
        var ready = new AutoResetEvent(false);
        string latest = "";
        using (var speech = new Speech(settings, engine, device, null, line => {
            latest = line;
            Console.WriteLine(line);
            ready.Set();
        }))
        {
            Check(ready.WaitOne(5000), "live ready");
            speech.Enqueue("散開");
            Check(ready.WaitOne(5000) && latest.StartsWith("新規合成"), "live first");
            Thread.Sleep(1500); // Measure an idle cache hit, outside the previous utterance.
            speech.Enqueue("散開");
            Check(ready.WaitOne(5000) && latest.StartsWith("キャッシュ"), "live repeat");
        }
    }

    private sealed class SilentOutput : IAudio
    {
        private readonly WaveOut audio = new WaveOut();
        public void Open() { audio.Open(); }
        public void Drain(CancellationToken stop) { audio.Drain(stop); }
        public void Write(byte[] data, int offset, int count) { audio.Write(new byte[count], 0, count); }
        public void Dispose() { audio.Dispose(); }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            WaveTests();
            StartupTests();
            SpeechTests();
            PluginTests();
            if (int.Parse(args[0]) > 0) EngineTests(int.Parse(args[0]), bool.Parse(args[1]));
            if (bool.Parse(args[1]))
            {
                using (var audio = new WaveOut())
                {
                    audio.Write(new byte[4800], 0, 4800);
                    audio.Write(new byte[2400], 0, 2400);
                    audio.Drain(new CancellationTokenSource(3000).Token);
                    audio.Write(new byte[4800], 0, 4800);
                }
                Console.WriteLine("PASS silent waveOut playback and reset");
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
