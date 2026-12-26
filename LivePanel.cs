using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class LiveSession : IDisposable
    {
        private readonly Timer timer = new Timer { Interval = 40 };
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly int[] ports = { 0, LiveSources.DefaultPort(RunFormat.Rbr), 0, LiveSources.DefaultPort(RunFormat.LiveForSpeed) };
        private ILiveSource source;
        private long lastFrame, nextOpen;
        private bool visible;

        internal RunFormat Game { get; private set; }
        internal LiveShare Share { get; private set; }
        internal LiveFrame Current { get; private set; }
        internal bool PortBusy { get; private set; }
        internal bool SourceError { get; private set; }
        internal readonly Queue<HistoryPoint> History = new Queue<HistoryPoint>();
        internal long Now { get { return watch.ElapsedMilliseconds; } }
        internal int Port { get { return ports[(int)Game]; } }
        internal event Action Changed;

        internal LiveSession()
        {
            timer.Tick += delegate { Poll(); };
        }

        internal void Show(bool show)
        {
            visible = show;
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
                Share = new LiveShare(LiveShare.DefaultPort, packet);
            }
            else { Share.Dispose(); Share = null; }
            UpdateTimer();
            Notify();
        }

        private void UpdateTimer()
        {
            bool needed = visible || Share != null;
            if (!needed && timer.Enabled) Reset();
            timer.Enabled = needed;
        }

        private void Reset()
        {
            ReleaseSource();
            nextOpen = 0;
            Current = null;
            History.Clear();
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
                if (Share != null) Share.Publish(frame.Packet(Game));
            }
            else if (Current != null && now - lastFrame > 1200)
            {
                Current = null;
                History.Clear();
                if (Share != null) Share.Publish(LiveFrame.Waiting(Game));
            }
            Notify();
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
            if (Share != null) Share.Dispose();
        }

        internal struct HistoryPoint
        {
            internal readonly long Time;
            internal readonly LiveFrame Frame;
            internal HistoryPoint(long time, LiveFrame frame) { Time = time; Frame = frame; }
        }
    }

    internal sealed class LivePanel : UserControl
    {
        private readonly LiveSession session;
        private readonly Label status, guide, udpLabel, shareText;
        private readonly NumericUpDown udpPort;
        private readonly CapsuleButton games, address;
        private readonly TextBox code;
        private readonly CapsuleButton shareButton;
        private readonly LiveDashboard dashboard;
        private bool selecting;
        private LiveShare displayedShare;
        private string[] endpoints = new string[0];
        private string selectedEndpoint;

        internal LivePanel(LiveSession session, Func<ContextMenuStrip> newMenu)
        {
            this.session = session;
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;
            AccessibleName = Ui.T("Прямой эфир", "Live telemetry");
            var rows = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Margin = Padding.Empty };
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(rows);

            var toolbar = new CardPanel(15, true, false) { Dock = DockStyle.Fill, BackColor = Theme.Surface,
                ColumnCount = 2, RowCount = 1, Padding = new Padding(13, 10, 13, 8), Margin = new Padding(0, 0, 0, 5) };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 510));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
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
            toolbar.Controls.Add(choices, 0, 0);
            status = LabelFor("", Theme.Muted);
            status.Anchor = AnchorStyles.Right;
            status.Margin = new Padding(0, 0, 7, 0);
            toolbar.Controls.Add(status, 1, 0);
            rows.Controls.Add(toolbar, 0, 0);

            guide = LabelFor("", Theme.Muted);
            guide.AutoSize = false; guide.Dock = DockStyle.Fill;
            guide.TextAlign = ContentAlignment.MiddleLeft;
            guide.Padding = new Padding(12, 0, 10, 3);
            rows.Controls.Add(guide, 0, 1);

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
            rows.Controls.Add(connection, 0, 2);

            dashboard = new LiveDashboard(session) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            rows.Controls.Add(dashboard, 0, 3);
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

    internal sealed class LiveDashboard : Control
    {
        internal const int HistoryMs = 8000;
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
            Theme.TextAt(g, Ui.T("Педали", "Pedals"), title, Theme.Text, 15, panel.Top + 9);
            Legend(g, Ui.T("Газ", "Throttle"), sample == null ? double.NaN : sample.Gas, gas, panel.Top, (float)(Width * .35));
            Legend(g, Ui.T("Тормоз", "Brake"), sample == null ? double.NaN : sample.Brake, Theme.Red, panel.Top, (float)(Width * .55));
            Legend(g, Ui.T("Сцепление", "Clutch"), sample == null ? double.NaN : sample.Clutch, Theme.Blue, panel.Top, (float)(Width * .75));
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
            Theme.TextAt(g, "100%", labelFont, Theme.Muted, 12, plot.Top - 7);
            Theme.TextAt(g, "0%", labelFont, Theme.Muted, 19, plot.Bottom - 15);
            Theme.TextAt(g, Ui.T("−8 с", "−8 s"), labelFont, Theme.Muted, plot.Left, plot.Bottom + 5);
            Theme.TextAt(g, Ui.T("Сейчас", "Now"), labelFont, Theme.Muted, plot.Right - 51, plot.Bottom + 5);
            long now = session.Now;
            GraphicsState clip = g.Save();
            g.SetClip(plot);
            Series(g, plot, now, gas, samplePoint => samplePoint.Gas);
            Series(g, plot, now, Theme.Red, samplePoint => samplePoint.Brake);
            Series(g, plot, now, Theme.Blue, samplePoint => samplePoint.Clutch);
            g.Restore(clip);
        }

        private void Series(Graphics g, RectangleF plot, long now, Color ink, Func<LiveFrame, double> channel)
        {
            line.Clear();
            foreach (LiveSession.HistoryPoint point in session.History)
            {
                double v = channel(point.Frame);
                if (!double.IsNaN(v)) line.Add(new PointF(plot.Right - plot.Width * (now - point.Time) / HistoryMs,
                    plot.Bottom - plot.Height * (float)v));
            }
            if (line.Count >= 2)
                using (var pen = Theme.TrackPen(ink, 1.9f)) g.DrawLines(pen, line.ToArray());
        }

        private void Legend(Graphics g, string name, double value, Color ink, float top, float x)
        {
            using (var brush = new SolidBrush(ink)) g.FillEllipse(brush, x, top + 16, 8, 8);
            Theme.TextAt(g, name + "  " + Number(value * 100) + (double.IsNaN(value) ? "" : "%"), labelFont,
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
        private static string Gear(int gear) { return gear == LiveFrame.NoGear ? "—" : gear == -1 ? "R" : gear == 0 ? "N" : gear.ToString(Ui.Culture); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { title.Dispose(); valueFont.Dispose(); labelFont.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
