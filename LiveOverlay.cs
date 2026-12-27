using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;

namespace LapDance
{
    [Flags]
    internal enum OverlayMetric
    {
        Speed = 1, Gear = 2, Rpm = 4, Gas = 8, Brake = 16, Clutch = 32, Steering = 64,
        FrontSlip = 128, RearSlip = 256, Distance = 512,
        Default = Speed | Gear | FrontSlip | RearSlip,
        All = Speed | Gear | Rpm | Gas | Brake | Clutch | Steering | FrontSlip | RearSlip | Distance
    }

    internal sealed class OverlaySnapshot
    {
        internal static readonly OverlayMetric[] Choices = {
            OverlayMetric.Speed, OverlayMetric.Gear, OverlayMetric.Rpm, OverlayMetric.Gas, OverlayMetric.Brake,
            OverlayMetric.Clutch, OverlayMetric.Steering, OverlayMetric.FrontSlip, OverlayMetric.RearSlip, OverlayMetric.Distance
        };

        public string Status { get; private set; }
        public string Offline { get; private set; }
        public OverlayReading[] Readings { get; private set; }
        public int Opacity { get; private set; }
        public int Columns { get; private set; }

        internal OverlaySnapshot(LiveFrame frame, RunFormat game, OverlayMetric fields, int opacity)
            : this(frame, game, fields, opacity, SlipBands.Default) { }

        internal OverlaySnapshot(LiveFrame frame, RunFormat game, OverlayMetric fields, int opacity, SlipBands bands)
        {
            Offline = Ui.T("Ожидание телеметрии", "Waiting for telemetry");
            Status = frame == null ? Offline : LiveSources.Name(game);
            Opacity = opacity;
            var readings = new List<OverlayReading>();
            foreach (OverlayMetric choice in Choices)
                if ((fields & choice) != 0) readings.Add(Read(choice, frame, game, bands));
            Readings = readings.ToArray();
            Columns = Readings.Length == 4 ? 2 : Math.Min(3, Readings.Length);
        }

        internal bool Matches(OverlaySnapshot previous)
        {
            if (previous == null || Status != previous.Status || Offline != previous.Offline ||
                Opacity != previous.Opacity || Readings.Length != previous.Readings.Length) return false;
            for (int i = 0; i < Readings.Length; i++)
            {
                OverlayReading current = Readings[i], old = previous.Readings[i];
                if (current.Label != old.Label || current.Value != old.Value || current.Unit != old.Unit ||
                    current.Tone != old.Tone || current.Tint != old.Tint) return false;
            }
            return true;
        }

        internal static string Label(OverlayMetric metric)
        {
            switch (metric)
            {
                case OverlayMetric.Speed: return Ui.T("Скорость", "Speed");
                case OverlayMetric.Gear: return Ui.T("Передача", "Gear");
                case OverlayMetric.Rpm: return Ui.T("Обороты", "RPM");
                case OverlayMetric.Gas: return Ui.T("Газ", "Throttle");
                case OverlayMetric.Brake: return Ui.T("Тормоз", "Brake");
                case OverlayMetric.Clutch: return Ui.T("Сцепление", "Clutch");
                case OverlayMetric.Steering: return Ui.T("Руль", "Steering");
                case OverlayMetric.FrontSlip: return Ui.T("Увод передней оси", "Front axle slip");
                case OverlayMetric.RearSlip: return Ui.T("Увод задней оси", "Rear axle slip");
                default: return Ui.T("Дистанция круга", "Lap distance");
            }
        }

        private static OverlayReading Read(OverlayMetric metric, LiveFrame frame, RunFormat game, SlipBands bands)
        {
            string label = Label(metric);
            string value = "—", unit = "", tone = "neutral";
            string tint = "";
            bool iracing = game == RunFormat.IRacing;
            switch (metric)
            {
                case OverlayMetric.Speed:
                    if (frame != null) value = Format(frame.Speed);
                    unit = Ui.T("км/ч", "km/h");
                    break;
                case OverlayMetric.Gear:
                    if (frame != null && frame.Gear != LiveFrame.NoGear)
                        value = frame.Gear == -1 ? "R" : frame.Gear == 0 ? "N" : Format(frame.Gear);
                    break;
                case OverlayMetric.Rpm:
                    if (frame != null) value = Format(frame.Rpm);
                    unit = Ui.T("об/мин", "rpm");
                    break;
                case OverlayMetric.Gas:
                    if (frame != null) value = Format(frame.Gas * 100);
                    unit = "%"; tone = "gas";
                    break;
                case OverlayMetric.Brake:
                    if (frame != null) value = Format(frame.Brake * 100);
                    unit = "%"; tone = "brake";
                    break;
                case OverlayMetric.Clutch:
                    if (frame != null) value = Format(frame.Clutch * 100);
                    unit = "%"; tone = "front";
                    break;
                case OverlayMetric.Steering:
                    if (frame != null) value = Format(frame.Steering * (iracing ? 1 : 100));
                    unit = iracing ? "°" : "%";
                    break;
                case OverlayMetric.FrontSlip:
                case OverlayMetric.RearSlip:
                    bool front = metric == OverlayMetric.FrontSlip;
                    if (iracing && frame != null && frame.Slip.Supported)
                    {
                        double angle = front ? frame.Slip.Front : frame.Slip.Rear;
                        value = Format(angle, "+0.0;-0.0;0.0");
                        if (value != "—") tint = bands.Tint(angle);
                    }
                    unit = "°"; tone = "slip";
                    break;
                case OverlayMetric.Distance:
                    if (frame != null && frame.Position.OnCourse && frame.Position.Length > 0 &&
                        frame.Position.Fraction >= 0 && frame.Position.Fraction <= 1)
                        value = Format(frame.Position.Fraction * frame.Position.Length);
                    unit = Ui.T("м", "m");
                    break;
            }
            return new OverlayReading(label, value, value == "—" ? "" : unit, tone, tint);
        }

        private static string Format(double value, string format = "0")
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? "—" : value.ToString(format, Ui.Culture);
        }
    }

    internal sealed class OverlayReading
    {
        public string Label { get; private set; }
        public string Value { get; private set; }
        public string Unit { get; private set; }
        public string Tone { get; private set; }
        public string Tint { get; private set; }

        internal OverlayReading(string label, string value, string unit, string tone, string tint)
        {
            Label = label; Value = value; Unit = unit; Tone = tone; Tint = tint;
        }
    }

    internal struct SlipBands
    {
        internal static readonly SlipBands Default = new SlipBands(2, 8);
        private static readonly Color White = Color.White;
        private static readonly Color Green = Color.FromArgb(121, 236, 159);
        private static readonly Color Red = Color.FromArgb(255, 109, 130);
        internal readonly double GreenFrom, RedFrom;

        internal SlipBands(double green, double red) { GreenFrom = green; RedFrom = red; }

        internal static bool TryParse(string text, out SlipBands bands)
        {
            bands = Default;
            string[] numbers = text.Split(',');
            double green, red;
            if (numbers.Length != 2 || !double.TryParse(numbers[0], NumberStyles.Float, CultureInfo.InvariantCulture, out green) ||
                !double.TryParse(numbers[1], NumberStyles.Float, CultureInfo.InvariantCulture, out red) ||
                !(green >= .1 && red >= green + .099 && red <= 45)) return false;
            bands = new SlipBands(green, red);
            return true;
        }

        internal string Serialize()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0},{1:0.0}", GreenFrom, RedFrom);
        }

        internal string Tint(double angle)
        {
            double magnitude = Math.Abs(angle);
            double radius = Math.Min(.5, Math.Min(GreenFrom, (RedFrom - GreenFrom) / 2));
            bool second = magnitude >= RedFrom - radius;
            double cutoff = second ? RedFrom : GreenFrom;
            double t = Math.Max(0, Math.Min(1, (magnitude - cutoff + radius) / (2 * radius)));
            return ColorTranslator.ToHtml(Theme.Mix(second ? Green : White, second ? Red : Green, t * t * (3 - 2 * t)));
        }
    }

    internal sealed class LiveOverlay : IDisposable
    {
        private readonly LiveSession session;
        private readonly Preferences preferences;
        private OverlayWindow desktop;
        private OverlayPageServer browser;
        private OpenXrOverlay openXr;
        private OverlaySettingsForm settings;
        private OverlaySnapshot presented;
        private LiveFrame lastFrame;
        private RunFormat lastGame;

        internal bool DesktopEnabled { get { return desktop != null; } }
        internal bool BrowserEnabled { get { return browser != null; } }
        internal bool OpenXrEnabled { get { return openXr != null; } }
        internal bool VrMouseAvailable { get { return openXr != null && openXr.MouseAvailable; } }
        internal CaptureState WindowState { get { return openXr == null ? CaptureState.Off : openXr.WindowState; } }
        private bool HasOutput { get { return DesktopEnabled || BrowserEnabled || OpenXrEnabled; } }

        internal LiveOverlay(LiveSession session, Preferences preferences)
        {
            this.session = session;
            this.preferences = preferences;
            session.Changed += OnFrame;
        }

        internal void Configure(Form owner)
        {
            if (settings == null || settings.IsDisposed)
                settings = new OverlaySettingsForm(this, preferences);
            if (!settings.Visible) settings.Show(owner);
            settings.Activate();
        }

        internal void AppearanceChanged()
        {
            if (settings != null && !settings.IsDisposed) settings.Close();
            presented = null;
            Apply();
            if (desktop != null) desktop.Invalidate();
        }

        internal void EnableDesktop(bool enabled, Screen screen)
        {
            if (enabled == DesktopEnabled) return;
            if (enabled)
            {
                desktop = new OverlayWindow(SavePosition);
                desktop.Present(Snapshot(), preferences.OverlayPosition, screen);
                desktop.Show();
            }
            else
            {
                desktop.Dispose();
                desktop = null;
            }
            presented = null;
            session.SetOverlayActive(HasOutput);
            Apply();
        }

        internal void EnableBrowser(bool enabled)
        {
            if (enabled == BrowserEnabled) return;
            if (enabled) browser = new OverlayPageServer(Snapshot());
            else
            {
                browser.Dispose();
                browser = null;
            }
            presented = null;
            session.SetOverlayActive(HasOutput);
            Apply();
        }

        internal void EnableOpenXr(bool enabled)
        {
            if (enabled == OpenXrEnabled) return;
            if (enabled)
            {
                var output = new OpenXrOverlay(preferences.VrHud, preferences.VrWindow);
                try
                {
                    output.StartMouse(preferences);
                    if (session.Game == RunFormat.IRacing) output.Present(Snapshot());
                }
                catch { output.Dispose(); throw; }
                openXr = output;
            }
            else
            {
                openXr.Dispose();
                openXr = null;
            }
            presented = null;
            session.SetOverlayActive(HasOutput);
        }

        internal void MoveDesktop()
        {
            if (desktop != null) desktop.BeginPlacement();
        }

        internal void PositionVr()
        {
            if (openXr != null) openXr.PositionPanels(preferences.VrHud, preferences.VrWindow);
        }

        internal void CenterVr()
        {
            if (openXr != null) openXr.CenterPanels();
        }

        internal void CaptureWindow(WindowTarget target)
        {
            if (openXr != null) openXr.CaptureWindow(target);
        }

        internal void StopWindow()
        {
            if (openXr != null) openXr.StopWindow();
        }

        internal void Apply()
        {
            if (!HasOutput) return;
            OverlaySnapshot state = Snapshot();
            if (state.Matches(presented)) return;
            presented = state;
            if (desktop != null) desktop.Present(state);
            if (browser != null) browser.Publish(state);
            if (openXr != null && session.Game == RunFormat.IRacing) openXr.Present(state);
        }

        private void SavePosition(Point position)
        {
            preferences.OverlayPosition = position;
            preferences.Save();
        }

        private OverlaySnapshot Snapshot()
        {
            return new OverlaySnapshot(session.Current, session.Game, preferences.OverlayMetrics, preferences.OverlayOpacity,
                preferences.OverlaySlipBands);
        }

        private void OnFrame()
        {
            if (openXr != null) openXr.Heartbeat(session.Game == RunFormat.IRacing);
            if (ReferenceEquals(lastFrame, session.Current) && lastGame == session.Game) return;
            lastFrame = session.Current;
            lastGame = session.Game;
            Apply();
        }

        public void Dispose()
        {
            session.Changed -= OnFrame;
            if (settings != null) settings.Dispose();
            if (desktop != null) desktop.Dispose();
            if (browser != null) browser.Dispose();
            if (openXr != null) openXr.Dispose();
        }
    }

    internal sealed class OverlayWindow : Form
    {
        private const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
        private readonly OverlayPainter painter = new OverlayPainter();
        private readonly Action<Point> savePosition;
        private OverlaySnapshot state;
        private bool placing, dragging;
        private Point grabOffset;
        private float scale = 1;

        internal OverlayWindow(Action<Point> savePosition)
        {
            this.savePosition = savePosition;
            Text = "Lap Dance Overlay";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams settings = base.CreateParams;
                settings.ExStyle |= WsExToolWindow | WsExNoActivate;
                if (!placing) settings.ExStyle |= WsExTransparent;
                return settings;
            }
        }

        internal void Present(OverlaySnapshot next, Point? initial = null, Screen firstScreen = null)
        {
            bool first = state == null;
            if (first)
                using (Graphics graphics = CreateGraphics()) scale = Math.Max(1, graphics.DpiX / 96);
            state = next;
            Size size = OverlayPainter.Measure(state, scale);
            if (first || ClientSize != size)
            {
                ClientSize = size;
                Chrome.Clip(this, 14 * scale);
                Rectangle working = (initial.HasValue ? Screen.FromPoint(initial.Value) : firstScreen ?? Screen.FromPoint(Location)).WorkingArea;
                Point candidate = first ? initial ?? new Point(working.Right - Width - 24, working.Top + 80) : Location;
                Location = new Point(Math.Max(working.Left, Math.Min(working.Right - Width, candidate.X)),
                    Math.Max(working.Top, Math.Min(working.Bottom - Height, candidate.Y)));
            }
            if (Opacity != state.Opacity / 100.0) Opacity = state.Opacity / 100.0;
            Invalidate();
        }

        internal void BeginPlacement()
        {
            SetPlacement(!placing);
        }

        private void SetPlacement(bool enabled)
        {
            placing = enabled;
            Cursor = enabled ? Cursors.SizeAll : Cursors.Default;
            if (IsHandleCreated) RecreateHandle();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!placing || e.Button != MouseButtons.Left) return;
            dragging = true;
            grabOffset = new Point(Cursor.Position.X - Left, Cursor.Position.Y - Top);
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) Location = new Point(Cursor.Position.X - grabOffset.X, Cursor.Position.Y - grabOffset.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging && e.Button == MouseButtons.Left) Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!dragging || Capture) return;
            dragging = false;
            savePosition(Location);
            BeginInvoke((Action)delegate { if (!IsDisposed && placing) SetPlacement(false); });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (state == null) return;
            e.Graphics.Clear(Theme.Background);
            painter.Draw(e.Graphics, state, ClientSize, scale,
                placing ? Ui.T("Перетащите оверлей", "Drag the overlay") : null);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) painter.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class OverlayPainter : IDisposable
    {
        private const int CellWidth = 170, CellHeight = 68, MarginSize = 8, Gap = 8, FooterHeight = 27;
        private readonly Font labels = Theme.Font(10, true), values = Theme.Font(26, true), footer = Theme.Font(9);

        internal static Size Measure(OverlaySnapshot state, float scale)
        {
            int rows = (state.Readings.Length + state.Columns - 1) / state.Columns;
            return new Size(Pixels(MarginSize * 2 + CellWidth * state.Columns + Gap * (state.Columns - 1), scale),
                Pixels(MarginSize * 2 + CellHeight * rows + Gap * (rows - 1) + FooterHeight, scale));
        }

        internal void Draw(Graphics g, OverlaySnapshot state, Size size, float scale, string placementHint = null)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath background = Chrome.Rounded(new RectangleF(0, 0, size.Width, size.Height), Pixels(14, scale)))
            using (var ink = new SolidBrush(Theme.Background)) g.FillPath(ink, background);
            for (int i = 0; i < state.Readings.Length; i++)
            {
                OverlayReading reading = state.Readings[i];
                int x = Pixels(MarginSize + (i % state.Columns) * (CellWidth + Gap), scale);
                int y = Pixels(MarginSize + (i / state.Columns) * (CellHeight + Gap), scale);
                bool darkSlipTile = Theme.IsLight && reading.Tone == "slip";
                Color muted = darkSlipTile ? Color.FromArgb(184, 194, 210) : Theme.Muted;
                Chrome.PaintFrame(g, new Rectangle(x, y, Pixels(CellWidth, scale), Pixels(CellHeight, scale)), Pixels(10, scale),
                    Theme.Background, darkSlipTile ? Color.FromArgb(28, 35, 46) : Theme.Surface, Theme.Border);
                Color tone = reading.Tint.Length != 0 ? ColorTranslator.FromHtml(reading.Tint) : darkSlipTile ? muted :
                    reading.Tone == "front" ? Theme.Blue : reading.Tone == "brake" ? Theme.Red :
                    reading.Tone == "gas" ? (Theme.IsLight ? Color.SeaGreen : Color.LightGreen) : Theme.Text;
                Theme.TextAt(g, reading.Label, labels, muted, x + Pixels(10, scale), y + Pixels(8, scale));
                Theme.TextAt(g, reading.Value, values, tone, x + Pixels(8, scale), y + Pixels(20, scale));
                float valueWidth = g.MeasureString(reading.Value, values).Width;
                Theme.TextAt(g, reading.Unit, footer, muted, x + valueWidth + Pixels(7, scale), y + Pixels(43, scale));
            }
            using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
            using (var ink = new SolidBrush(placementHint != null ? Theme.Accent : Theme.Muted))
                g.DrawString(placementHint ?? state.Status, footer, ink,
                    new RectangleF(Pixels(MarginSize + 5, scale), size.Height - Pixels(FooterHeight, scale),
                        size.Width - Pixels(25, scale), Pixels(FooterHeight - 4, scale)), format);
        }

        private static int Pixels(int size, float scale) { return (int)Math.Round(size * scale); }
        public void Dispose() { labels.Dispose(); values.Dispose(); footer.Dispose(); }
    }

    internal sealed class OverlaySettingsForm : Form
    {
        private readonly LiveOverlay overlay;
        private readonly Preferences preferences;
        private readonly CapsuleButton position, copy;
        private readonly TextBox address;
        private bool synchronizing;

        internal OverlaySettingsForm(LiveOverlay overlay, Preferences preferences)
        {
            this.overlay = overlay;
            this.preferences = preferences;
            Text = Ui.T("Игровой оверлей", "Game overlay");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(580, 452);
            BackColor = Theme.Background;
            Font = Theme.Font(10);
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(16) };
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 175));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            Controls.Add(page);
            page.Controls.Add(Caption(Ui.T("Игровой оверлей", "Game overlay"), 18, Theme.Text), 0, 0);

            var metrics = new CardPanel(12, true, false, Theme.Background) { ColumnCount = 2, RowCount = 6, Dock = DockStyle.Fill,
                BackColor = Theme.Surface, Padding = new Padding(12, 5, 12, 7), Margin = new Padding(0, 0, 0, 8) };
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int i = 0; i < 6; i++) metrics.RowStyles.Add(new RowStyle(SizeType.Percent, 100 / 6f));
            Label section = Caption(Ui.T("Показатели", "Metrics"), 11, Theme.Text);
            metrics.Controls.Add(section, 0, 0);
            metrics.Controls.Add(Caption(Ui.T("Угол увода · iRacing MX-5", "Slip angle · iRacing MX-5"), 9, Theme.Muted), 1, 0);
            for (int i = 0; i < OverlaySnapshot.Choices.Length; i++)
            {
                OverlayMetric metric = OverlaySnapshot.Choices[i];
                CheckBox check = Choice(OverlaySnapshot.Label(metric), (preferences.OverlayMetrics & metric) != 0);
                check.CheckedChanged += delegate { SelectMetric(metric, check); };
                metrics.Controls.Add(check, i / 5, 1 + i % 5);
            }
            page.Controls.Add(metrics, 0, 1);

            var outputs = new CardPanel(12, true, false, Theme.Background) { ColumnCount = 3, RowCount = 4, Dock = DockStyle.Fill,
                BackColor = Theme.Surface, Padding = new Padding(12, 6, 12, 6), Margin = new Padding(0, 0, 0, 5) };
            outputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            outputs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
            outputs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
            for (int i = 0; i < 4; i++) outputs.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
            CheckBox desktop = Choice(Ui.T("Поверх игры на мониторе", "Desktop overlay"), overlay.DesktopEnabled);
            desktop.CheckedChanged += delegate {
                overlay.EnableDesktop(desktop.Checked, Screen.FromControl(this));
                position.Enabled = desktop.Checked;
            };
            position = MainForm.ActionButton(Ui.T("Переместить", "Move"), 117, surrounding: Theme.Surface);
            position.Enabled = desktop.Checked;
            position.Click += delegate { overlay.MoveDesktop(); };
            var opacity = MainForm.ActionButton(OpacityValue(preferences.OverlayOpacity), 58, surrounding: Theme.Surface);
            opacity.AccessibleName = Ui.T("Непрозрачность, %", "Opacity, %");
            opacity.Click += delegate {
                var menu = MainForm.NewMenu(this);
                for (int amount = 50; amount <= 95; amount += 5)
                {
                    int chosen = amount;
                    menu.Items.Add(MainForm.MenuItem(OpacityValue(chosen), preferences.OverlayOpacity == chosen, true, delegate {
                        preferences.OverlayOpacity = chosen;
                        opacity.Text = OpacityValue(chosen);
                        Changed();
                    }));
                }
                menu.Show(opacity, 0, opacity.Height);
            };
            var opacityGroup = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            opacityGroup.Controls.Add(new Label { Text = Ui.T("Непрозр.", "Opacity"), AutoSize = true, ForeColor = Theme.Muted,
                Margin = new Padding(0, 10, 4, 0) });
            opacityGroup.Controls.Add(opacity);
            outputs.Controls.Add(desktop, 0, 0);
            outputs.Controls.Add(opacityGroup, 1, 0);
            outputs.Controls.Add(position, 2, 0);

            CheckBox nativeVr = Choice(Ui.T("В шлеме (Pimax OpenXR)", "In headset (Pimax OpenXR)"), overlay.OpenXrEnabled);
            nativeVr.Enabled = OpenXrOverlay.Available;
            nativeVr.CheckedChanged += delegate {
                SetOutput(nativeVr, overlay.EnableOpenXr, Ui.T("Не удалось подключить компонент OpenXR. Проверьте, что открыта одна копия Lap Dance.",
                    "Couldn't enable the OpenXR component. Check that only one copy of Lap Dance is running."));
            };
            outputs.Controls.Add(nativeVr, 0, 1);
            Label nativeHelp = Caption(OpenXrOverlay.Available
                ? Ui.T("Затем перезапустите iRacing в OpenXR", "Then restart iRacing in OpenXR mode")
                : Ui.T("Компонент VR отсутствует в сборке", "This build omits the VR component"), 9, Theme.Muted);
            outputs.Controls.Add(nativeHelp, 1, 1);
            outputs.SetColumnSpan(nativeHelp, 2);

            CheckBox vr = Choice(Ui.T("Панель Web Dashboard", "Web Dashboard feed"), overlay.BrowserEnabled);
            vr.CheckedChanged += delegate {
                SetOutput(vr, overlay.EnableBrowser, Ui.T("Не удалось открыть локальную страницу оверлея.", "Couldn't start the local overlay page."));
                UpdateAddress();
            };
            outputs.Controls.Add(vr, 0, 2);
            Label help = Caption(Ui.T("Вставьте адрес в Web Dashboard", "Paste the URL into Web Dashboard"), 9, Theme.Muted);
            outputs.Controls.Add(help, 1, 2);
            outputs.SetColumnSpan(help, 2);
            var addressCard = new CardPanel(8, true, false, Theme.Surface) { ColumnCount = 1, RowCount = 1, Dock = DockStyle.Fill,
                BackColor = Theme.Plot, Margin = new Padding(0, 3, 8, 2), Padding = new Padding(8, 5, 8, 0) };
            address = new TextBox { ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill,
                BackColor = Theme.Plot, ForeColor = Theme.Text, Margin = Padding.Empty,
                AccessibleName = Ui.T("Локальный адрес оверлея", "Local overlay URL") };
            addressCard.Controls.Add(address, 0, 0);
            copy = MainForm.ActionButton(Ui.T("Скопировать", "Copy URL"), 117, surrounding: Theme.Surface);
            copy.Click += delegate {
                try { Clipboard.SetText(OverlayPageServer.Address); }
                catch (ExternalException) { address.SelectAll(); address.Focus(); }
            };
            outputs.Controls.Add(addressCard, 0, 3);
            outputs.SetColumnSpan(addressCard, 2);
            outputs.Controls.Add(copy, 2, 3);
            page.Controls.Add(outputs, 0, 2);
            UpdateAddress();

            var footer = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
            var options = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var vrOptions = MainForm.ActionButton(Ui.T("Панели VR…", "VR panels…"), 124, surrounding: Theme.Background);
            vrOptions.Click += delegate {
                using (var dialog = new VrOverlaySettings(overlay, preferences)) dialog.ShowDialog(this);
            };
            var colors = MainForm.ActionButton(Ui.T("Цвет угла увода…", "Slip angle colors…"), 161, surrounding: Theme.Background);
            colors.Click += delegate {
                using (var dialog = new SlipColorSettings(overlay, preferences)) dialog.ShowDialog(this);
            };
            options.Controls.Add(vrOptions);
            options.Controls.Add(colors);
            footer.Controls.Add(options, 0, 0);
            var close = MainForm.ActionButton(Ui.T("Готово", "Done"), 110, true, surrounding: Theme.Background);
            close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            close.Click += delegate { Close(); };
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
            footer.Controls.Add(close, 1, 0);
            page.Controls.Add(footer, 0, 3);
        }

        private void SelectMetric(OverlayMetric metric, CheckBox check)
        {
            if (synchronizing) return;
            OverlayMetric selection = check.Checked ? preferences.OverlayMetrics | metric : preferences.OverlayMetrics & ~metric;
            if (selection == 0)
            {
                synchronizing = true;
                check.Checked = true;
                synchronizing = false;
                return;
            }
            preferences.OverlayMetrics = selection;
            Changed();
        }

        private void SetOutput(CheckBox check, Action<bool> enable, string failure)
        {
            if (synchronizing) return;
            try { enable(check.Checked); }
            catch (HttpListenerException) { OutputUnavailable(check, failure); }
            catch (IOException) { OutputUnavailable(check, failure); }
            catch (UnauthorizedAccessException) { OutputUnavailable(check, failure); }
            catch (SecurityException) { OutputUnavailable(check, failure); }
            catch (ExternalException) { OutputUnavailable(check, failure); }
        }

        private void OutputUnavailable(CheckBox check, string failure)
        {
            synchronizing = true;
            check.Checked = false;
            synchronizing = false;
            MessageBox.Show(this, failure, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void UpdateAddress()
        {
            copy.Enabled = address.Enabled = overlay.BrowserEnabled;
            address.Text = overlay.BrowserEnabled ? OverlayPageServer.Address : "";
        }

        private void Changed()
        {
            preferences.Save();
            overlay.Apply();
        }

        private static string OpacityValue(int percent) { return percent.ToString(Ui.Culture) + "%"; }

        private static CheckBox Choice(string title, bool active)
        {
            return new CheckBox { Text = title, Checked = active, ForeColor = Theme.Text, Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat, Margin = Padding.Empty, AutoEllipsis = true };
        }

        private static Label Caption(string text, int size, Color ink)
        {
            return new CaptionLabel { Text = text, Font = Theme.Font(size, true), ForeColor = ink, AutoEllipsis = true,
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
        }
    }
}
