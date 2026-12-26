using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class RaceForm : Form
    {
        private static readonly double[] Rates = { .5, 1, 2, 4 };
        private readonly Session session;
        private readonly RaceReplay replay;
        private readonly MapView map;
        private readonly RaceHud hudA, hudB;
        private readonly Timer timer = new Timer { Interval = 16 };
        private readonly TrackBar timeline;
        private readonly Label timing, attribution;
        private readonly Button play, rate, mapStyle;
        private int speed = 1, previousTenth = -1;
        private bool scrubbing, resume;

        internal RaceForm(Comparison data, TrackMode mode, Icon icon)
        {
            session = new Session(this);
            replay = new RaceReplay(data);
            Text = "Lap Dance · " + Ui.T("Гонка", "Race");
            Icon = icon;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = Theme.Font(10);
            StartPosition = FormStartPosition.CenterParent;
            Rectangle available = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(1230, available.Width - 20), Math.Min(815, available.Height - 20));
            MinimumSize = new Size(Math.Min(690, available.Width), Math.Min(510, available.Height));
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            KeyPreview = true;

            TableLayoutPanel root = Grid(1, 3, Theme.Background);
            root.Padding = new Padding(12);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 81));
            Controls.Add(root);

            TableLayoutPanel header = Grid(2, 1, Theme.Surface);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 318));
            Label title = LabelFor(Ui.T("Гонка · Повтор двух кругов", "Race · Two-lap replay"), 15);
            title.Padding = new Padding(11, 0, 0, 0);
            header.Controls.Add(title, 0, 0);
            FlowLayoutPanel mapActions = Actions(FlowDirection.RightToLeft);
            header.Controls.Add(mapActions, 1, 0);
            Button close = MainForm.ActionButton(Ui.T("К сравнению", "Back to comparison"), 132);
            close.Click += delegate { Close(); };
            mapActions.Controls.Add(close);
            Button fit = MainForm.ActionButton(Ui.T("Вся карта", "Fit map"), 80);
            fit.Click += delegate { map.FitLap(); };
            mapActions.Controls.Add(fit);
            mapStyle = MainForm.ActionButton("", 82);
            mapStyle.Click += delegate { SetMap(map.Mode == TrackMode.Photo ? TrackMode.Diagram : TrackMode.Photo); };
            mapStyle.Visible = data.DetailedMap != null;
            mapActions.Controls.Add(mapStyle);
            root.Controls.Add(header, 0, 0);

            TableLayoutPanel workspace = Grid(2, 1, Theme.Background);
            workspace.Margin = new Padding(0, 8, 0, 8);
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            TableLayoutPanel mapCard = Grid(1, 2, Theme.Plot);
            mapCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            mapCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            map = new MapView(session, replay) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            attribution = LabelFor("", 8);
            attribution.ForeColor = Theme.Muted;
            attribution.Padding = new Padding(9, 0, 0, 0);
            mapCard.Controls.Add(map, 0, 0);
            mapCard.Controls.Add(attribution, 0, 1);
            workspace.Controls.Add(mapCard, 0, 0);
            session.Replace(data);
            SetMap(mode == TrackMode.Photo && data.DetailedMap != null ? TrackMode.Photo : TrackMode.Diagram);

            TableLayoutPanel inputs = Grid(1, 2, Theme.Background);
            inputs.Margin = new Padding(8, 0, 0, 0);
            inputs.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            inputs.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            hudA = new RaceHud(replay.A, "A", Theme.Red) { Margin = new Padding(0, 0, 0, 4) };
            hudB = new RaceHud(replay.B, "B", Theme.Blue) { Margin = new Padding(0, 4, 0, 0) };
            inputs.Controls.Add(hudA, 0, 0);
            inputs.Controls.Add(hudB, 0, 1);
            workspace.Controls.Add(inputs, 1, 0);
            root.Controls.Add(workspace, 0, 1);

            TableLayoutPanel transport = Grid(1, 2, Theme.Surface);
            transport.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            transport.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            TableLayoutPanel controls = Grid(2, 1, Theme.Surface);
            controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 264));
            controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            FlowLayoutPanel actions = Actions(FlowDirection.LeftToRight);
            actions.Padding = new Padding(6, 4, 0, 0);
            play = MainForm.ActionButton("", 92, true);
            play.Click += delegate { TogglePlay(); };
            Button restart = MainForm.ActionButton(Ui.T("К старту", "To start"), 88);
            restart.Click += delegate { replay.Seek(0); DrawFrame(true); };
            rate = MainForm.ActionButton("", 55);
            rate.Click += delegate { ChangeRate(); };
            actions.Controls.Add(play); actions.Controls.Add(restart); actions.Controls.Add(rate);
            controls.Controls.Add(actions, 0, 0);
            timing = LabelFor("", 10);
            timing.TextAlign = ContentAlignment.MiddleRight;
            timing.Padding = new Padding(0, 0, 12, 0);
            controls.Controls.Add(timing, 1, 0);
            transport.Controls.Add(controls, 0, 0);

            timeline = new TrackBar {
                Dock = DockStyle.Fill, TickStyle = TickStyle.None, AutoSize = false, Maximum = 10000,
                Margin = new Padding(7, 0, 7, 4), SmallChange = 50, LargeChange = 250,
                BackColor = Theme.Surface, AccessibleName = Ui.T("Время гонки", "Race timeline")
            };
            timeline.MouseDown += delegate {
                scrubbing = true; resume = replay.Playing;
                replay.Pause(); DrawFrame(true);
            };
            timeline.MouseUp += delegate { EndScrub(); };
            timeline.MouseCaptureChanged += delegate { if (!timeline.Capture) EndScrub(); };
            timeline.Scroll += delegate {
                replay.Seek(replay.Duration * timeline.Value / timeline.Maximum);
                DrawFrame(true);
            };
            transport.Controls.Add(timeline, 0, 1);
            root.Controls.Add(transport, 0, 2);
            timer.Tick += delegate { replay.Advance(); DrawFrame(false); };
            DrawFrame(true);
        }

        private void SetMap(TrackMode mode)
        {
            map.SetMode(mode);
            map.FitLap();
            bool aerial = mode == TrackMode.Photo;
            mapStyle.Text = aerial ? Ui.T("Схема", "Diagram") : Ui.T("Аэрофото", "Aerial");
            attribution.Text = aerial ? "PNOA 2023 · SCNE · CC BY 4.0" :
                Ui.T("Колёсико — масштаб · СКМ — сдвиг · ПКМ — поворот", "Wheel to zoom · Middle mouse to pan · Right mouse to rotate");
        }

        private void TogglePlay()
        {
            if (replay.Playing) replay.Pause();
            else replay.Play();
            DrawFrame(true);
        }

        private void ChangeRate()
        {
            speed = (speed + 1) % Rates.Length;
            replay.SetRate(Rates[speed]);
            DrawFrame(true);
        }

        private void EndScrub()
        {
            if (!scrubbing) return;
            scrubbing = false;
            if (resume && replay.Elapsed < replay.Duration) replay.Play();
            DrawFrame(true);
        }

        private void DrawFrame(bool force)
        {
            if (timer.Enabled != replay.Playing) timer.Enabled = replay.Playing;
            map.RaceFrame();
            hudA.Invalidate(); hudB.Invalidate();
            int tick = (int)(replay.Elapsed * 10);
            if (!force && replay.Playing && tick == previousTenth) return;
            previousTenth = tick;
            if (!scrubbing) timeline.Value = (int)Math.Round(replay.Elapsed / replay.Duration * timeline.Maximum);
            play.Text = replay.Playing ? Ui.T("Пауза", "Pause") : Ui.T("Старт", "Play");
            rate.Text = Rates[speed].ToString("0.#", CultureInfo.InvariantCulture) + "×";
            timing.Text = RaceTime(replay.Elapsed) + " / " + RaceTime(replay.Duration) +
                "     ·     Δ A − B   " + Values.Signed(replay.Gap, 2) + Ui.T(" с", " s");
        }

        private static string RaceTime(double seconds)
        {
            int tenths = (int)Math.Round(seconds * 10);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}.{2}", tenths / 600, tenths / 10 % 60, tenths % 10);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key == Keys.Escape) { Close(); return true; }
            if (key == Keys.Space && !(ActiveControl is Button)) { TogglePlay(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); session.Dispose(); }
            base.Dispose(disposing);
        }

        private static TableLayoutPanel Grid(int columns, int rows, Color background)
        {
            TableLayoutPanel grid = new TableLayoutPanel {
                ColumnCount = columns, RowCount = rows, Dock = DockStyle.Fill,
                BackColor = background, Margin = Padding.Empty, Padding = Padding.Empty
            };
            if (columns == 1) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            if (rows == 1) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return grid;
        }

        private static FlowLayoutPanel Actions(FlowDirection direction)
        {
            return new FlowLayoutPanel {
                Dock = DockStyle.Fill, FlowDirection = direction, WrapContents = false,
                Margin = Padding.Empty, Padding = new Padding(0, 6, 4, 0)
            };
        }

        private static Label LabelFor(string text, float size)
        {
            return new Label {
                Text = text, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty, Font = Theme.Font(size, true), ForeColor = Theme.Text
            };
        }
    }

    internal sealed class RaceHud : Control
    {
        private readonly RaceReplay.Car car;
        private readonly string slot, driver;
        private readonly Color accent, throttle, brake, wheel;
        private readonly Font nameFont = Theme.Font(11, true), bodyFont = Theme.Font(9, true), noteFont = Theme.Font(8);
        private readonly PointF[] points = new PointF[RaceReplay.Car.HistorySteps + 1];
        private readonly StringFormat trimmed = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        internal RaceHud(RaceReplay.Car car, string slot, Color accent)
        {
            this.car = car; this.slot = slot; this.accent = accent;
            this.driver = string.IsNullOrWhiteSpace(car.Lap.Driver) ? car.Lap.FileName : car.Lap.Driver;
            throttle = Theme.IsLight ? Color.FromArgb(19, 123, 45) : Color.FromArgb(102, 221, 96);
            brake = Theme.Red;
            wheel = Theme.Muted;
            Dock = DockStyle.Fill;
            AccessibleName = slot + " · " + driver + " · " + Ui.T("Инпуты", "Inputs");
            BackColor = Theme.Surface;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = g.DpiX / 96;
            float pad = 12 * scale;
            using (Pen edge = new Pen(Theme.Border)) g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
            using (SolidBrush chip = new SolidBrush(accent)) g.FillRectangle(chip, pad, 14 * scale, 4 * scale, 12 * scale);
            using (SolidBrush ink = new SolidBrush(Theme.Text))
                g.DrawString(slot + "  " + driver, nameFont, ink, new RectangleF(2 * pad, 10 * scale, Math.Max(0, Width - 3 * pad), 25 * scale), trimmed);

            string speed = "≈ " + Math.Round(car.Speed) + Ui.T(" км/ч", " km/h");
            string gear = car.Position.Gear == 0 ? "N" : car.Position.Gear.ToString();
            string engine = double.IsNaN(car.Rpm) ? "" : "  ·  " + Math.Round(car.Rpm) + Ui.T(" об/мин", " rpm");
            string finished = car.Finished ? Ui.T("  ·  финиш", "  ·  finished") : "";
            using (SolidBrush ink = new SolidBrush(Theme.Muted))
                g.DrawString(speed + "  ·  " + gear + engine + finished, noteFont, ink,
                    new RectangleF(pad, 36 * scale, Math.Max(0, Width - 2 * pad), 20 * scale), trimmed);

            float legend = 57 * scale;
            Theme.TextAt(g, Ui.T("Газ ", "Throttle ") + Math.Round(car.Position.Gas * 100) + "%", bodyFont, throttle, pad, legend);
            Theme.TextAt(g, Ui.T("Тормоз ", "Brake ") + Math.Round(car.Position.Brake * 100) + "%", bodyFont, brake, Width * .34f, legend);
            string direction = car.HasWheel ? Math.Round(car.Steering) + "°" : "IBT";
            Theme.TextAt(g, Ui.T("Руль ", "Steer ") + direction, bodyFont, wheel, Width * .67f, legend);

            float meterWidth = 20 * scale;
            RectangleF box = new RectangleF(pad + meterWidth, 80 * scale, Math.Max(1, Width - 2 * pad - meterWidth),
                Math.Max(1, Height - 108 * scale));
            Meter(g, pad, box, scale, 0, car.Position.Gas, throttle);
            Meter(g, pad + 6 * scale, box, scale, 0, car.Position.Brake, brake);
            if (car.HasWheel)
                Meter(g, pad + 12 * scale, box, scale, .5, car.Wheel[car.Count - 1], wheel);
            using (SolidBrush background = new SolidBrush(Theme.Plot)) g.FillRectangle(background, box);
            using (Pen grid = new Pen(Theme.Grid))
            {
                for (int i = 0; i <= 4; i++)
                {
                    float x = box.Left + box.Width * i / 4;
                    g.DrawLine(grid, x, box.Top, x, box.Bottom);
                }
                g.DrawLine(grid, box.Left, box.Top + box.Height / 2, box.Right, box.Top + box.Height / 2);
                g.DrawLine(grid, box.Left, box.Bottom, box.Right, box.Bottom);
            }
            Trace(g, box, car.Gas, throttle, scale);
            Trace(g, box, car.Brake, brake, scale);
            if (car.HasWheel) Trace(g, box, car.Wheel, wheel, scale);
            Theme.TextAt(g, Ui.T("−4 с", "−4 s"), noteFont, Theme.Muted, box.Left, box.Bottom + 4 * scale);
            string now = Ui.T("Сейчас", "Now");
            Theme.TextAt(g, now, noteFont, Theme.Muted, box.Right - g.MeasureString(now, noteFont).Width, box.Bottom + 4 * scale);
        }

        private static void Meter(Graphics g, float x, RectangleF plot, float scale, double zero, double value, Color color)
        {
            float end = plot.Bottom - (float)value * plot.Height;
            float baseline = plot.Bottom - (float)zero * plot.Height;
            using (SolidBrush track = new SolidBrush(Theme.Mix(Theme.Plot, color, .22)))
            using (SolidBrush fill = new SolidBrush(color))
            {
                g.FillRectangle(track, x, plot.Top, 4 * scale, plot.Height);
                g.FillRectangle(fill, x, Math.Min(end, baseline), 4 * scale, Math.Abs(end - baseline));
            }
        }

        private void Trace(Graphics g, RectangleF box, double[] values, Color color, float scale)
        {
            float width = (float)(box.Width * car.HistoryWidth);
            for (int i = 0; i < car.Count; i++)
            {
                float x = car.Count > 1 ? box.Right - width + width * i / (car.Count - 1) : box.Right;
                points[i] = new PointF(x, box.Bottom - (float)values[i] * box.Height);
            }
            using (Pen trace = Theme.TrackPen(color, 1.4f * scale))
            {
                if (car.Count == points.Length) g.DrawLines(trace, points);
                else if (car.Count > 1)
                {
                    using (GraphicsPath line = new GraphicsPath())
                    {
                        for (int i = 1; i < car.Count; i++) line.AddLine(points[i - 1], points[i]);
                        g.DrawPath(trace, line);
                    }
                }
                PointF end = points[car.Count - 1];
                using (SolidBrush fill = new SolidBrush(color))
                    g.FillEllipse(fill, end.X - 2 * scale, end.Y - 2 * scale, 4 * scale, 4 * scale);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { nameFont.Dispose(); bodyFont.Dispose(); noteFont.Dispose(); trimmed.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
