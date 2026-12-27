using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class LiveSession : IDisposable
    {
        private readonly Timer timer = new Timer { Interval = 40 };
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly int[] ports = { 0, LiveSources.DefaultPort(RunFormat.Rbr), 0, LiveSources.DefaultPort(RunFormat.LiveForSpeed) };
        private readonly Preferences preferences;
        private readonly CueSound[] sounds = new CueSound[Enum.GetValues(typeof(CueTone)).Length];
        private readonly List<PedalAction> due = new List<PedalAction>();
        private readonly Queue<PendingCue> pendingCues = new Queue<PendingCue>();
        private ILiveSource source;
        private long lastFrame, nextOpen, soundReadyAt;
        private bool visible, overlayActive;

        internal RunFormat Game { get; private set; }
        internal LiveShare Share { get; private set; }
        internal LiveFrame Current { get; private set; }
        internal bool PortBusy { get; private set; }
        internal bool SourceError { get; private set; }
        internal readonly PedalCoach Coaching = new PedalCoach();
        internal readonly Queue<HistoryPoint> History = new Queue<HistoryPoint>();
        internal long Now { get { return watch.ElapsedMilliseconds; } }
        internal int Port { get { return ports[(int)Game]; } }
        internal event Action Changed;

        internal LiveSession(Preferences preferences)
        {
            this.preferences = preferences;
            timer.Tick += delegate { Poll(); };
        }

        internal CueTone Tone(PedalAction action) { return preferences.PedalSounds[(int)action]; }

        internal void SetTone(PedalAction action, CueTone tone)
        {
            if (Tone(action) == tone) return;
            preferences.PedalSounds[(int)action] = tone;
            preferences.Save();
        }

        internal void UseReference(PedalReference reference)
        {
            Coaching.Reference = reference;
            pendingCues.Clear();
        }

        internal void PreviewTone(PedalAction action)
        {
            pendingCues.Clear();
            PlayTone(action, Now);
        }

        internal void Show(bool show)
        {
            visible = show;
            if (!show) ResetCoaching();
            UpdateTimer();
        }

        internal void SetOverlayActive(bool active)
        {
            if (overlayActive == active) return;
            overlayActive = active;
            UpdateTimer();
        }

        internal void Select(RunFormat game)
        {
            if (game == Game) return;
            Game = game;
            Reset();
            Notify();
        }

        internal void SetPort(int port)
        {
            if (port == Port) return;
            ports[(int)Game] = port;
            Reset();
            Notify();
        }

        internal void ToggleSharing()
        {
            if (Share == null)
            {
                string packet = Current == null ? LiveFrame.Waiting(Game) : Current.Packet(Game);
                Share = new LiveShare(LiveShare.DefaultPort, packet, SlipPacket(Current));
            }
            else { Share.Dispose(); Share = null; }
            UpdateTimer();
            Notify();
        }

        private void UpdateTimer()
        {
            bool needed = visible || overlayActive || Share != null;
            if (!needed && timer.Enabled) Reset();
            timer.Enabled = needed;
        }

        private void Reset()
        {
            ReleaseSource();
            nextOpen = 0;
            Current = null;
            History.Clear();
            ResetCoaching();
            PortBusy = SourceError = false;
            if (Share != null) Share.Publish(LiveFrame.Waiting(Game));
        }

        private void Poll()
        {
            if (Share != null && !Share.Running)
            {
                Share = null;
                UpdateTimer();
                if (!timer.Enabled) return;
            }
            long now = Now;
            LiveFrame frame = null;
            try
            {
                if (source == null && now >= nextOpen)
                {
                    nextOpen = now + 1200;
                    source = LiveSources.Open(Game, Port);
                    PortBusy = SourceError = false;
                }
                if (source != null) frame = source.Read();
            }
            catch (SocketException error)
            {
                PortBusy = error.SocketErrorCode == SocketError.AddressAlreadyInUse;
                SourceError = !PortBusy;
                ReleaseSource();
                nextOpen = now + 1200;
            }
            catch (IOException) { DropSource(now); }
            catch (UnauthorizedAccessException) { DropSource(now); }

            if (frame != null && (!double.IsNaN(frame.Speed) || !double.IsNaN(frame.Rpm)))
            {
                if (Current == null) History.Clear();
                Current = frame;
                lastFrame = now;
                History.Enqueue(new HistoryPoint(now, frame));
                while (History.Count > 0 && now - History.Peek().Time > LiveDashboard.HistoryMs) History.Dequeue();
                if (visible && Game == RunFormat.IRacing)
                {
                    if (!Coaching.Observe(frame, now, due)) pendingCues.Clear();
                    foreach (PedalAction action in due) pendingCues.Enqueue(new PendingCue(action, now));
                }
                if (Share != null) Share.Publish(frame.Packet(Game), SlipPacket(frame));
            }
            else if (Current != null && now - lastFrame > 1200)
            {
                Current = null;
                History.Clear();
                ResetCoaching();
                if (Share != null) Share.Publish(LiveFrame.Waiting(Game));
            }
            PlayPending(now);
            Notify();
        }

        private void PlayPending(long now)
        {
            if (pendingCues.Count == 0 || now < soundReadyAt) return;
            if (now - lastFrame > 250) { pendingCues.Clear(); return; }
            while (pendingCues.Count > 0)
            {
                PendingCue next = pendingCues.Dequeue();
                if (!Coaching.Enabled(next.Action) || now - next.Time > 400) continue;
                PlayTone(next.Action, now);
                return;
            }
        }

        private string SlipPacket(LiveFrame frame)
        {
            return frame != null && frame.Slip.Supported ? frame.Packet(Game, true) : null;
        }

        private void PlayTone(PedalAction action, long now)
        {
            CueTone tone = Tone(action);
            if (sounds[(int)tone] == null) sounds[(int)tone] = new CueSound(tone);
            CueSound player = sounds[(int)tone];
            player.Play();
            soundReadyAt = now + player.Milliseconds + 15;
        }

        private void ResetCoaching()
        {
            Coaching.Reset();
            pendingCues.Clear();
        }

        private void DropSource(long now)
        {
            SourceError = true;
            ReleaseSource();
            nextOpen = now + 1200;
        }

        private void ReleaseSource()
        {
            if (source != null) source.Dispose();
            source = null;
        }

        private void Notify() { if (Changed != null) Changed(); }

        public void Dispose()
        {
            timer.Dispose();
            ReleaseSource();
            foreach (CueSound sound in sounds) if (sound != null) sound.Dispose();
            if (Share != null) Share.Dispose();
        }

        internal struct HistoryPoint
        {
            internal readonly long Time;
            internal readonly LiveFrame Frame;
            internal HistoryPoint(long time, LiveFrame frame) { Time = time; Frame = frame; }
        }

        private struct PendingCue
        {
            internal readonly PedalAction Action;
            internal readonly long Time;
            internal PendingCue(PedalAction action, long time) { Action = action; Time = time; }
        }
    }

    internal sealed class LivePanel : UserControl
    {
        private const int CuePanelHeight = 166;
        private readonly LiveSession session;
        private readonly Label status, guide, udpLabel, shareText;
        private readonly NumericUpDown udpPort;
        private readonly CapsuleButton games, address, slipButton;
        private readonly TextBox code;
        private readonly CapsuleButton shareButton;
        private readonly LiveDashboard dashboard;
        private readonly CardPanel brakeCard;
        private readonly RowStyle brakeRow;
        private readonly CaptionLabel brakeFile, brakeTrack, brakeStatus;
        private readonly CueToggle[] cueChecks = new CueToggle[3];
        private readonly CaptionLabel[] cueCounts = new CaptionLabel[3];
        private readonly CapsuleButton chooseBrakeFile;
        private bool selecting;
        private PedalReference displayedReference;
        private LiveShare displayedShare;
        private string[] endpoints = new string[0];
        private string selectedEndpoint;

        internal LivePanel(LiveSession session, Func<ContextMenuStrip> newMenu, Action configureOverlay)
        {
            this.session = session;
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;
            AccessibleName = Ui.T("Прямой эфир", "Live telemetry");
            var rows = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1, Margin = Padding.Empty };
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            brakeRow = new RowStyle(SizeType.Absolute, CuePanelHeight);
            rows.RowStyles.Add(brakeRow);
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(rows);

            var toolbar = new CardPanel(15, true, false) { Dock = DockStyle.Fill, BackColor = Theme.Surface,
                ColumnCount = 3, RowCount = 1, Padding = new Padding(13, 10, 13, 8), Margin = new Padding(0, 0, 0, 5) };
            toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 510));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 143));
            var choices = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            choices.Controls.Add(LabelFor(Ui.T("Симулятор", "Simulator"), Theme.Text));
            games = MainForm.ActionButton("", 230);
            games.AccessibleName = Ui.T("Симулятор", "Simulator");
            games.Margin = new Padding(5, 0, 10, 0);
            games.Click += delegate {
                var menu = newMenu();
                foreach (RunFormat game in Enum.GetValues(typeof(RunFormat)))
                    menu.Items.Add(MainForm.MenuItem(LiveSources.Name(game), game == session.Game, true, delegate { ChooseGame(game); }));
                menu.Show(games, 0, games.Height);
            };
            choices.Controls.Add(games);
            udpLabel = LabelFor("UDP", Theme.Text);
            choices.Controls.Add(udpLabel);
            udpPort = new NumericUpDown { Minimum = 1024, Maximum = 65535, Width = 82,
                BackColor = Theme.Plot, ForeColor = Theme.Text, Font = Theme.Font(10), Margin = new Padding(4, 2, 4, 2),
                AccessibleName = Ui.T("UDP-порт симулятора", "Simulator UDP port") };
            choices.Controls.Add(udpPort);
            slipButton = MainForm.ActionButton(Ui.T("Угол увода", "Slip angle"), 120);
            slipButton.Click += delegate {
                dashboard.ShowSlip = !dashboard.ShowSlip;
                slipButton.Primary = dashboard.ShowSlip;
                slipButton.Invalidate();
                dashboard.Invalidate();
            };
            choices.Controls.Add(slipButton);
            toolbar.Controls.Add(choices, 0, 0);
            status = LabelFor("", Theme.Muted);
            status.Anchor = AnchorStyles.Right;
            status.Margin = new Padding(0, 0, 7, 0);
            toolbar.Controls.Add(status, 1, 0);
            var overlay = MainForm.ActionButton(Ui.T("Оверлей", "Overlay"), 136, glyph: Glyph.Layers, surrounding: Theme.Surface);
            overlay.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            overlay.Click += delegate { configureOverlay(); };
            toolbar.Controls.Add(overlay, 2, 0);
            rows.Controls.Add(toolbar, 0, 0);

            guide = LabelFor("", Theme.Muted);
            guide.AutoSize = false; guide.Dock = DockStyle.Fill;
            guide.TextAlign = ContentAlignment.MiddleLeft;
            guide.Padding = new Padding(12, 0, 10, 3);
            rows.Controls.Add(guide, 0, 1);

            brakeCard = new CardPanel(15, true, false, Theme.Background) {
                Dock = DockStyle.Fill, BackColor = Theme.Surface,
                ColumnCount = 1, RowCount = 2, Padding = new Padding(14, 10, 14, 10), Margin = new Padding(0, 0, 0, 5)
            };
            brakeCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            brakeCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
            brakeCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var cueHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
            cueHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cueHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 206));
            cueHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            cueHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 157));

            brakeStatus = CueCaption("", 9, Theme.Muted);
            var heading = CueHeaderBlock(CueCaption(Ui.T("Звуковые подсказки", "Pedal cues"), 13, Theme.Text, true), brakeStatus);
            cueHeader.Controls.Add(heading, 0, 0);

            var referenceRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            referenceRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            referenceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 146));
            referenceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            chooseBrakeFile = MainForm.ActionButton(Ui.T("Открыть BLAP", "Open BLAP"), 134, glyph: Glyph.Folder, surrounding: Theme.Surface);
            chooseBrakeFile.Anchor = AnchorStyles.Left;
            chooseBrakeFile.AccessibleName = Ui.T("Выбрать эталон BLAP", "Choose reference BLAP");
            chooseBrakeFile.Margin = Padding.Empty;
            chooseBrakeFile.Click += delegate { ChooseBrakeFile(); };
            referenceRow.Controls.Add(chooseBrakeFile, 0, 0);
            brakeFile = CueCaption("", 10, Theme.Text, true);
            brakeTrack = CueCaption("", 9, Theme.Muted);
            var reference = CueHeaderBlock(brakeFile, brakeTrack);
            reference.Margin = new Padding(0, 0, 12, 0);
            referenceRow.Controls.Add(reference, 1, 0);
            cueHeader.Controls.Add(referenceRow, 1, 0);
            cueHeader.Controls.Add(BuildCueLead(), 2, 0);
            brakeCard.Controls.Add(cueHeader, 0, 0);

            var cueOptions = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0, 7, 0, 0) };
            cueOptions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (PedalAction action in Enum.GetValues(typeof(PedalAction)))
            {
                cueOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
                cueOptions.Controls.Add(BuildCueOptions(action, newMenu), (int)action, 0);
            }
            brakeCard.Controls.Add(cueOptions, 0, 1);
            rows.Controls.Add(brakeCard, 0, 2);

            var connection = new CardPanel(15, true, false) { Dock = DockStyle.Fill, BackColor = Theme.Surface,
                ColumnCount = 2, RowCount = 2, Padding = new Padding(13, 6, 12, 7), Margin = new Padding(0, 0, 0, 5) };
            connection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            connection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 177));
            connection.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            connection.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shareText = LabelFor("", Theme.Text);
            shareText.Margin = Padding.Empty;
            connection.Controls.Add(shareText, 0, 0);
            var details = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            address = MainForm.ActionButton("", 206);
            address.Height = 26;
            address.AccessibleName = Ui.T("Адрес ПК", "PC address");
            address.Margin = new Padding(0, 0, 8, 0);
            address.Visible = false;
            address.Click += delegate {
                if (endpoints.Length == 0) return;
                var menu = newMenu();
                foreach (string endpoint in endpoints)
                    menu.Items.Add(MainForm.MenuItem(endpoint, endpoint == selectedEndpoint, true, delegate { ShowAddress(endpoint); }));
                menu.Show(address, 0, address.Height);
            };
            code = Field(Ui.T("Код подключения", "Pairing code"), 85);
            details.Controls.Add(address);
            details.Controls.Add(code);
            connection.Controls.Add(details, 0, 1);
            shareButton = MainForm.ActionButton(Ui.T("Подключить телефон", "Connect a device"), 166, true);
            shareButton.Anchor = AnchorStyles.Right;
            shareButton.Click += delegate {
                try { session.ToggleSharing(); }
                catch (SocketException error)
                {
                    MessageBox.Show(this, error.SocketErrorCode == SocketError.AddressAlreadyInUse ?
                        string.Format(Ui.Culture, Ui.T("TCP-порт {0} уже используется.", "TCP port {0} is already in use."), LiveShare.DefaultPort) :
                        Ui.T("Не удалось открыть сетевое подключение.", "Couldn't start the network connection."),
                        Ui.T("Телеметрия по сети", "Network telemetry"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (NetworkInformationException)
                {
                    MessageBox.Show(this, Ui.T("Не удалось получить адрес компьютера.", "Couldn't read the computer's network address."),
                        Ui.T("Телеметрия по сети", "Network telemetry"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            connection.Controls.Add(shareButton, 1, 0);
            connection.SetRowSpan(shareButton, 2);
            rows.Controls.Add(connection, 0, 3);

            dashboard = new LiveDashboard(session) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            rows.Controls.Add(dashboard, 0, 4);
            udpPort.ValueChanged += delegate { if (!selecting) { session.SetPort((int)udpPort.Value); ShowSetup(); } };
            session.Changed += RefreshLive;
            ShowSetup();
            RefreshLive();
        }

        private void ChooseGame(RunFormat game)
        {
            session.Select(game);
            ShowSetup();
        }

        private void ShowSetup()
        {
            games.Text = LiveSources.Name(session.Game) + " ▾";
            bool iracing = session.Game == RunFormat.IRacing;
            brakeCard.Visible = iracing;
            brakeRow.Height = iracing ? CuePanelHeight : 0;
            slipButton.Visible = iracing;
            bool usesUdp = LiveSources.DefaultPort(session.Game) != 0;
            udpPort.Visible = udpLabel.Visible = usesUdp;
            selecting = true;
            if (usesUdp) udpPort.Value = session.Port;
            selecting = false;
            switch (session.Game)
            {
                case RunFormat.Rbr:
                    guide.Text = string.Format(Ui.Culture, Ui.T("RSF Launcher → Telemetry → UDP Telemetry · 127.0.0.1:{0}. Выберите км/ч в игре и запустите спецучасток.",
                        "RSF Launcher → Telemetry → UDP Telemetry · 127.0.0.1:{0}. Set the game to km/h and start a stage."), session.Port);
                    break;
                case RunFormat.LiveForSpeed:
                    guide.Text = string.Format(Ui.Culture, Ui.T("В cfg.txt установите OutGauge Mode 1, Delay 4, IP 127.0.0.1 и Port {0}. Используйте вид из кокпита.",
                        "In cfg.txt, set OutGauge Mode 1, Delay 4, IP 127.0.0.1 and Port {0}. Use cockpit view."), session.Port);
                    break;
                default:
                    guide.Text = Ui.T("Запустите заезд на этом компьютере. Данные появятся автоматически.",
                        "Start a driving session on this computer. Telemetry will appear automatically.");
                    break;
            }
        }

        private void RefreshLive()
        {
            if (!Visible) return;
            bool receiving = session.Current != null;
            string state = session.PortBusy ? Ui.T("UDP-порт занят", "UDP port in use") :
                session.SourceError ? Ui.T("Источник недоступен", "Source unavailable") :
                receiving ? Ui.T("Получаем данные", "Receiving telemetry") : Ui.T("Ожидаем симулятор", "Waiting for simulator");
            if (status.Text != state) status.Text = state;
            status.ForeColor = receiving ? Theme.Accent : Theme.Muted;
            if (session.Game == RunFormat.IRacing) RefreshBrakeStatus();
            LiveShare share = session.Share;
            string details = share == null ? Ui.T("Откройте «Эфир» в Lap Dance на Android и подключитесь к этому ПК.",
                "Open Live in Lap Dance on Android to connect to this PC.") :
                string.Format(Ui.Culture, Ui.T("Адрес и код подключения · Устройств: {0}", "Address and pairing code · Devices: {0}"), share.Viewers);
            if (shareText.Text != details) shareText.Text = details;
            if (!ReferenceEquals(displayedShare, share) || (share == null && address.Visible))
            {
                displayedShare = share;
                address.Visible = code.Visible = share != null;
                endpoints = share == null ? new string[0] : share.Endpoints();
                ShowAddress(endpoints.Length == 0 ? null : endpoints[0]);
                code.Text = share == null ? "" : share.Code;
                shareButton.Text = share == null ? Ui.T("Подключить телефон", "Connect a device") :
                    Ui.T("Остановить", "Stop sharing");
            }
            dashboard.Invalidate();
        }

        private async void ChooseBrakeFile()
        {
            string path;
            using (var dialog = new OpenFileDialog {
                Filter = Ui.T("Эталонный круг iRacing", "iRacing reference lap") + " (*.blap)|*.blap",
                Title = Ui.T("Выберите эталон для звуковых подсказок", "Choose a reference for pedal cues"),
                CheckFileExists = true, RestoreDirectory = true,
                InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "lapfiles")
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                path = dialog.FileName;
            }
            chooseBrakeFile.Enabled = false;
            try
            {
                PedalReference reference = await Task.Run(() => PedalReference.Read(path));
                if (IsDisposed) return;
                session.UseReference(reference);
                RefreshBrakeStatus();
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException)) throw;
                if (!IsDisposed) MessageBox.Show(this, error.Message,
                    Ui.T("Не удалось открыть эталон", "Couldn't open the reference"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally { if (!IsDisposed) chooseBrakeFile.Enabled = true; }
        }

        private void RefreshBrakeStatus()
        {
            PedalReference reference = session.Coaching.Reference;
            bool referenceChanged = !ReferenceEquals(displayedReference, reference);
            displayedReference = reference;
            bool any = false;
            for (int i = 0; i < cueChecks.Length; i++)
            {
                PedalAction action = (PedalAction)i;
                int count = reference == null ? 0 : reference.Count(action);
                if (referenceChanged)
                {
                    cueChecks[i].Enabled = count > 0;
                    cueCounts[i].Visible = reference != null;
                    cueCounts[i].Text = count.ToString(Ui.Culture);
                    cueCounts[i].AccessibleDescription = cueCounts[i].Text;
                    cueCounts[i].ForeColor = count > 0 ? CueColor(action) : Theme.Muted;
                }
                any |= count > 0 && session.Coaching.Enabled(action);
            }
            string name = reference == null ? Ui.T("Эталон не выбран", "No reference selected") : reference.FileName;
            if (brakeFile.Text != name) brakeFile.Text = name;
            string track = reference == null ? Ui.T("BLAP той же конфигурации", "BLAP for the current layout") : reference.Title;
            if (brakeTrack.Text != track) brakeTrack.Text = track;

            string message = Ui.T("Сигналы выключены", "Cues off");
            Color ink = Theme.Muted;
            if (any)
            {
                LiveFrame current = session.Current;
                if (current == null) message = Ui.T("Ожидаем iRacing", "Waiting for iRacing");
                else if (current.Position.Layout == null || double.IsNaN(current.Position.Fraction))
                    message = Ui.T("Ожидаем данные о трассе", "Waiting for track position");
                else if (!reference.Matches(current.Position))
                {
                    message = Ui.T("Конфигурация не совпадает", "Track layout mismatch");
                    ink = Theme.Red;
                }
                else if (!current.Position.OnCourse) message = Ui.T("Ожидаем выезда на трассу", "Waiting to leave the pits");
                else
                {
                    message = Ui.T("Сигналы готовы", "Cues ready");
                    ink = Theme.Accent;
                }
            }
            if (brakeStatus.Text != message) brakeStatus.Text = message;
            if (brakeStatus.ForeColor != ink) brakeStatus.ForeColor = ink;
        }

        private static Color CueColor(PedalAction action)
        {
            if (action == PedalAction.BrakeOn) return Theme.Red;
            if (action == PedalAction.BrakeOff) return Theme.Blue;
            return Theme.IsLight ? Color.FromArgb(35, 122, 65) : Color.FromArgb(111, 219, 145);
        }

        private static string CueLabel(PedalAction action)
        {
            return action == PedalAction.BrakeOn ? Ui.T("Начало торможения", "Brake onset") :
                action == PedalAction.BrakeOff ? Ui.T("Отпускание тормоза", "Brake release") : Ui.T("Открытие газа", "Throttle onset");
        }

        private Control BuildCueOptions(PedalAction action, Func<ContextMenuStrip> newMenu)
        {
            string title = CueLabel(action);
            Color accent = CueColor(action);
            Color surface = Theme.Mix(Theme.Surface, Theme.Plot, .48);
            var options = new CardPanel(11, true, false, Theme.Surface) {
                ColumnCount = 3, RowCount = 2, Dock = DockStyle.Fill, BackColor = surface,
                Margin = action == PedalAction.ThrottleOn ? Padding.Empty : new Padding(0, 0, 9, 0), Padding = new Padding(10, 5, 9, 6)
            };
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 39));
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
            options.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            options.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var heading = CueCaption(title, 10.5f, Theme.Text, true);
            options.Controls.Add(heading, 0, 0);

            var count = new CaptionLabel {
                Font = Theme.Font(9, true), Chip = Theme.Mix(surface, accent, Theme.IsLight ? .12 : .17), ForeColor = accent,
                TextAlign = ContentAlignment.MiddleCenter, Width = 31, Height = 20, Anchor = AnchorStyles.Left,
                Margin = Padding.Empty, Visible = false
            };
            count.AccessibleName = Ui.T("Точек в эталоне", "Cue points in reference") + " · " + title;
            cueCounts[(int)action] = count;
            options.Controls.Add(count, 1, 0);

            var checkbox = new CueToggle(accent) {
                AccessibleName = title, BackColor = surface, Checked = session.Coaching.Enabled(action), Enabled = false
            };
            cueChecks[(int)action] = checkbox;
            checkbox.CheckedChanged += delegate {
                session.Coaching.SetEnabled(action, checkbox.Checked);
                heading.ForeColor = checkbox.Checked && checkbox.Enabled ? accent : Theme.Text;
                RefreshBrakeStatus();
            };
            checkbox.EnabledChanged += delegate { heading.ForeColor = checkbox.Checked && checkbox.Enabled ? accent : Theme.Text; };
            options.Controls.Add(checkbox, 2, 0);

            var soundsRow = new TableLayoutPanel {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, MaximumSize = new Size(315, 0)
            };
            soundsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            soundsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            soundsRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var sound = MainForm.ActionButton(CueSound.Name(session.Tone(action)) + " ▾", 117, glyph: Glyph.Sound, surrounding: surface);
            sound.Dock = DockStyle.Fill;
            sound.Margin = Padding.Empty;
            sound.AccessibleName = Ui.T("Выбор звука", "Choose sound") + " · " + title;
            sound.Click += delegate {
                ContextMenuStrip menu = newMenu();
                foreach (CueTone tone in Enum.GetValues(typeof(CueTone)))
                    menu.Items.Add(MainForm.MenuItem(CueSound.Name(tone), tone == session.Tone(action), true, () => {
                        session.SetTone(action, tone);
                        sound.Text = CueSound.Name(tone) + " ▾";
                    }));
                menu.Show(sound, 0, sound.Height);
            };
            soundsRow.Controls.Add(sound, 0, 0);
            var sample = MainForm.ActionButton(Ui.T("Слушать", "Preview"), 94, glyph: Glyph.Play, surrounding: surface);
            sample.Dock = DockStyle.Fill;
            sample.Margin = new Padding(6, 0, 0, 0);
            sample.AccessibleName = Ui.T("Прослушать звук", "Preview sound") + " · " + title;
            sample.Click += delegate { session.PreviewTone(action); };
            soundsRow.Controls.Add(sample, 1, 0);
            options.Controls.Add(soundsRow, 0, 1);
            options.SetColumnSpan(soundsRow, 3);
            return options;
        }

        private Control BuildCueLead()
        {
            var stepper = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Width = 146, Height = 27,
                Anchor = AnchorStyles.Left, Margin = Padding.Empty };
            stepper.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 31));
            stepper.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            stepper.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 31));
            stepper.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var value = new CueLeadField((decimal)session.Coaching.Lead) {
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(5, 0, 5, 0), Font = Theme.Font(10, true),
                BackColor = Theme.Surface, ForeColor = Theme.Text,
                AccessibleName = Ui.T("Опережение сигналов в секундах", "Cue lead time in seconds")
            };
            value.ValueChanged += delegate { session.Coaching.Lead = (double)value.Value; };
            var minus = MainForm.ActionButton("−", 31, surrounding: Theme.Surface);
            minus.AccessibleName = Ui.T("Уменьшить опережение", "Reduce lead time");
            minus.Dock = DockStyle.Fill;
            minus.Margin = Padding.Empty;
            minus.Click += delegate { value.Step(-1); };
            var plus = MainForm.ActionButton("+", 31, surrounding: Theme.Surface);
            plus.AccessibleName = Ui.T("Увеличить опережение", "Increase lead time");
            plus.Dock = DockStyle.Fill;
            plus.Margin = Padding.Empty;
            plus.Click += delegate { value.Step(1); };
            stepper.Controls.Add(minus, 0, 0);
            stepper.Controls.Add(value, 1, 0);
            stepper.Controls.Add(plus, 2, 0);
            return CueHeaderBlock(CueCaption(Ui.T("Опережение, с", "Lead time, s"), 9, Theme.Muted, true), stepper);
        }

        private static TableLayoutPanel CueHeaderBlock(Control title, Control detail)
        {
            var block = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            block.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            block.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            block.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            block.Controls.Add(title, 0, 0);
            block.Controls.Add(detail, 0, 1);
            return block;
        }

        private static CaptionLabel CueCaption(string text, float size, Color color, bool bold = false)
        {
            return new CaptionLabel {
                Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty,
                Font = Theme.Font(size, bold), ForeColor = color, AutoEllipsis = true
            };
        }

        private static Label LabelFor(string text, Color color)
        {
            return new Label { AutoSize = true, Text = text, ForeColor = color, Font = Theme.Font(10),
                UseMnemonic = false, Margin = new Padding(0, 6, 2, 0) };
        }

        private static TextBox Field(string title, int width)
        {
            return new TextBox { AccessibleName = title, Width = width, ReadOnly = true, BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.Plot, ForeColor = Theme.Text, Font = Theme.Font(10), Margin = new Padding(0, 0, 8, 0),
                Visible = false };
        }

        private void ShowAddress(string endpoint)
        {
            selectedEndpoint = endpoint;
            address.Text = endpoint == null ? Ui.T("Нет адреса локальной сети", "No local network address") : endpoint + " ▾";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) session.Changed -= RefreshLive;
            base.Dispose(disposing);
        }
    }

    internal sealed class CueToggle : Control
    {
        private readonly Color accent;
        private bool isChecked;
        private Keys pressedKey;
        internal event EventHandler CheckedChanged;

        internal bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        internal CueToggle(Color accent)
        {
            this.accent = accent;
            Size = new Size(43, 25);
            Anchor = AnchorStyles.Right;
            Margin = Padding.Empty;
            Cursor = Cursors.Hand;
            TabStop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.StandardClick |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.Opaque, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            if (Width < 12 || Height < 12) return;
            bool active = Checked && Enabled;
            bool hot = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
            Color fill = active ? accent : Theme.Mix(BackColor, Theme.Text, hot ? .25 : .15);
            if (!Enabled) fill = Theme.Mix(BackColor, Theme.Text, .08);
            Color outline = Focused && ShowFocusCues ? Theme.Accent : active ? accent : Theme.Border;
            RectangleF track = new RectangleF(2, 3, Width - 4, Height - 6);
            float knob = track.Height - 6;
            float x = active ? track.Right - knob - 3 : track.Left + 3;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath shape = Chrome.Rounded(track, track.Height / 2))
            using (var brush = new SolidBrush(fill))
            using (var border = new Pen(outline))
            using (var thumb = new SolidBrush(active ? BackColor : Enabled ? Theme.Text : Theme.Muted))
            {
                e.Graphics.FillPath(brush, shape);
                e.Graphics.DrawPath(border, shape);
                e.Graphics.FillEllipse(thumb, x, track.Top + 3, knob, knob);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            if (!Enabled) return;
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) Focus();
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Space || keyData == Keys.Enter || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyData == Keys.Space || e.KeyData == Keys.Enter)
            {
                pressedKey = e.KeyCode;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (e.KeyChar == ' ' || e.KeyChar == '\r') e.Handled = true;
            base.OnKeyPress(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (pressedKey != Keys.None && e.KeyCode == pressedKey)
            {
                pressedKey = Keys.None;
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
            base.OnKeyUp(e);
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new ToggleAccessibility(this); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { pressedKey = Keys.None; base.OnLostFocus(e); Invalidate(); }

        private sealed class ToggleAccessibility : ControlAccessibleObject
        {
            private readonly CueToggle toggle;

            internal ToggleAccessibility(CueToggle toggle) : base(toggle) { this.toggle = toggle; }
            public override AccessibleRole Role { get { return AccessibleRole.CheckButton; } }
            public override AccessibleStates State { get { return base.State | (toggle.Checked ? AccessibleStates.Checked : 0); } }
            public override string DefaultAction { get { return Ui.T("Переключить", "Toggle"); } }
            public override void DoDefaultAction() { toggle.OnClick(EventArgs.Empty); }
        }
    }

    internal sealed class CueLeadField : TextBox
    {
        private decimal value;
        internal event EventHandler ValueChanged;
        internal decimal Value { get { return value; } }

        internal CueLeadField(decimal initialValue)
        {
            BorderStyle = BorderStyle.None;
            TextAlign = HorizontalAlignment.Center;
            SetValue(initialValue);
        }

        internal void Step(int direction)
        {
            Commit();
            SetValue(value + direction * .05m);
        }

        internal void Commit()
        {
            decimal parsed;
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            string input = Text.Trim().Replace(',', '.');
            SetValue(decimal.TryParse(input, style, CultureInfo.InvariantCulture, out parsed) ? parsed : value);
        }

        private void SetValue(decimal candidate)
        {
            decimal next = Math.Round(Math.Min(1.5m, Math.Max(0, candidate)), 2);
            bool changed = value != next;
            value = next;
            Text = value.ToString("0.00", Ui.Culture);
            if (changed && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }

        protected override void OnLeave(EventArgs e) { Commit(); base.OnLeave(e); }

        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Enter || base.IsInputKey(keyData); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyData == Keys.Enter) { Commit(); e.SuppressKeyPress = true; }
            if (e.KeyData == Keys.Up || e.KeyData == Keys.Down)
            {
                Step(e.KeyCode == Keys.Up ? 1 : -1);
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }
    }

    internal sealed class LiveDashboard : Control
    {
        internal const int HistoryMs = 8000;
        internal bool ShowSlip { get; set; }
        private readonly LiveSession session;
        private readonly Font title = Theme.Font(14, true), valueFont = Theme.Font(31, true), labelFont = Theme.Font(10);
        private readonly Color gas = Theme.IsLight ? Color.FromArgb(35, 122, 65) : Color.FromArgb(111, 219, 145);
        private readonly List<PointF> line = new List<PointF>();

        internal LiveDashboard(LiveSession session)
        {
            this.session = session;
            BackColor = Theme.Background;
            AccessibleName = Ui.T("Скорость, обороты, передачи и график педалей", "Speed, engine RPM, gear and pedal history");
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 220 || Height < 160) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            LiveFrame sample = session.Current;
            const int gap = 8, cardHeight = 98;
            float width = (Width - gap * 3 - 1) / 4f;
            Metric(g, new RectangleF(0, 0, width, cardHeight), Ui.T("Скорость", "Speed"),
                Number(sample == null ? double.NaN : sample.Speed), Ui.T("км/ч", "km/h"));
            Metric(g, new RectangleF(width + gap, 0, width, cardHeight), Ui.T("Обороты", "Engine speed"),
                Number(sample == null ? double.NaN : sample.Rpm), Ui.T("об/мин", "rpm"));
            Metric(g, new RectangleF(2 * (width + gap), 0, width, cardHeight), Ui.T("Передача", "Gear"),
                Gear(sample == null ? LiveFrame.NoGear : sample.Gear), "");
            bool degrees = session.Game == RunFormat.IRacing;
            Metric(g, new RectangleF(3 * (width + gap), 0, width, cardHeight), Ui.T("Руль", "Steering"),
                Number(sample == null ? double.NaN : sample.Steering * (degrees ? 1 : 100)), degrees ? "°" : "%");

            var panel = new RectangleF(0, cardHeight + gap, Width - 1, Height - cardHeight - gap - 1);
            Card(g, panel);
            if (panel.Height < 72) return;
            bool slip = degrees && ShowSlip;
            if (slip)
            {
                Theme.TextAt(g, Ui.T("Угол увода шин (оценка)", "Tyre slip angle (estimate)"), title, Theme.Text, 15, panel.Top + 9);
                Legend(g, Ui.T("Передняя ось", "Front axle"), SlipNumber(SlipValue(sample, true)), Theme.Blue, panel.Top, Width * .45f);
                Legend(g, Ui.T("Задняя ось", "Rear axle"), SlipNumber(SlipValue(sample, false)), Theme.Red, panel.Top, Width * .72f);
            }
            else
            {
                Theme.TextAt(g, Ui.T("Педали", "Pedals"), title, Theme.Text, 15, panel.Top + 9);
                Legend(g, Ui.T("Газ", "Throttle"), Percent(sample == null ? double.NaN : sample.Gas), gas, panel.Top, Width * .35f);
                Legend(g, Ui.T("Тормоз", "Brake"), Percent(sample == null ? double.NaN : sample.Brake), Theme.Red, panel.Top, Width * .55f);
                Legend(g, Ui.T("Сцепление", "Clutch"), Percent(sample == null ? double.NaN : sample.Clutch), Theme.Blue, panel.Top, Width * .75f);
            }
            RectangleF plot = RectangleF.FromLTRB(52, panel.Top + 46, panel.Right - 19, panel.Bottom - 28);
            if (plot.Height < 12) return;
            using (var bg = new SolidBrush(Theme.Plot)) g.FillRectangle(bg, plot);
            using (var pen = new Pen(Theme.Grid) { DashStyle = DashStyle.Dash })
            {
                for (int i = 0; i <= 4; i++)
                {
                    float x = plot.Left + i * plot.Width / 4, y = plot.Top + i * plot.Height / 4;
                    g.DrawLine(pen, x, plot.Top, x, plot.Bottom);
                    g.DrawLine(pen, plot.Left, y, plot.Right, y);
                }
            }
            Theme.TextAt(g, slip ? "+20°" : "100%", labelFont, Theme.Muted, 12, plot.Top - 7);
            Theme.TextAt(g, slip ? "−20°" : "0%", labelFont, Theme.Muted, 12, plot.Bottom - 15);
            if (slip) Theme.TextAt(g, "0°", labelFont, Theme.Muted, 19, plot.Top + plot.Height / 2 - 7);
            Theme.TextAt(g, Ui.T("−8 с", "−8 s"), labelFont, Theme.Muted, plot.Left, plot.Bottom + 5);
            Theme.TextAt(g, Ui.T("Сейчас", "Now"), labelFont, Theme.Muted, plot.Right - 51, plot.Bottom + 5);
            long now = session.Now;
            GraphicsState clip = g.Save();
            g.SetClip(plot);
            if (slip)
            {
                Series(g, plot, now, Theme.Blue, frame => .5 + SlipValue(frame, true) / 40);
                Series(g, plot, now, Theme.Red, frame => .5 + SlipValue(frame, false) / 40);
                if (sample == null || !sample.Slip.Supported)
                    Theme.TextAt(g, Ui.T("Доступно в заезде на Global Mazda MX-5 Cup", "Available while driving the Global Mazda MX-5 Cup"),
                        labelFont, Theme.Muted, plot.Left + 12, plot.Top + 12);
            }
            else
            {
                Series(g, plot, now, gas, frame => frame.Gas);
                Series(g, plot, now, Theme.Red, frame => frame.Brake);
                Series(g, plot, now, Theme.Blue, frame => frame.Clutch);
            }
            g.Restore(clip);
        }

        private void Series(Graphics g, RectangleF plot, long now, Color ink, Func<LiveFrame, double> channel)
        {
            line.Clear();
            using (var pen = Theme.TrackPen(ink, 1.9f))
            {
                long previous = 0;
                foreach (LiveSession.HistoryPoint point in session.History)
                {
                    double v = channel(point.Frame);
                    if (double.IsNaN(v) || point.Time - previous >= 300)
                    {
                        if (line.Count >= 2) g.DrawLines(pen, line.ToArray());
                        line.Clear();
                    }
                    if (!double.IsNaN(v))
                        line.Add(new PointF(plot.Right - plot.Width * (now - point.Time) / HistoryMs,
                            plot.Bottom - plot.Height * (float)v));
                    previous = point.Time;
                }
                if (line.Count >= 2) g.DrawLines(pen, line.ToArray());
            }
        }

        private void Legend(Graphics g, string name, string value, Color ink, float top, float x)
        {
            using (var brush = new SolidBrush(ink)) g.FillEllipse(brush, x, top + 16, 8, 8);
            Theme.TextAt(g, name + "  " + value, labelFont,
                Theme.Text, x + 13, top + 11);
        }

        private void Metric(Graphics g, RectangleF box, string label, string value, string unit)
        {
            Card(g, box);
            Theme.TextAt(g, label, labelFont, Theme.Muted, box.X + 13, box.Y + 12);
            Theme.TextAt(g, value, valueFont, Theme.Text, box.X + 9, box.Y + 30);
            float used = Math.Min(box.Width - 48, g.MeasureString(value, valueFont).Width - 7);
            if (unit.Length > 0) Theme.TextAt(g, unit, labelFont, Theme.Muted, box.X + used + 13, box.Y + 62);
        }

        private static void Card(Graphics g, RectangleF box)
        {
            using (GraphicsPath outline = Chrome.Rounded(box, 14))
            using (var brush = new SolidBrush(Theme.Surface))
            using (var pen = new Pen(Theme.Border)) { g.FillPath(brush, outline); g.DrawPath(pen, outline); }
        }

        private static string Number(double value) { return double.IsNaN(value) ? "—" : value.ToString("0", Ui.Culture); }
        private static string Percent(double value) { return double.IsNaN(value) ? "—" : Number(value * 100) + "%"; }
        private static string SlipNumber(double value) { return double.IsNaN(value) ? "—" : value.ToString("+0.0;-0.0;0.0", Ui.Culture) + "°"; }
        private static double SlipValue(LiveFrame frame, bool front)
        {
            return frame == null || !frame.Slip.Supported ? double.NaN : front ? frame.Slip.Front : frame.Slip.Rear;
        }
        private static string Gear(int gear) { return gear == LiveFrame.NoGear ? "—" : gear == -1 ? "R" : gear == 0 ? "N" : gear.ToString(Ui.Culture); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { title.Dispose(); valueFont.Dispose(); labelFont.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
