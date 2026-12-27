using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class RacePanel : UserControl
    {
        private static readonly double[] Rates = { .25, .5, .75, 1, 1.25, 1.5, 2, 4 };
        private readonly Session session;
        private readonly RaceReplay replay;
        private readonly MapView map;
        private readonly Panel viewport;
        private readonly Label attribution;
        private readonly CapsuleButton choose3D;
        private readonly Button elevationButton;
        private ReplayView3D preview;
        private TrackElevation elevation;
        private bool view3D;
        private readonly RaceHud hudA, hudB;
        private readonly Timer timer = new Timer { Interval = 16 };
        private readonly Stopwatch frameClock = Stopwatch.StartNew();
        private readonly TrackBar timeline;
        private readonly RaceClock timing;
        private readonly string totalTime;
        private readonly CapsuleButton play, follow;
        private readonly Button rate;
        private readonly ToolTip playerTips = new ToolTip();
        private ContextMenuStrip speedMenu;
        private int previousTenth = -1;
        private long lastHud;
        private bool scrubbing, resume;

        internal RacePanel(Comparison data, TrackMode mode, RacePanel previous, TrackElevation elevation = null, Action importElevation = null)
        {
            session = new Session(this);
            replay = previous == null ? new RaceReplay(data) : previous.replay;
            totalTime = RaceTime((int)Math.Round(replay.Duration * 10));
            this.elevation = elevation;
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = Theme.Font(10);

            TableLayoutPanel root = Grid(1, 3, Theme.Background);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 81));
            Controls.Add(root);

            TableLayoutPanel header = Grid(2, 1, Theme.Surface);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bool has3D = data.RecordedLap != null || (data.DetailedMap != null && data.DetailedMap.Surface != null);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, has3D ? (importElevation == null ? 326 : 444) : 249));
            Label title = LabelFor(replay.HasReference ? Ui.T("Гонка · Повтор двух кругов", "Race · Two-lap replay") :
                Ui.T("Повтор круга", "Lap replay"), 15);
            title.Padding = new Padding(11, 0, 0, 0);
            header.Controls.Add(title, 0, 0);
            FlowLayoutPanel mapActions = Actions(FlowDirection.RightToLeft);
            header.Controls.Add(mapActions, 1, 0);
            Button fit = MainForm.ActionButton(Ui.T("Вся трасса", "Fit track"), 116, glyph: Glyph.Fit);
            fit.Click += delegate { if (view3D) preview.FitTrack(); else map.FitLap(); };
            mapActions.Controls.Add(fit);
            follow = MainForm.ActionButton(Ui.T("Слежение", "Follow"), 107, glyph: Glyph.Follow);
            follow.Click += delegate { if (view3D) preview.SetFollow(!preview.Following); else map.SetFollow(!map.Following); };
            mapActions.Controls.Add(follow);
            if (has3D)
            {
                choose3D = MainForm.ActionButton("3D", 67);
                choose3D.AccessibleName = Ui.T("Переключить 3D-повтор", "Toggle 3D replay");
                choose3D.Click += delegate { SwitchView(!view3D); };
                mapActions.Controls.Add(choose3D);
                if (importElevation != null)
                {
                    elevationButton = MainForm.ActionButton(Ui.T("Рельеф…", "Elevation…"), 110, glyph: Glyph.Layers);
                    elevationButton.AccessibleDescription = Ui.T("Импортировать профиль высот из .ibt", "Import an elevation profile from .ibt");
                    elevationButton.Click += delegate { importElevation(); };
                    mapActions.Controls.Add(elevationButton);
                }
            }
            root.Controls.Add(header, 0, 0);

            TableLayoutPanel workspace = Grid(2, 1, Theme.Background);
            workspace.Margin = new Padding(0, 8, 0, 8);
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            TableLayoutPanel mapCard = Grid(1, 2, Theme.Plot);
            mapCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            mapCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            map = new MapView(session, replay) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            attribution = LabelFor(ViewHint(false), 8);
            viewport = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Plot };
            viewport.Controls.Add(map);
            attribution.ForeColor = Theme.Muted;
            attribution.Padding = new Padding(9, 0, 0, 0);
            mapCard.Controls.Add(viewport, 0, 0);
            mapCard.Controls.Add(attribution, 0, 1);
            workspace.Controls.Add(mapCard, 0, 0);
            session.Replace(data);
            map.ShowLinesOnly(mode == TrackMode.Off);
            if (previous != null) map.RestoreCamera(previous.map);
            map.FollowChanged += UpdateFollow;
            UpdateFollow();

            TableLayoutPanel inputs = Grid(1, replay.HasReference ? 2 : 1, Theme.Background);
            inputs.Margin = new Padding(8, 0, 0, 0);
            hudA = new RaceHud(replay.A, "A", Theme.Red) { Margin = replay.HasReference ? new Padding(0, 0, 0, 4) : Padding.Empty };
            inputs.Controls.Add(hudA, 0, 0);
            if (replay.HasReference)
            {
                inputs.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                inputs.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                hudB = new RaceHud(replay.B, "B", Theme.Blue) { Margin = new Padding(0, 4, 0, 0) };
                inputs.Controls.Add(hudB, 0, 1);
            }
            workspace.Controls.Add(inputs, 1, 0);
            root.Controls.Add(workspace, 0, 1);

            TableLayoutPanel transport = Grid(1, 2, Theme.Surface);
            transport.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            transport.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            TableLayoutPanel controls = Grid(2, 1, Theme.Surface);
            controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 575));
            controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            FlowLayoutPanel actions = Actions(FlowDirection.LeftToRight);
            actions.Padding = new Padding(6, 4, 0, 0);
            actions.Controls.Add(PlayerButton("", 38, Ui.T("К началу", "Go to start"),
                "Home", () => SeekTo(0), Glyph.Restart));
            actions.Controls.Add(PlayerButton(Ui.T("−5 с", "−5 s"), 58, Ui.T("На 5 секунд назад", "Back 5 seconds"),
                "↓ / Shift+←", () => SeekBy(-5)));
            actions.Controls.Add(PlayerButton(Ui.T("−1 с", "−1 s"), 58, Ui.T("На 1 секунду назад", "Back 1 second"),
                "←", () => SeekBy(-1)));
            play = PlayerButton("", 94, Ui.T("Старт или пауза", "Play or pause"),
                Ui.T("Пробел", "Space"), TogglePlay, Glyph.Play, true);
            actions.Controls.Add(play);
            actions.Controls.Add(PlayerButton(Ui.T("+1 с", "+1 s"), 58, Ui.T("На 1 секунду вперёд", "Forward 1 second"),
                "→", () => SeekBy(1)));
            actions.Controls.Add(PlayerButton(Ui.T("+5 с", "+5 s"), 58, Ui.T("На 5 секунд вперёд", "Forward 5 seconds"),
                "↑ / Shift+→", () => SeekBy(5)));
            actions.Controls.Add(PlayerButton("", 38, Ui.T("К концу", "Go to end"),
                "End", () => SeekTo(replay.Duration), Glyph.Finish));
            rate = PlayerButton(RateLabel(replay.Rate) + " ▾", 96,
                Ui.T("Скорость воспроизведения", "Playback speed"), "", ShowSpeedMenu, Glyph.Clock);
            rate.Margin = new Padding(11, 0, 3, 0);
            actions.Controls.Add(rate);
            controls.Controls.Add(actions, 0, 0);
            timing = new RaceClock();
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
            timeline.Scroll += delegate { SeekTo(replay.Duration * timeline.Value / timeline.Maximum); };
            transport.Controls.Add(timeline, 0, 1);
            root.Controls.Add(transport, 0, 2);
            timer.Tick += delegate { replay.Advance(false); DrawFrame(false); };
            if (has3D && previous != null && previous.preview != null)
            {
                CreatePreview();
                preview.RestoreCamera(previous.preview);
                SwitchView(previous.view3D);
            }
            DrawFrame(true);
        }

        internal void SetMapMode(TrackMode mode) { map.ShowLinesOnly(mode == TrackMode.Off); }
        internal void RefreshFrame() { DrawFrame(true); }

        internal void SetElevation(TrackElevation profile)
        {
            elevation = profile;
            if (preview != null) preview.SetElevation(profile, true);
            attribution.Text = ViewHint(view3D);
        }

        internal void SetElevationBusy(bool busy)
        {
            if (elevationButton == null) return;
            elevationButton.Enabled = !busy;
            elevationButton.Text = busy ? Ui.T("Чтение…", "Reading…") : Ui.T("Рельеф…", "Elevation…");
        }

        internal void Pause()
        {
            replay.Pause(); resume = false;
            DrawFrame(true);
        }

        private string ViewHint(bool experimental)
        {
            string navigation = Ui.T("Колёсико — масштаб · СКМ — сдвиг · ПКМ — поворот",
                "Wheel to zoom · Middle mouse to pan · Right mouse to orbit");
            if (!experimental) return navigation;
            bool hasRoad = session.Data.DetailedMap != null && session.Data.DetailedMap.Surface != null;
            string source = elevation == null ? (hasRoad ? Ui.T("Плоская схема", "Flat track preview") : Ui.T("Траектория GPS", "GPS trajectory")) :
                string.Format(CultureInfo.CurrentCulture, Ui.T("Рельеф IBT · перепад {0:0.#} м", "IBT elevation · {0:0.#} m range"),
                    elevation.Maximum - elevation.Minimum);
            if (!hasRoad && elevation != null) source = Ui.T("Траектория GPS", "GPS trajectory") + "  ·  " + source;
            return source + "  ·  " + navigation;
        }

        private void CreatePreview()
        {
            preview = new ReplayView3D(session.Data, replay) { Visible = false };
            if (elevation != null) preview.SetElevation(elevation, false);
            preview.FollowChanged += UpdateFollow;
            viewport.Controls.Add(preview);
        }

        private void SwitchView(bool experimental)
        {
            if (experimental && preview == null) CreatePreview();
            view3D = experimental;
            map.Visible = !experimental;
            if (preview != null)
            {
                preview.Visible = experimental;
                if (experimental)
                {
                    preview.BringToFront();
                    if (ContainsFocus) preview.Focus();
                }
            }
            attribution.Text = ViewHint(experimental);
            choose3D.Primary = experimental;
            choose3D.AccessibleDescription = experimental ? Ui.T("Включено", "On") : Ui.T("Выключено", "Off");
            choose3D.Invalidate();
            UpdateFollow();
            DrawFrame(true);
        }

        private void UpdateFollow()
        {
            bool following = view3D ? preview.Following : map.Following;
            follow.Primary = following;
            follow.AccessibleDescription = following ? Ui.T("Включено", "On") : Ui.T("Выключено", "Off");
            follow.Invalidate();
        }

        private void TogglePlay()
        {
            if (replay.Playing) replay.Pause();
            else replay.Play();
            DrawFrame(true);
        }

        private CapsuleButton PlayerButton(string text, int width, string name, string shortcut, Action action,
            Glyph glyph = Glyph.None, bool primary = false)
        {
            CapsuleButton button = MainForm.ActionButton(text, width, primary, glyph);
            button.AccessibleName = name;
            playerTips.SetToolTip(button, shortcut.Length == 0 ? name : name + " (" + shortcut + ")");
            button.Click += delegate { action(); };
            return button;
        }

        private static string RateLabel(double value)
        {
            return value.ToString("0.##", CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "ru-RU")) + "×";
        }

        internal bool SpeedMenuOpen { get { return speedMenu != null && speedMenu.Visible; } }

        private void ShowSpeedMenu()
        {
            if (SpeedMenuOpen) return;
            ContextMenuStrip menu = MainForm.NewMenu(this);
            speedMenu = menu;
            menu.AccessibleName = rate.AccessibleName;
            menu.Closed += delegate { speedMenu = null; };
            foreach (double value in Rates)
                menu.Items.Add(MainForm.MenuItem(RateLabel(value), value == replay.Rate, true, () => {
                    replay.SetRate(value);
                    rate.Text = RateLabel(value) + " ▾";
                    DrawFrame(true);
                }));
            menu.Show(rate, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
        }

        private void SeekTo(double seconds)
        {
            replay.Seek(seconds);
            DrawFrame(true);
        }

        private void SeekBy(double seconds)
        {
            if (replay.Playing) replay.Advance(false);
            SeekTo(replay.Elapsed + seconds);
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
            bool wasPlaying = timer.Enabled;
            if (wasPlaying != replay.Playing) timer.Enabled = replay.Playing;
            if (view3D) preview.Frame(force);
            else map.RaceFrame(force);
            long now = frameClock.ElapsedMilliseconds;
            if (force || !replay.Playing || now - lastHud >= 31)
            {
                lastHud = now;
                if (replay.A.ReadInputs() || force) hudA.Invalidate();
                if (hudB != null && (replay.B.ReadInputs() || force)) hudB.Invalidate();
            }
            if (force || wasPlaying != replay.Playing)
            {
                play.Text = replay.Playing ? Ui.T("Пауза", "Pause") : Ui.T("Старт", "Play");
                play.Glyph = replay.Playing ? Glyph.Pause : Glyph.Play;
            }
            int tick = (int)Math.Round(replay.Elapsed * 10);
            if (!force && replay.Playing && tick == previousTenth) return;
            previousTenth = tick;
            int position = (int)Math.Round(replay.Elapsed / replay.Duration * timeline.Maximum);
            if (!scrubbing && timeline.Value != position) timeline.Value = position;
            string clock = RaceTime(tick) + " / " + totalTime;
            double gap = replay.Gap;
            if (replay.A.Lap.IsRally) clock = "≈ " + clock;
            else if (!double.IsNaN(gap)) clock += "     ·     Δ A − B   " + Values.Signed(gap, 2) + Ui.T(" с", " s");
            timing.ShowTime(clock);
        }

        private static string RaceTime(int tenths)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}.{2}", tenths / 600, tenths / 10 % 60, tenths % 10);
        }

        internal bool HandlePlaybackKey(Keys key, bool repeating)
        {
            switch (key)
            {
                case Keys.Space: if (!repeating) TogglePlay(); return true;
                case Keys.Left: SeekBy(-1); return true;
                case Keys.Right: SeekBy(1); return true;
                case Keys.Down:
                case Keys.Shift | Keys.Left: SeekBy(-5); return true;
                case Keys.Up:
                case Keys.Shift | Keys.Right: SeekBy(5); return true;
                case Keys.Home: SeekTo(0); return true;
                case Keys.End: SeekTo(replay.Duration); return true;
                default: return false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (speedMenu != null) speedMenu.Dispose();
                playerTips.Dispose();
                timer.Dispose();
                session.Dispose();
            }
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

    internal sealed class RaceClock : Control
    {
        private readonly Font digits = Theme.Font(10, true);
        private string caption = "";

        internal RaceClock()
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            AccessibleName = Ui.T("Время повтора", "Replay time");
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        }

        internal void ShowTime(string value)
        {
            if (value == caption) return;
            caption = value;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            Rectangle text = ClientRectangle;
            text.Width = Math.Max(0, text.Width - 12);
            TextRenderer.DrawText(e.Graphics, caption, digits, text, ForeColor, TextFormatFlags.Right |
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) digits.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class RaceHud : Control
    {
        private readonly RaceReplay.Car car;
        private readonly string slot, driver;
        private readonly Color accent, throttle, brake, wheel, handbrake;
        private readonly Font nameFont = Theme.Font(11, true), bodyFont = Theme.Font(9, true), noteFont = Theme.Font(8);
        private PointF[] points = new PointF[0];
        private readonly StringFormat trimmed = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        internal RaceHud(RaceReplay.Car car, string slot, Color accent)
        {
            this.car = car; this.slot = slot; this.accent = accent;
            this.driver = string.IsNullOrWhiteSpace(car.Lap.Driver) ? car.Lap.FileName : car.Lap.Driver;
            throttle = Theme.IsLight ? Color.FromArgb(19, 123, 45) : Color.FromArgb(102, 221, 96);
            brake = Theme.Red;
            wheel = Theme.Muted;
            handbrake = Theme.IsLight ? Color.DarkViolet : Color.Plum;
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

            string speed = (car.Lap.FromIbt ? "" : "≈ ") + Values.Number(car.Speed, 0) + Ui.T(" км/ч", " km/h");
            string gear = Values.Gear(car.Gear);
            string engine = double.IsNaN(car.Rpm) ? "" : "  ·  " + Math.Round(car.Rpm) + Ui.T(" об/мин", " rpm");
            string finished = car.Finished ? (car.Lap.IsRally ? Ui.T("  ·  конец записи", "  ·  end of recording") : Ui.T("  ·  финиш", "  ·  finished")) : "";
            using (SolidBrush ink = new SolidBrush(Theme.Muted))
                g.DrawString(speed + "  ·  " + gear + engine + finished, noteFont, ink,
                    new RectangleF(pad, 36 * scale, Math.Max(0, Width - 2 * pad), 20 * scale), trimmed);

            float legend = 57 * scale;
            int current = car.Count - 1;
            bool manual = car.Lap.Has(Signal.Handbrake);
            Theme.TextAt(g, Ui.T("Газ ", "Throttle ") + Percent(car.Gas[current]), bodyFont, throttle, pad, legend);
            Theme.TextAt(g, Ui.T("Тормоз ", "Brake ") + Percent(car.Brake[current]), bodyFont, brake, Width * .29f, legend);
            string direction = car.Lap.IsRally ? Percent(car.Steering) : double.IsNaN(car.Steering) ?
                (car.Lap.FromIbt ? "—" : "IBT") : Values.Number(car.Steering, 0) + "°";
            Theme.TextAt(g, Ui.T("Руль ", "Steer ") + direction, bodyFont, wheel, Width * (manual ? .53f : .67f), legend);
            if (manual) Theme.TextAt(g, Ui.T("Ручник ", "Handbrake ") + Percent(car.Handbrake[current]), bodyFont, handbrake, Width * .74f, legend);

            float meterWidth = 20 * scale;
            RectangleF box = new RectangleF(pad + meterWidth, 80 * scale, Math.Max(1, Width - 2 * pad - meterWidth),
                Math.Max(1, Height - 108 * scale));
            Meter(g, pad, box, scale, 0, car.Gas[current], throttle);
            Meter(g, pad + 6 * scale, box, scale, 0, car.Brake[current], brake);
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
            if (points.Length != car.Count) points = new PointF[car.Count];
            // A wider throttle stroke keeps both colors visible when the pedals share a level.
            Trace(g, box, car.Gas, throttle, 2.5f * scale);
            Trace(g, box, car.Brake, brake, 1.25f * scale);
            if (car.HasWheel) Trace(g, box, car.Wheel, wheel, 1.4f * scale);
            if (manual) Trace(g, box, car.Handbrake, handbrake, 1.4f * scale);
            Theme.TextAt(g, Ui.T("−4 с", "−4 s"), noteFont, Theme.Muted, box.Left, box.Bottom + 4 * scale);
            string now = Ui.T("Сейчас", "Now");
            Theme.TextAt(g, now, noteFont, Theme.Muted, box.Right - g.MeasureString(now, noteFont).Width, box.Bottom + 4 * scale);
        }

        private static string Percent(double value) { return double.IsNaN(value) ? "—" : Values.Number(value * 100, 0) + "%"; }

        private static void Meter(Graphics g, float x, RectangleF plot, float scale, double zero, double value, Color color)
        {
            if (double.IsNaN(value)) return;
            float end = plot.Bottom - (float)value * plot.Height;
            float baseline = plot.Bottom - (float)zero * plot.Height;
            using (SolidBrush track = new SolidBrush(Theme.Mix(Theme.Plot, color, .22)))
            using (SolidBrush fill = new SolidBrush(color))
            {
                g.FillRectangle(track, x, plot.Top, 4 * scale, plot.Height);
                g.FillRectangle(fill, x, Math.Min(end, baseline), 4 * scale, Math.Abs(end - baseline));
            }
        }

        private void Trace(Graphics g, RectangleF box, double[] values, Color color, float stroke)
        {
            double now = car.HistoryTime[car.Count - 1];
            bool dense = car.Count > 1;
            for (int i = 0; i < car.Count; i++)
            {
                float x = box.Right - (float)((now - car.HistoryTime[i]) * box.Width / RaceReplay.HistorySeconds);
                points[i] = new PointF(x, box.Bottom - (float)values[i] * box.Height);
                dense &= !double.IsNaN(values[i]);
            }
            using (Pen trace = Theme.TrackPen(color, stroke))
            {
                if (dense) g.DrawLines(trace, points);
                else using (GraphicsPath line = new GraphicsPath())
                {
                    for (int i = 1; i < car.Count; i++)
                        if (!double.IsNaN(values[i - 1]) && !double.IsNaN(values[i])) line.AddLine(points[i - 1], points[i]);
                        else line.StartFigure();
                    g.DrawPath(trace, line);
                }
                if (double.IsNaN(values[car.Count - 1])) return;
                PointF end = points[car.Count - 1];
                float radius = Math.Max(1.6f, stroke * .9f);
                using (SolidBrush fill = new SolidBrush(color))
                    g.FillEllipse(fill, end.X - radius, end.Y - radius, 2 * radius, 2 * radius);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { nameFont.Dispose(); bodyFont.Dispose(); noteFont.Dispose(); trimmed.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
