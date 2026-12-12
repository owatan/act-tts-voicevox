using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Advanced_Combat_Tracker;

[assembly: AssemblyTitle("ActVoicevox")]
[assembly: AssemblyCopyright("Copyright (c) 2026, owatan")]
[assembly: AssemblyDescription("ACT の読み上げをローカルの VOICEVOX に変更します。")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: InternalsVisibleTo("Tests")]

namespace ActVoicevox
{
    public sealed class Plugin : IActPluginV1
    {
        private FormActMain host;
        private FormActMain.PlayTtsDelegate previous;
        private volatile Speech speech;
        private WipeMonitor wipes;
        private PanelView view;
        private Label label;
        private string path;
        private Settings current;

        public void InitPlugin(TabPage pluginScreenSpace, Label pluginStatusText)
        {
            host = ActGlobals.oFormActMain;
            label = pluginStatusText;
            path = Path.Combine(host.AppDataFolder.FullName, "Config", "ActVoicevox.json");
            Settings settings;
            string warning = null;
            try
            {
                settings = File.Exists(path) ? new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path))
                    : new Settings();
                settings.Validate();
            }
            catch (Exception ex)
            {
                warning = "設定を読み込めないため初期値を使用中です。 " + ex.Message;
                settings = new Settings();
            }
            pluginScreenSpace.Text = "VOICEVOX";
            if (string.IsNullOrWhiteSpace(settings.VoicevoxPath)) settings.VoicevoxPath = VoicevoxStartup.FindExecutable();
            view = new PanelView(settings, Persist, Activate, Speak, () => host.PlayTtsMethod == Speak);
            pluginScreenSpace.Controls.Add(view);
            Activate(settings, true);
            if (warning != null) label.Text = warning;
        }

        private void Persist(Settings settings)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Keep the previous settings intact if a write is interrupted.
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(settings));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private void Activate(Settings settings, bool force)
        {
            if (settings.EndEncounterOnWipe && wipes == null) wipes = new WipeMonitor(host);
            if (!settings.EndEncounterOnWipe && wipes != null)
            {
                wipes.Dispose();
                wipes = null;
            }
            bool restart = force || speech == null || !settings.SameSpeechSettings(current);
            current = settings;
            if (!restart)
            {
                speech.FallbackEnabled = settings.Fallback;
                return;
            }
            if (host.PlayTtsMethod != Speak) previous = host.PlayTtsMethod;
            var old = speech;
            if (old != null) old.Dispose();
            var original = previous;
            var report = view.NewReporter();
            speech = new Speech(settings, new Engine(settings), new WaveOut(),
                original == null ? null : new Action<string>(original.Invoke), report,
                view.Startup(settings));
            host.PlayTtsMethod = Speak;
            label.Text = "VOICEVOX 有効";
        }

        private void Speak(string text)
        {
            var active = speech;
            if (active != null) active.Enqueue(text);
        }

        public void DeInitPlugin()
        {
            if (wipes != null) wipes.Dispose();
            wipes = null;
            if (host != null && host.PlayTtsMethod == Speak) host.PlayTtsMethod = previous;
            var old = speech;
            speech = null;
            if (old != null) old.Dispose();
            if (view != null) view.Dispose();
            current = null;
            if (label != null && !label.IsDisposed) label.Text = "VOICEVOX 停止";
            host = null;
            previous = null;
        }
    }

    internal sealed class PanelView : UserControl
    {
        private sealed class Report
        {
            internal volatile string Text = "音声を準備しています…";
            internal int ReloadPort;
        }

        private Report report = new Report();
        private readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer { Interval = 250 };
        private readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 500 };
        private readonly Action<Settings> persist;
        private readonly Action<Settings, bool> activate;
        private bool dirty, saving, updatingStyles;
        private readonly CancellationTokenSource cancel = new CancellationTokenSource();
        private readonly NumericUpDown port, speed, volume;
        private readonly ComboBox styles = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290 };
        private readonly Button load = new Button { Text = "話者一覧を取得", AutoSize = true };
        private readonly CheckBox fallback = new CheckBox { AutoSize = true, Text = "合成に失敗したら元の TTS を使う" };
        private readonly CheckBox streaming = new CheckBox { AutoSize = true, Text = "ストリーミング合成を使う" };
        private readonly CheckBox autoStart = new CheckBox { AutoSize = true, Text = "ACT 起動時に VOICEVOX を自動起動する" };
        private readonly TextBox editor = new TextBox { Width = 315 };
        private readonly CheckBox endOnWipe = new CheckBox { AutoSize = true, Text = "全滅時に戦闘を終了する（End Encounter）" };
        private readonly TextBox phrases = new TextBox { Multiline = true, Width = 390, Height = 84,
            ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
        private readonly TextBox sample = new TextBox { Text = "全体攻撃", Width = 235 };
        private readonly Label message = Caption("");
        private readonly Label saved = Caption("変更は自動で保存されます");
        private readonly Label state = Caption("");
        private readonly TableLayoutPanel grid = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top,
            AutoSize = true, Padding = new Padding(12) };

        internal Action<string> NewReporter()
        {
            var current = new Report();
            report = current;
            return value => current.Text = value;
        }

        internal Action<CancellationToken> Startup(Settings settings)
        {
            if (!settings.AutoStartVoicevox) return null;
            var current = report;
            return stop =>
            {
                VoicevoxStartup.Start(settings, stop);
                Interlocked.Exchange(ref current.ReloadPort, settings.Port);
            };
        }

        private static Label Caption(string text)
        {
            return new Label { AutoSize = true, Text = text, Margin = new Padding(3, 7, 12, 3), UseMnemonic = false };
        }

        private static NumericUpDown Number(decimal min, decimal max, decimal value, int digits)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = value, Width = 80,
                DecimalPlaces = digits, Increment = digits == 0 ? 1 : 0.05m };
        }

        private void Row(string name, params Control[] controls)
        {
            int row = grid.RowCount++;
            grid.Controls.Add(Caption(name), 0, row);
            var group = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            group.Controls.AddRange(controls);
            grid.Controls.Add(group, 1, row);
        }

        internal PanelView(Settings settings, Action<Settings> persist, Action<Settings, bool> activate,
            Action<string> speak, Func<bool> active)
        {
            this.persist = persist;
            this.activate = activate;
            Dock = DockStyle.Fill;
            AutoScroll = true;
            port = Number(1, 65535, settings.Port, 0);
            speed = Number(0.5m, 2m, settings.Speed, 2);
            volume = Number(0, 2m, settings.Volume, 2);
            fallback.Checked = settings.Fallback;
            streaming.Checked = settings.Streaming;
            autoStart.Checked = settings.AutoStartVoicevox;
            endOnWipe.Checked = settings.EndEncounterOnWipe;
            editor.Text = settings.VoicevoxPath;
            var browse = new Button { Text = "参照…", AutoSize = true };
            browse.Enabled = editor.Enabled = autoStart.Checked;
            autoStart.CheckedChanged += (s, e) => browse.Enabled = editor.Enabled = autoStart.Checked;
            browse.Click += (s, e) =>
            {
                using (var dialog = new OpenFileDialog { Filter = "VOICEVOX.exe|VOICEVOX.exe", RestoreDirectory = true })
                    if (dialog.ShowDialog(this) == DialogResult.OK) editor.Text = dialog.FileName;
            };
            phrases.Text = settings.Phrases;
            styles.Items.Add(new Style { Id = settings.Style, Title = "スタイル ID " + settings.Style });
            styles.SelectedIndex = 0;
            var reset = new Button { Text = "音声を再初期化", AutoSize = true };
            var test = new Button { Text = "適用中の声で試聴", AutoSize = true };
            Row("自動起動", autoStart);
            Row("起動ファイル", editor, browse);
            Row("戦闘計測", endOnWipe);
            Row("接続先", Caption("127.0.0.1"), port, load);
            Row("話者 / スタイル", styles);
            Row("話速", speed, Caption("音量"), volume);
            Row("低遅延再生", streaming);
            Row("エラー時", fallback);
            Row("事前合成（1 行 1 件）", phrases);
            Row("設定", saved, message);
            Row("テスト", sample, test);
            Row("状態", state);
            Row("メンテナンス", reset);
            Controls.Add(grid);

            // Bind after populating controls. Fetching the speaker list is not a user edit.
            foreach (var check in new[] { autoStart, endOnWipe, streaming, fallback })
                check.CheckedChanged += (s, e) => Changed(true);
            styles.SelectedIndexChanged += (s, e) =>
            {
                if (!updatingStyles && styles.SelectedIndex >= 0)
                {
                    message.Text = "";
                    Changed(true);
                }
            };
            foreach (var number in new[] { port, speed, volume })
            {
                number.ValueChanged += (s, e) => Changed(false);
                number.TextChanged += (s, e) => Changed(false);
            }
            phrases.TextChanged += (s, e) => Changed(false);
            editor.TextChanged += (s, e) => Changed(false);
            debounce.Tick += (s, e) => Flush();
            reset.Click += (s, e) => Flush(true);
            load.Click += (s, e) => LoadStyles();
            test.Click += (s, e) => { if (Flush()) speak(sample.Text); };
            refresh.Tick += (s, e) =>
            {
                state.Text = active() ? report.Text :
                    "ACT の TTS 設定が変更されました。「音声を再初期化」を押してください。";
                if (load.Enabled && IsHandleCreated && Interlocked.Exchange(ref report.ReloadPort, 0) == port.Value)
                    LoadStyles();
            };
            refresh.Start();
            Load += (s, e) => { if (!autoStart.Checked) LoadStyles(); };
        }

        private void Changed(bool immediate)
        {
            if (saving || cancel.IsCancellationRequested) return;
            dirty = true;
            debounce.Stop();
            if (immediate) Flush();
            else
            {
                saved.Text = "保存待ち…";
                debounce.Start();
            }
        }

        private bool Flush(bool force = false, bool closing = false)
        {
            if (saving || (!dirty && !force)) return true;
            debounce.Stop();
            saving = true;
            try
            {
                var settings = new Settings { Port = (int)port.Value, Style = SelectedId, Speed = speed.Value,
                    Volume = volume.Value, Fallback = fallback.Checked, Streaming = streaming.Checked,
                    AutoStartVoicevox = autoStart.Checked, VoicevoxPath = editor.Text.Trim().Trim('"'),
                    EndEncounterOnWipe = endOnWipe.Checked, Phrases = phrases.Text };
                settings.Validate();
                if (dirty)
                {
                    persist(settings);
                    dirty = false;
                    saved.Text = "保存済み";
                }
                if (!closing) activate(settings, force);
                return true;
            }
            catch (Exception ex)
            {
                saved.Text = (dirty ? "保存できませんでした。 " : "反映できませんでした。 ") + ex.Message;
                return false;
            }
            finally { saving = false; }
        }

        private int SelectedId { get { return ((Style)styles.SelectedItem).Id; } }

        private async void LoadStyles()
        {
            if (!load.Enabled || cancel.IsCancellationRequested) return;
            load.Enabled = false;
            port.Enabled = false;
            var engine = new Engine(new Settings { Port = (int)port.Value });
            try
            {
                var list = await Task.Run(() => engine.Styles(cancel.Token));
                if (cancel.IsCancellationRequested) return;
                var selected = (Style)styles.SelectedItem;
                var match = list.Find(item => item.Id == selected.Id);
                if (match == null) list.Insert(0, new Style { Id = selected.Id, Title = "未検出 ID " + selected.Id });
                updatingStyles = true;
                try
                {
                    styles.Items.Clear();
                    styles.Items.AddRange(list.ToArray());
                    styles.SelectedItem = match ?? list[0];
                }
                finally { updatingStyles = false; }
                message.Text = match == null ? "話者を選択してください" : "";
            }
            catch (Exception)
            {
                if (!cancel.IsCancellationRequested) message.Text = "VOICEVOX の起動とポートを確認してください";
            }
            finally
            {
                if (!cancel.IsCancellationRequested) load.Enabled = port.Enabled = true;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !cancel.IsCancellationRequested)
            {
                Flush(closing: true);
                debounce.Dispose();
                refresh.Dispose();
                cancel.Cancel();
            }
            base.Dispose(disposing);
        }
    }
}
