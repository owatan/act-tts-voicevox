using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ActVoicevox
{
    internal sealed class Settings
    {
        public int Port = 50021;
        public int Style = 3;
        public decimal Speed = 1.15m;
        public decimal Volume = 1m;
        public bool Fallback = true;
        public bool Streaming = true;
        public bool AutoStartVoicevox = false;
        public string VoicevoxPath = "";
        public bool EndEncounterOnWipe = false;
        public string Phrases = "散開\r\n頭割り\r\n全体攻撃";

        internal bool SameSpeechSettings(Settings previous)
        {
            return previous != null && Port == previous.Port && Style == previous.Style &&
                Speed == previous.Speed && Volume == previous.Volume && Streaming == previous.Streaming &&
                Phrases == previous.Phrases && AutoStartVoicevox == previous.AutoStartVoicevox &&
                (!AutoStartVoicevox || VoicevoxPath == previous.VoicevoxPath);
        }

        internal void Validate()
        {
            if (Port < 1 || Port > 65535 || Style < 0 || Speed < 0.5m || Speed > 2m ||
                Volume < 0 || Volume > 2m || Phrases == null)
                throw new InvalidDataException("設定値が範囲外です。");
        }
    }

    internal sealed class Style
    {
        internal int Id;
        internal string Title;
        public override string ToString() { return Title; }
    }

    internal interface ISynthesis
    {
        void Initialize(CancellationToken stop);
        byte[] Speak(string text, Action<byte[], int, int> output, CancellationToken stop);
    }

    internal sealed class Engine : ISynthesis
    {
        private readonly Settings settings;
        private readonly string address;
        private readonly string speaker;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private bool streaming;
        private sealed class MissingEndpointException : Exception { }

        internal Engine(Settings settings)
        {
            settings.Validate();
            this.settings = settings;
            streaming = settings.Streaming;
            address = "http://127.0.0.1:" + settings.Port + "/";
            speaker = "?speaker=" + settings.Style;
        }

        // Called only on background threads. Keep the connection between query and synthesis.
        private T Request<T>(string path, string body, Func<Stream, T> read, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var request = WebRequest.CreateHttp(address + path);
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = path == "version" ? 800 :
                path.StartsWith("initialize_speaker") ? 15000 : 3000;
            request.ServicePoint.Expect100Continue = false;
            request.ServicePoint.UseNagleAlgorithm = false;
            using (stop.Register(request.Abort))
            {
                try
                {
                    if (body != null)
                    {
                        request.Method = "POST";
                        var bytes = Encoding.UTF8.GetBytes(body);
                        request.ContentType = "application/json";
                        request.ContentLength = bytes.Length;
                        if (bytes.Length > 0)
                            using (var stream = request.GetRequestStream())
                                stream.Write(bytes, 0, bytes.Length);
                    }
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var stream = response.GetResponseStream())
                    {
                        if ((int)response.StatusCode >= 300) throw new InvalidDataException("HTTP redirect");
                        return read(stream);
                    }
                }
                catch (WebException ex)
                {
                    using (var response = ex.Response as HttpWebResponse)
                    {
                        if (response != null && (response.StatusCode == HttpStatusCode.NotFound ||
                            response.StatusCode == HttpStatusCode.MethodNotAllowed) &&
                            (path.StartsWith("streaming_synthesis") || path.StartsWith("initialize_speaker")))
                            throw new MissingEndpointException();
                        throw;
                    }
                }
            }
        }

        private static string ReadJson(Stream stream)
        {
            using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
        }

        internal bool IsReady(CancellationToken stop)
        {
            try { return !string.IsNullOrWhiteSpace(json.Deserialize<string>(Request("version", null, ReadJson, stop))); }
            catch (WebException) { return false; }
        }

        internal List<Style> Styles(CancellationToken stop)
        {
            var list = new List<Style>();
            var speakers = json.Deserialize<Dictionary<string, object>[]>(Request("speakers", null, ReadJson, stop));
            foreach (var person in speakers)
                foreach (Dictionary<string, object> style in (System.Collections.IEnumerable)person["styles"])
                {
                    var type = style.ContainsKey("type") ? (string)style["type"] : "talk";
                    if (type != "talk" && type != "streaming_talk") continue;
                    int id = (int)style["id"];
                    list.Add(new Style { Id = id, Title = person["name"] + " / " + style["name"] + "  (" + id + ")" });
                }
            return list;
        }

        public void Initialize(CancellationToken stop)
        {
            try { Request("initialize_speaker" + speaker + "&skip_reinit=true", "", ReadJson, stop); }
            catch (MissingEndpointException) { } // Optional on older engines.
        }

        public byte[] Speak(string text, Action<byte[], int, int> output, CancellationToken stop)
        {
            var raw = Request("audio_query" + speaker + "&text=" + Uri.EscapeDataString(text), "", ReadJson, stop);
            var query = json.Deserialize<Dictionary<string, object>>(raw);
            query["speedScale"] = settings.Speed;
            query["volumeScale"] = settings.Volume;
            query["prePhonemeLength"] = 0.01;
            query["postPhonemeLength"] = 0.04;
            query["outputSamplingRate"] = 24000;
            query["outputStereo"] = false;
            string body = json.Serialize(query);
            Func<Stream, byte[]> read = stream => Wave.Read(stream, output, stop);
            if (streaming)
            {
                try { return Request("streaming_synthesis" + speaker + "&segment_length=0.20", body, read, stop); }
                catch (MissingEndpointException) { streaming = false; }
            }
            return Request("synthesis" + speaker, body, read, stop);
        }
    }
}
