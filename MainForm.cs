using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Lap Dance")]
[assembly: System.Reflection.AssemblyProduct("Lap Dance")]
[assembly: System.Reflection.AssemblyDescription("Sim racing telemetry and replay analysis")]
[assembly: System.Reflection.AssemblyVersion("1.13.0.0")]

namespace LapDance
{
    internal sealed class MainForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private readonly Preferences preferences;
        private readonly ElevationProfiles profiles;
        private TrackElevation activeElevation;
        private readonly LiveSession liveSession;
        private readonly LiveOverlay liveOverlay;
        private readonly Session session;
        private readonly MapView map;
        private readonly ChartView chart, comparisonCharts;
        private readonly Lap[] laps = new Lap[2];
        private readonly Label[] fileNames = new Label[2], fileMetadata = new Label[2], lapTimes = new Label[2];
        private readonly Button[] fileButtons = new Button[2];
        private readonly Label[] values = new Label[6];
        private readonly Label[] metricNames = new Label[6];
        private readonly ToolTip tips = new ToolTip();
        private TableLayoutPanel root, comparisonPage, workspace, mapCard, chartCard, mapBody;
        private Panel stage;
        private FaqPage faqPage;
        private RacePanel racePanel;
        private LivePanel livePage;
        private CapsuleButton comparisonTab, faqTab, liveTab;
        private bool raceOpen, faqOpen, liveOpen, manualUpdate, readingElevation;
        private Label trackTitle, positionTitle, windowSummary, mapNote;
        private Button swap, fit, peak, plus, minus, full, mapChoice, telemetryFiles, race;
        private FlowLayoutPanel sectors;
        private string directory;
        private bool readingTelemetry, readingRuns;
        private readonly bool checkUpdates;
        private ReleaseCheck pendingUpdate;
        private ReleaseCheck latestRelease;
        private Task<ReleaseCheck> releaseTask;
        private bool HasReference { get { return session.Data != null && session.Data.HasReference; } }

        internal MainForm() : this(true) { }

        internal MainForm(bool persistent, ElevationProfiles profileStore = null)
        {
            checkUpdates = persistent;
            session = new Session(this);
            preferences = new Preferences(persistent);
            liveSession = new LiveSession(preferences);
            liveOverlay = new LiveOverlay(liveSession, preferences);
            string trackProfiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDance", "TrackProfiles");
            profiles = profileStore ?? new ElevationProfiles(trackProfiles);
            Ui.English = preferences.English;
            Theme.Apply(preferences.Light, preferences.CurrentPalette);
            Text = "Lap Dance";
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = Theme.Font(9);
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            Rectangle screen = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(1520, screen.Width - 28), Math.Min(940, screen.Height - 25));
            MinimumSize = new Size(Math.Min(1050, screen.Width), Math.Min(685, screen.Height));
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "lapfiles");
            map = new MapView(session) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            chart = new ChartView(session) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            comparisonCharts = new ChartView(session, true) { Dock = DockStyle.Fill, Margin = new Padding(0, 1, 0, 0) };
            map.MouseEnter += delegate { if (ContainsFocus) map.Focus(); };
            chart.MouseEnter += delegate { if (ContainsFocus) chart.Focus(); };
            comparisonCharts.MouseEnter += delegate { if (ContainsFocus) comparisonCharts.Focus(); };
            session.ViewChanged += UpdateWindow;
            session.CursorChanged += UpdateReadout;
            RebuildUi();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!checkUpdates) return;
            try
            {
                ReleaseCheck update = await CheckRelease(false);
                if (IsDisposed || Disposing || manualUpdate) return;
                pendingUpdate = update;
                OfferUpdate();
            }
            catch (IOException) { }
        }

        private async Task<ReleaseCheck> CheckRelease(bool manual)
        {
            if (manual) { manualUpdate = true; pendingUpdate = null; }
            if (releaseTask == null || releaseTask.IsCompleted)
                releaseTask = Task.Run(() => ReleaseCheck.Find(typeof(MainForm).Assembly.GetName().Version, true));
            latestRelease = await releaseTask;
            return latestRelease;
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (pendingUpdate != null) BeginInvoke(new Action(OfferUpdate));
        }

        private void OfferUpdate()
        {
            if (pendingUpdate == null || IsDisposed || raceOpen || liveOpen || !ContainsFocus) return;
            ReleaseCheck update = pendingUpdate;
            pendingUpdate = null;
            string title = Ui.T("Доступно обновление", "Update available");
            string text = Ui.T("Вышла Lap Dance {0}. Установить обновление сейчас?", "Lap Dance {0} is available. Install the update now?");
            if (MessageBox.Show(this, string.Format(text, update.Version), title, MessageBoxButtons.YesNo,
                MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            InstallRelease(this, update);
        }

        internal static void InstallRelease(IWin32Window owner, ReleaseCheck update)
        {
            DialogResult result;
            using (UpdateProgressForm dialog = new UpdateProgressForm(update)) result = dialog.ShowDialog(owner);
            if (result == DialogResult.OK) Application.Exit();
        }

        private void RebuildUi()
        {
            SuspendLayout();
            RacePanel previous = racePanel;
            bool reopenFaq = faqOpen;
            bool reopenLive = liveOpen;
            if (root != null)
            {
                if (previous != null) { previous.Pause(); stage.Controls.Remove(previous); }
                map.Parent.Controls.Remove(map);
                chart.Parent.Controls.Remove(chart);
                comparisonCharts.Parent.Controls.Remove(comparisonCharts);
                root.Dispose();
            }
            faqPage = null;
            livePage = null;
            tips.RemoveAll();
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            map.RefreshAppearance();
            chart.RefreshAppearance();
            comparisonCharts.RefreshAppearance();
            map.AccessibleName = Ui.T("Карта траекторий", "Driving lines map");
            chart.AccessibleName = Ui.T("Графики телеметрии", "Telemetry charts");
            comparisonCharts.AccessibleName = Ui.T("Расхождение и дельта", "Line difference and lap delta");
            BuildLayout();
            if (previous != null)
            {
                racePanel = CreateRacePanel(previous);
                stage.Controls.Add(racePanel);
                previous.Dispose();
            }
            if (reopenLive) ShowLive();
            else if (reopenFaq) ShowFaq();
            else ShowTab(raceOpen);
            WireDrop(this);
            ResumeLayout(true);
            RefreshLaps();
            ApplyTitleBar();
        }

        private void BuildLayout()
        {
            root = Table(1, 3, Theme.Background);
            root.Padding = new Padding(23, 13, 23, 8);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            FlowLayoutPanel tabs = Flow(FlowDirection.LeftToRight);
            comparisonTab = ActionButton(Ui.T("Сравнение", "Comparison"), 130, true, Glyph.Compare);
            comparisonTab.Click += delegate { ShowTab(false); };
            race = ActionButton(Ui.T("Гонка", "Race"), 102, glyph: Glyph.Race);
            race.Click += delegate { ShowTab(true); };
            tabs.Controls.Add(comparisonTab); tabs.Controls.Add(race);
            liveTab = ActionButton(Ui.T("Эфир", "Live"), 90);
            liveTab.AccessibleName = Ui.T("Прямой эфир телеметрии", "Live telemetry");
            liveTab.Click += delegate { ShowLive(); };
            tabs.Controls.Add(liveTab);
            faqTab = ActionButton("FAQ", 77);
            faqTab.AccessibleName = Ui.T("Справка и ответы на вопросы", "Help and frequently asked questions");
            faqTab.Click += delegate { ShowFaq(); };
            tabs.Controls.Add(faqTab);
            root.Controls.Add(tabs, 0, 1);
            stage = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            root.Controls.Add(stage, 0, 2);
            comparisonPage = Table(1, 4, Theme.Background);
            comparisonPage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            comparisonPage.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            comparisonPage.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            comparisonPage.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            comparisonPage.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            stage.Controls.Add(comparisonPage);
            TableLayoutPanel upload = Table(2, 1, Theme.Background);
            upload.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            upload.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            upload.Controls.Add(BuildFileCard(0), 0, 0);
            upload.Controls.Add(BuildFileCard(1), 1, 0);
            comparisonPage.Controls.Add(upload, 0, 0);
            comparisonPage.Controls.Add(BuildMetrics(), 0, 1);

            workspace = Table(2, 1, Theme.Background);
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            mapCard = BuildMap();
            chartCard = BuildCharts();
            workspace.Controls.Add(mapCard, 0, 0);
            workspace.Controls.Add(chartCard, 1, 0);
            comparisonPage.Controls.Add(workspace, 0, 2);
            comparisonPage.Controls.Add(BuildFooter(), 0, 3);
        }

        private void ShowTab(bool replay)
        {
            if (replay && (session.Data == null || readingTelemetry)) return;
            CloseLive();
            faqOpen = false;
            if (faqPage != null) faqPage.Visible = false;
            raceOpen = replay;
            if (replay && racePanel == null)
            {
                racePanel = CreateRacePanel(null);
                stage.Controls.Add(racePanel);
            }
            if (racePanel != null)
            {
                racePanel.Visible = replay;
                if (replay) racePanel.RefreshFrame();
                else racePanel.Pause();
            }
            comparisonPage.Visible = !replay;
            comparisonTab.Primary = !replay; comparisonTab.Invalidate();
            ((CapsuleButton)race).Primary = replay; race.Invalidate();
            faqTab.Primary = false; faqTab.Invalidate();
            if (!replay && pendingUpdate != null) OfferUpdate();
        }

        private RacePanel CreateRacePanel(RacePanel previous)
        {
            return new RacePanel(session.Data, preferences.Map, previous, activeElevation, ImportElevation);
        }

        private void ShowFaq()
        {
            CloseLive();
            faqOpen = true;
            raceOpen = false;
            if (racePanel != null) { racePanel.Pause(); racePanel.Visible = false; }
            if (faqPage == null)
            {
                faqPage = new FaqPage { Dock = DockStyle.Fill };
                stage.Controls.Add(faqPage);
            }
            comparisonPage.Visible = false;
            faqPage.Visible = true;
            faqPage.BringToFront();
            comparisonTab.Primary = false; comparisonTab.Invalidate();
            ((CapsuleButton)race).Primary = false; race.Invalidate();
            faqTab.Primary = true; faqTab.Invalidate();
        }

        private void ShowLive()
        {
            liveOpen = true;
            raceOpen = faqOpen = false;
            if (racePanel != null) { racePanel.Pause(); racePanel.Visible = false; }
            if (faqPage != null) faqPage.Visible = false;
            if (livePage == null)
            {
                livePage = new LivePanel(liveSession, NewMenu, delegate { liveOverlay.Configure(this); });
                stage.Controls.Add(livePage);
            }
            comparisonPage.Visible = false;
            livePage.Visible = true;
            livePage.BringToFront();
            liveSession.Show(true);
            comparisonTab.Primary = false; comparisonTab.Invalidate();
            ((CapsuleButton)race).Primary = false; race.Invalidate();
            faqTab.Primary = false; faqTab.Invalidate();
            liveTab.Primary = true; liveTab.Invalidate();
        }

        private void CloseLive()
        {
            liveOpen = false;
            if (livePage != null) livePage.Visible = false;
            liveSession.Show(false);
            liveTab.Primary = false; liveTab.Invalidate();
        }

        private Control BuildHeader()
        {
            TableLayoutPanel header = Table(3, 1, Theme.Surface, 15, true, true);
            header.Padding = new Padding(15, 0, 8, 0);
            header.Margin = new Padding(0, 0, 0, 12);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 510));
            Label title = Caption("Lap Dance", 21, Theme.Text, true);
            title.BackColor = Color.Transparent;
            title.TextAlign = ContentAlignment.MiddleLeft;
            header.Controls.Add(title, 0, 0);
            trackTitle = Caption(Ui.T("Анализ заездов", "Run analysis"), 11, Theme.Muted, true);
            trackTitle.BackColor = Color.Transparent;
            trackTitle.TextAlign = ContentAlignment.MiddleLeft;
            header.Controls.Add(trackTitle, 1, 0);

            FlowLayoutPanel actions = Flow(FlowDirection.RightToLeft);
            actions.BackColor = Color.Transparent;
            actions.Padding = new Padding(0, 10, 0, 0);
            Button open = ActionButton(Ui.T("Открыть", "Open"), 138, true, Glyph.Folder);
            open.Click += delegate { SelectLaps(); };
            actions.Controls.Add(open);
            Button settings = ActionButton(Ui.T("Настройки", "Settings"), 111, glyph: Glyph.Settings);
            settings.Click += delegate { ShowSettings(); };
            actions.Controls.Add(settings);
            mapChoice = ActionButton("", 143, glyph: Glyph.Layers);
            mapChoice.Click += delegate { ShowMapMenu(); };
            actions.Controls.Add(mapChoice);
            swap = ActionButton("A ↔ B", 84);
            swap.AccessibleName = Ui.T("Поменять круги A и B", "Swap laps A and B");
            tips.SetToolTip(swap, swap.AccessibleName);
            swap.Click += delegate { if (laps[0] != null && laps[1] != null) SetLaps(laps[1], laps[0]); };
            actions.Controls.Add(swap);
            header.Controls.Add(actions, 2, 0);
            return header;
        }

        private Control BuildFileCard(int slot)
        {
            Color color = slot == 0 ? Theme.Red : Theme.Blue;
            TableLayoutPanel card = Table(4, 1, Theme.Surface, 15);
            card.Padding = new Padding(12, 6, 10, 6);
            card.Margin = slot == 0 ? new Padding(0, 0, 7, 11) : new Padding(7, 0, 0, 11);
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 43));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));

            CaptionLabel marker = Caption(slot == 0 ? "A" : "B", 14, color, true);
            marker.TextAlign = ContentAlignment.MiddleCenter;
            marker.Chip = Theme.Mix(Theme.Surface, color, 0.16);
            marker.Margin = new Padding(0, 8, 7, 8);
            card.Controls.Add(marker, 0, 0);

            TableLayoutPanel content = Table(1, 2, Theme.Surface);
            content.Padding = new Padding(6, 5, 7, 2);
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 56));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
            fileNames[slot] = Caption("", 12, Theme.Text, true);
            fileMetadata[slot] = Caption("", 9, Theme.Muted);
            fileNames[slot].TextAlign = fileMetadata[slot].TextAlign = ContentAlignment.MiddleLeft;
            content.Controls.Add(fileNames[slot], 0, 0);
            content.Controls.Add(fileMetadata[slot], 0, 1);
            card.Controls.Add(content, 1, 0);

            CaptionLabel time = Caption("", 11, color, true);
            time.TextAlign = ContentAlignment.MiddleCenter;
            time.Chip = Theme.Mix(Theme.Surface, color, 0.12);
            time.Margin = new Padding(2, 10, 9, 10);
            lapTimes[slot] = time;
            card.Controls.Add(time, 2, 0);

            fileButtons[slot] = ActionButton(Ui.T("Открыть", "Open"), 92);
            fileButtons[slot].Anchor = AnchorStyles.Right;
            fileButtons[slot].Click += delegate { SelectSingle(slot); };
            card.Controls.Add(fileButtons[slot], 3, 0);
            return card;
        }

        private Control BuildMetrics()
        {
            TableLayoutPanel row = Table(metricNames.Length, 1, Theme.Background);
            for (int i = 0; i < metricNames.Length; i++)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / metricNames.Length));
                TableLayoutPanel card = Table(1, 2, Theme.Surface, 13);
                card.Padding = new Padding(12, 6, 8, 4);
                card.Margin = new Padding(i == 0 ? 0 : 4, 0, i == metricNames.Length - 1 ? 0 : 4, 10);
                card.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
                card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                Label name = metricNames[i] = Caption("", 8, Theme.Muted, true);
                if (i == 0) positionTitle = name;
                values[i] = Caption("—", i == 3 ? 13 : 15, i == 1 ? Theme.Accent : Theme.Text, true);
                values[i].TextAlign = ContentAlignment.MiddleLeft;
                card.Controls.Add(name, 0, 0);
                card.Controls.Add(values[i], 0, 1);
                row.Controls.Add(card, i, 0);
            }
            return row;
        }

        private TableLayoutPanel BuildMap()
        {
            TableLayoutPanel card = WorkCard(0);
            TableLayoutPanel head = Table(2, 1, Theme.Surface);
            head.Padding = new Padding(6, 1, 4, 1);
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 167));
            Label title = Caption(Ui.T("Карта траекторий", "Driving lines"), 12, Theme.Text, true);
            title.TextAlign = ContentAlignment.MiddleLeft;
            head.Controls.Add(title, 0, 0);
            FlowLayoutPanel tools = Flow(FlowDirection.RightToLeft);
            tools.Padding = new Padding(0, 4, 0, 0);
            fit = ActionButton(Ui.T("Вся карта", "Fit map"), 80);
            fit.Click += delegate { map.FitLap(); };
            tips.SetToolTip(fit, Ui.T("Показать всю трассу и сбросить поворот карты.", "Fit the full circuit and reset the map rotation."));
            plus = ActionButton("+", 30);
            plus.AccessibleName = Ui.T("Приблизить карту", "Zoom in on map");
            plus.Click += delegate { map.ZoomIn(); };
            minus = ActionButton("−", 30);
            minus.AccessibleName = Ui.T("Отдалить карту", "Zoom out on map");
            minus.Click += delegate { map.ZoomOut(); };
            tools.Controls.AddRange(new Control[] { fit, plus, minus });
            head.Controls.Add(tools, 1, 0);
            card.Controls.Add(head, 0, 0);
            mapBody = Table(1, 2, Theme.Border, 9, false);
            mapBody.RowStyles.Add(new RowStyle(SizeType.Percent, 70));
            mapBody.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
            mapBody.Controls.Add(map, 0, 0);
            mapBody.Controls.Add(comparisonCharts, 0, 1);
            card.Controls.Add(mapBody, 0, 1);
            mapNote = NoteLabel("");
            card.Controls.Add(mapNote, 0, 2);
            return card;
        }

        private TableLayoutPanel BuildCharts()
        {
            TableLayoutPanel card = WorkCard(1);
            TableLayoutPanel head = Table(2, 1, Theme.Surface);
            head.Padding = new Padding(6, 1, 4, 1);
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
            Label title = Caption(Ui.T("Телеметрия", "Telemetry"), 12, Theme.Text, true);
            title.TextAlign = ContentAlignment.MiddleLeft;
            head.Controls.Add(title, 0, 0);
            telemetryFiles = ActionButton(Ui.T("Данные IBT ▾", "IBT data ▾"), 116);
            telemetryFiles.Anchor = AnchorStyles.Right;
            telemetryFiles.Click += delegate { ShowTelemetryMenu(); };
            tips.SetToolTip(telemetryFiles, Ui.T("Добавь обороты двигателя и угол руля из записи того же круга.",
                "Add RPM and steering wheel angle from a recording of the same lap."));
            head.Controls.Add(telemetryFiles, 1, 0);
            card.Controls.Add(head, 0, 0);

            TableLayoutPanel chartBody = Table(1, 1, Theme.Border, 9, false);
            chartBody.Controls.Add(chart, 0, 0);
            card.Controls.Add(chartBody, 0, 1);
            card.Controls.Add(NoteLabel(Ui.T("Выдели участок на графике. Клик закрепляет точку, Esc снимает фиксацию.",
                "Drag to select a section. Click to pin, Esc to release.")), 0, 2);
            return card;
        }

        private Control BuildFooter()
        {
            TableLayoutPanel footer = Table(3, 1, Theme.Background);
            footer.Padding = new Padding(0, 9, 0, 0);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 195));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 264));
            sectors = Flow(FlowDirection.LeftToRight);
            sectors.AutoScroll = true;
            sectors.Padding = new Padding(0, 2, 0, 0);
            footer.Controls.Add(sectors, 0, 0);
            windowSummary = Caption("", 10, Theme.Text, true);
            windowSummary.TextAlign = ContentAlignment.MiddleCenter;
            footer.Controls.Add(windowSummary, 1, 0);
            FlowLayoutPanel tools = Flow(FlowDirection.RightToLeft);
            tools.Padding = new Padding(0, 2, 0, 0);
            full = ActionButton(Ui.T("Весь круг", "Full lap"), 91);
            full.Click += delegate { ShowFullLap(); };
            peak = ActionButton(Ui.T("Макс. расхождение", "Largest line gap"), 154);
            peak.Click += delegate { ShowPeak(); };
            tools.Controls.Add(full);
            tools.Controls.Add(peak);
            footer.Controls.Add(tools, 2, 0);
            return footer;
        }

        private static TableLayoutPanel WorkCard(int slot)
        {
            TableLayoutPanel card = Table(1, 3, Theme.Surface, 17);
            card.Margin = slot == 0 ? new Padding(0, 0, 7, 0) : new Padding(7, 0, 0, 0);
            card.Padding = new Padding(8, 1, 8, 1);
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            return card;
        }

        private static TableLayoutPanel Table(int columns, int rows, Color color, int radius = 0, bool border = true, bool header = false)
        {
            TableLayoutPanel table = radius > 0 ? new CardPanel(radius, border, header) : new TableLayoutPanel();
            table.ColumnCount = columns;
            table.RowCount = rows;
            table.Dock = DockStyle.Fill;
            table.BackColor = color;
            table.Margin = Padding.Empty;
            if (rows == 1) table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return table;
        }

        private static FlowLayoutPanel Flow(FlowDirection direction)
        {
            return new FlowLayoutPanel { FlowDirection = direction, WrapContents = false, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        private static CaptionLabel Caption(string text, float size, Color color, bool bold = false)
        {
            return new CaptionLabel { Text = text, Font = Theme.Font(size, bold), ForeColor = color, Dock = DockStyle.Fill, AutoEllipsis = true, Margin = Padding.Empty, UseMnemonic = false };
        }

        private static Label NoteLabel(string text)
        {
            Label label = Caption(text, 8.3f, Theme.Muted);
            label.Padding = new Padding(10, 0, 7, 0);
            label.TextAlign = ContentAlignment.MiddleLeft;
            return label;
        }

        internal static CapsuleButton ActionButton(string text, int width, bool primary = false, Glyph glyph = Glyph.None, Color? surrounding = null)
        {
            return new CapsuleButton(surrounding) {
                Text = text, Width = width, Height = 34, Font = Theme.Font(9, true), ForeColor = Theme.Text, Primary = primary, Glyph = glyph,
                UseVisualStyleBackColor = false, UseMnemonic = false, Margin = new Padding(3, 0, 3, 0)
            };
        }

        private void ShowSettings()
        {
            if (racePanel != null) racePanel.Pause();
            using (SettingsForm settings = new SettingsForm(preferences, SetPreferences, () => CheckRelease(true), latestRelease))
                settings.ShowDialog(this);
        }

        internal void SetPreferences(bool english, bool light, string paletteId = null)
        {
            string current = light ? preferences.LightPalette : preferences.DarkPalette;
            string selected = paletteId == null ? current : Palette.Find(light, paletteId).Id;
            if (preferences.English == english && preferences.Light == light && selected == current) return;
            preferences.English = Ui.English = english;
            preferences.Light = light;
            if (light) preferences.LightPalette = selected;
            else preferences.DarkPalette = selected;
            Theme.Apply(light, preferences.CurrentPalette);
            liveOverlay.AppearanceChanged();
            preferences.Save();
            RebuildUi();
        }

        private ContextMenuStrip NewMenu() { return NewMenu(this); }

        internal static ContextMenuStrip NewMenu(Control owner)
        {
            ContextMenuStrip result = new ContextMenuStrip {
                Font = Theme.Font(10), ForeColor = Theme.Text,
                Renderer = new ToolStripProfessionalRenderer(new MenuPalette()) { RoundedEdges = true }
            };
            result.Closed += delegate {
                if (owner.IsHandleCreated && !owner.Disposing) owner.BeginInvoke(new Action(result.Dispose));
                else result.Dispose();
            };
            return result;
        }

        internal static ToolStripMenuItem MenuItem(string label, bool selected, bool enabled, Action action)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(label) { Checked = selected, Enabled = enabled, ForeColor = Theme.Text };
            item.Click += delegate { action(); };
            return item;
        }

        private void ShowMapMenu()
        {
            ContextMenuStrip menu = NewMenu();
            menu.Items.Add(MenuItem(Ui.T("Схема", "Diagram"), preferences.Map == TrackMode.Diagram, true, delegate { ChooseMap(TrackMode.Diagram); }));
            menu.Items.Add(MenuItem(Ui.T("Без карты", "Lines only"), preferences.Map == TrackMode.Off, true, delegate { ChooseMap(TrackMode.Off); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(MenuItem(Ui.T("Импорт рельефа из .ibt…", "Import elevation from .ibt…"), false, !readingElevation, ImportElevation));
            menu.Show(mapChoice, 0, mapChoice.Height);
        }

        private async void ImportElevation()
        {
            if (readingElevation) return;
            string file;
            using (var dialog = new OpenFileDialog {
                Filter = Ui.T("Телеметрия iRacing", "iRacing telemetry") + " (*.ibt)|*.ibt",
                Title = Ui.T("Импорт рельефа трассы", "Import track elevation"),
                CheckFileExists = true, RestoreDirectory = true,
                InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "telemetry")
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                file = dialog.FileName;
            }
            readingElevation = true;
            if (racePanel != null) racePanel.SetElevationBusy(true);
            try
            {
                TrackElevation.Import imported = await Task.Run(() => {
                    TrackElevation.Import result = TrackElevation.FromFile(file);
                    profiles.Save(result);
                    return result;
                });
                if (IsDisposed) return;
                bool applies = session.Data != null && session.Data.A.Format == RunFormat.IRacing &&
                    imported.Key == TrackElevation.TrackKey(session.Data.A.Track) && imported.Profile.Matches(session.Data.Length);
                if (applies)
                {
                    activeElevation = imported.Profile;
                    if (racePanel != null) racePanel.SetElevation(activeElevation);
                }
                string message = string.Format(Ui.Culture,
                    Ui.T("{0}\nПрофиль сохранён. Перепад высот {1:0.#} м.", "{0}\nElevation profile saved. Elevation change {1:0.#} m."),
                    imported.Title, imported.Profile.Maximum - imported.Profile.Minimum);
                if (!applies) message += Ui.T("\nОн загрузится при открытии подходящего круга.", "\nIt will load when you open a matching lap.");
                MessageBox.Show(this, message, Ui.T("Рельеф трассы", "Track elevation"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                    error is ArgumentException || error is InvalidOperationException)) throw;
                if (!IsDisposed) MessageBox.Show(this, error.Message, Ui.T("Не удалось импортировать рельеф", "Couldn't import elevation"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally
            {
                readingElevation = false;
                if (!IsDisposed && racePanel != null) racePanel.SetElevationBusy(false);
            }
        }

        internal void ChooseMap(TrackMode mode)
        {
            preferences.Map = mode;
            preferences.Save();
            ApplyMapMode();
        }

        private void ShowTelemetryMenu()
        {
            ContextMenuStrip menu = NewMenu();
            for (int i = 0; i < laps.Length; i++)
            {
                int slot = i;
                Lap lap = laps[slot];
                if (lap == null || !lap.HasAuxiliaryTelemetry) continue;
                string label = slot == 0 ? "A" : "B";
                string format = lap.IsRally ? "NGP" : "IBT";
                string suffix = HasReference ? " · " + label : "";
                string open = Ui.T("Прикрепить ", "Attach ") + format + suffix;
                menu.Items.Add(MenuItem(open, lap.TelemetryFile != null, !lap.Optimal, delegate { SelectTelemetry(slot); }));
                if (lap.TelemetryFile != null)
                    menu.Items.Add(MenuItem(Ui.T("Убрать ", "Remove ") + format + suffix, false, true,
                        delegate { lap.Telemetry = null; lap.Ngp = null; session.RefreshTelemetry(); RefreshLaps(); }));
            }
            menu.Show(telemetryFiles, 0, telemetryFiles.Height);
        }

        private async void SelectTelemetry(int slot)
        {
            Lap target = laps[slot];
            if (target == null || target.Optimal || !target.HasAuxiliaryTelemetry || readingTelemetry) return;
            string file;
            using (OpenFileDialog picker = new OpenFileDialog {
                Filter = target.IsRally ? Ui.T("Текстовый лог NGP", "NGP text log") + " (*.tsv;*.txt;*.csv)|*.tsv;*.txt;*.csv" :
                    Ui.T("Запись телеметрии iRacing", "iRacing telemetry recording") + " (*.ibt)|*.ibt",
                Title = Ui.T("Выбери запись того же заезда", "Choose a recording of the same run"),
                RestoreDirectory = true, CheckFileExists = true,
                InitialDirectory = target.IsRally ? directory : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "telemetry")
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                file = picker.FileName;
            }
            readingTelemetry = true;
            RefreshTelemetryButton();
            try
            {
                object telemetry = await Task.Run(delegate { return target.IsRally ? (object)NgpTelemetry.Read(file, target) : IbtLap.Read(file, target); });
                if (!IsDisposed && Array.IndexOf(laps, target) >= 0)
                {
                    target.Telemetry = telemetry as IbtLap;
                    target.Ngp = telemetry as NgpTelemetry;
                    if (target.Telemetry != null && target.Telemetry.Elevation != null)
                    {
                        activeElevation = ElevationFor(target);
                        if (racePanel != null) racePanel.SetElevation(activeElevation);
                    }
                    session.RefreshTelemetry();
                    RefreshLaps();
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidDataException)) throw;
                if (!IsDisposed)
                    MessageBox.Show(this, error.Message, Ui.T("Не удалось открыть телеметрию", "Couldn't open telemetry"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally
            {
                readingTelemetry = false;
                if (!IsDisposed) RefreshTelemetryButton();
            }
        }

        private void RefreshTelemetryButton()
        {
            telemetryFiles.Enabled = !readingTelemetry && Array.Exists(laps, lap => lap != null && !lap.Optimal && lap.HasAuxiliaryTelemetry);
            bool rally = laps[0] != null && laps[0].IsRally;
            telemetryFiles.Visible = laps[0] == null || Array.Exists(laps, lap => lap != null && lap.HasAuxiliaryTelemetry);
            telemetryFiles.Text = readingTelemetry ? Ui.T("Чтение…", "Reading…") : rally ? Ui.T("Лог NGP ▾", "NGP log ▾") : Ui.T("Доп. IBT ▾", "IBT add-on ▾");
            race.Enabled = !readingTelemetry && session.Data != null;
        }

        private void ApplyMapMode()
        {
            TrackMode effective = preferences.Map;
            map.ShowLinesOnly(effective == TrackMode.Off);
            if (racePanel != null) racePanel.SetMapMode(effective);
            mapChoice.Text = effective == TrackMode.Off ? Ui.T("Без карты ▾", "Lines only ▾") :
                Ui.T("Карта-схема ▾", "Track diagram ▾");
            UpdateMapNote();
        }

        private void SelectLaps()
        {
            if (readingRuns) return;
            using (OpenFileDialog dialog = Dialog(true))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) TryOpen(dialog.FileNames);
            }
        }

        private void SelectSingle(int index)
        {
            if (readingRuns) return;
            using (OpenFileDialog dialog = Dialog(false))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) TryOpen(dialog.FileNames, index);
            }
        }

        private OpenFileDialog Dialog(bool multiple)
        {
            return new OpenFileDialog {
                Filter = Ui.T("Заезды", "Runs") + " (*.blap;*.olap;*.ibt;*.rpl;*.acreplay;*.raf)|*.blap;*.olap;*.ibt;*.rpl;*.acreplay;*.raf|" +
                    "Assetto Corsa (*.acreplay)|*.acreplay|Live for Speed (*.raf)|*.raf|" +
                    Ui.T("Реплеи RBR RSF", "RBR RSF replays") + " (*.rpl)|*.rpl|" +
                    Ui.T("Круги и телеметрия iRacing", "iRacing laps and telemetry") + " (*.blap;*.olap;*.ibt)|*.blap;*.olap;*.ibt", Multiselect = multiple,
                Title = multiple ? Ui.T("Выбери один или два заезда", "Choose one or two runs") : Ui.T("Выбери заезд", "Choose a run"),
                InitialDirectory = Directory.Exists(directory) ? directory : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                RestoreDirectory = true, CheckFileExists = true
            };
        }

        private async void TryOpen(string[] paths, int? slot = null)
        {
            if (readingRuns) return;
            readingRuns = UseWaitCursor = true;
            try
            {
                Lap[] lapsRead = await Task.Run(() => ReadPaths(paths));
                if (IsDisposed) return;
                if (slot.HasValue) OpenAt(slot.Value, lapsRead[0]);
                else SetLaps(lapsRead[0], lapsRead[1]);
                directory = Path.GetDirectoryName(paths[0]);
            }
            catch (InvalidDataException error)
            {
                if (!IsDisposed) MessageBox.Show(this, error.Message, Ui.T("Не удалось открыть круг", "Couldn't open lap"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                if (!IsDisposed) MessageBox.Show(this, error.Message, Ui.T("Ошибка чтения файла", "File read error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                readingRuns = false;
                if (!IsDisposed) UseWaitCursor = false;
            }
        }

        internal void OpenPaths(string[] paths)
        {
            Lap[] lapsRead = ReadPaths(paths);
            SetLaps(lapsRead[0], lapsRead[1]);
            directory = Path.GetDirectoryName(paths[0]);
        }

        private static Lap[] ReadPaths(string[] paths)
        {
            if (paths.Length == 0 || paths.Length > 2) throw new InvalidDataException(Ui.T("Выбери один или два файла заезда.", "Select one or two run files."));
            return new[] { Lap.Read(paths[0]), paths.Length == 2 ? Lap.Read(paths[1]) : null };
        }

        private void OpenAt(int index, Lap selected)
        {
            try { SetLaps(index == 0 ? selected : laps[0], index == 1 ? selected : laps[1]); }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException(error.Message + "\n\n" + Ui.T("Для смены трассы выбери файлы через «Открыть».", "Use ‘Open’ to switch to a different track."));
            }
        }

        private void SetLaps(Lap a, Lap b)
        {
            if (a == null) { a = b; b = null; }
            Comparison comparison = a == null ? null : new Comparison(a, b);
            activeElevation = a == null ? null : ElevationFor(a) ?? ElevationFor(b) ?? profiles.Load(a);
            if (faqOpen || liveOpen) ShowTab(false);
            if (racePanel != null)
            {
                ShowTab(false);
                racePanel.Dispose();
                racePanel = null;
            }
            laps[0] = a;
            laps[1] = b;
            session.Replace(comparison);
            RefreshLaps();
        }

        private TrackElevation ElevationFor(Lap lap)
        {
            if (lap == null || lap.Format != RunFormat.IRacing) return null;
            TrackElevation elevation = lap.Telemetry == null ? TrackElevation.FromRecordedLap(lap) : lap.Telemetry.Elevation;
            if (elevation != null) profiles.Remember(lap, elevation);
            return elevation;
        }

        private void RefreshLaps()
        {
            for (int i = 0; i < laps.Length; i++)
            {
                Lap lap = laps[i];
                fileNames[i].Text = lap == null ? (i == 0 ? Ui.T("Первый круг", "Lap A") : Ui.T("Круг для сравнения", "Reference lap")) :
                    (string.IsNullOrWhiteSpace(lap.Driver) ? lap.FileName : lap.Driver);
                lapTimes[i].Text = lap == null ? "" : (lap.IsRally && lap.OfficialTime == 0 ? "≈ " : "") + Values.LapTime(lap.OfficialTime > 0 ? lap.OfficialTime : lap.Duration);
                lapTimes[i].Visible = lap != null;
                fileMetadata[i].Text = lap == null ? "BLAP / OLAP / IBT / RPL / ACREPLAY / RAF" : (lap.HasWorld ? lap.FormatLabel + " · " : lap.Optimal ? Ui.T("Оптимальный · ", "Optimal · ") : Ui.T("Лучший · ", "Best · ")) + lap.FileName;
                fileButtons[i].Text = lap != null ? Ui.T("Заменить", "Replace") : i == 0 ? Ui.T("Открыть", "Open") : Ui.T("Добавить", "Add");
                tips.SetToolTip(fileMetadata[i], lap == null ? Ui.T("Выбери локальный файл круга.", "Choose a local lap file.") :
                    TrackName(lap) + " · " + CarName(lap) + "\n" + lap.FileName + (lap.TelemetryFile == null ? "" : "\n" + (lap.IsRally ? "NGP · " : "IBT · ") + lap.TelemetryFile));
            }
            Lap loaded = laps[0] ?? laps[1];
            trackTitle.Text = loaded == null ? Ui.T("Анализ заездов", "Run analysis") : TrackName(loaded) + "  /  " + CarName(loaded);
            bool ready = session.Data != null;
            bool paired = HasReference;
            fit.Enabled = plus.Enabled = minus.Enabled = full.Enabled = ready;
            swap.Visible = paired;
            peak.Visible = paired && (!session.Data.Mixed || session.Data.DetailedMap != null);
            comparisonTab.Text = paired ? Ui.T("Сравнение", "Comparison") : Ui.T("Обзор", "Overview");
            comparisonCharts.Visible = paired;
            mapBody.RowStyles[0].Height = paired ? 70 : 100;
            mapBody.RowStyles[1].Height = paired ? 30 : 0;
            metricNames[0].Text = Ui.T("ПОЗИЦИЯ", "DISTANCE");
            metricNames[1].Text = paired ? Ui.T("ДЕЛЬТА A − B", "TIME DELTA A − B") : Ui.T("ВРЕМЯ ОТ СТАРТА", "ELAPSED TIME");
            metricNames[2].Text = paired ? Ui.T("РАСХОЖДЕНИЕ", "LINE DIFFERENCE") : Ui.T("ПЕРЕДАЧА", "GEAR");
            metricNames[3].Text = Ui.T("СКОРОСТЬ", "SPEED") + (paired ? " A / B" : "");
            metricNames[4].Text = Ui.T("ГАЗ", "THROTTLE") + (paired ? " A / B" : "");
            metricNames[5].Text = Ui.T("ТОРМОЗ", "BRAKE") + (paired ? " A / B" : "");
            RefreshTelemetryButton();
            ApplyMapMode();
            RebuildSectors();
            UpdateWindow();
        }

        private string TrackName(Lap lap)
        {
            TrackMap detail = session.Data == null ? null : session.Data.DetailedMap;
            return detail != null && !string.IsNullOrEmpty(detail.Title) ? detail.Title :
                string.IsNullOrEmpty(lap.TrackTitle) ? Values.LayoutLabel(lap.Track) : lap.TrackTitle;
        }

        private static string CarName(Lap lap)
        {
            return string.Equals(lap.Car.Replace('/', '\\'), "mx5\\mx52016", StringComparison.OrdinalIgnoreCase)
                ? "Mazda MX-5 Cup" : Values.LayoutLabel(lap.Car);
        }

        private void UpdateMapNote()
        {
            Comparison data = session.Data;
            bool detailed = data != null && data.DetailedMap != null;
            string hint = Ui.T("ЛКМ вдоль траектории выделяет участок. Зажми колёсико для сдвига. Веди мышь с ПКМ влево или вправо для поворота. Прокрутка меняет масштаб.",
                "Left-drag along a line to select. Middle-drag to pan. Hold the right button and drag sideways to rotate. Scroll to zoom.");
            mapNote.Text = Ui.T("ЛКМ — участок · СКМ — сдвиг · ПКМ — поворот", "LMB selects · MMB pans · RMB rotates");
            if (preferences.Map == TrackMode.Diagram && detailed && data.DetailedMap.Diagram != null)
            {
                mapNote.Text += "  |  iRacing";
                hint += "\n" + Ui.T("Официальная схема iRacing, привязанная к дистанции круга. Ширина полотна условная.",
                    "Official iRacing track map aligned to lap distance. Track width is schematic.");
            }
            else if (data != null && data.RecordedLap != null)
                mapNote.Text += "  |  GPS · IBT";
            else if (data != null && data.ClosureError / data.Length > 0.05)
                hint += "\n" + Ui.T("Форма трассы приблизительная. Точные поперечные смещения видны на графике.", "Approximate track shape. Use the chart for lateral distances.");
            if (data != null && data.Mixed)
            {
                mapNote.Text += "  |  " + Ui.T("Привязка призрака приблизительная", "Approximate ghost alignment");
                hint += "\n" + Ui.T("IBT показывает записанные координаты. Положение призрака рассчитано по дистанции и поперечному смещению.",
                    "IBT uses recorded coordinates. The ghost is placed using its lap distance and lateral offset.");
            }
            tips.SetToolTip(mapNote, hint);
        }

        private void RebuildSectors()
        {
            sectors.SuspendLayout();
            while (sectors.Controls.Count != 0) sectors.Controls[0].Dispose();
            Comparison data = session.Data;
            if (data != null)
            {
                for (int i = 0; i < data.Sectors.Length; i++)
                {
                    Sector sector = data.Sectors[i];
                    double time = data.Mixed ? data.At(sector.End).Gap - data.At(sector.Start).Gap :
                        data.HasReference ? sector.Seconds - data.B.Sectors[i].Seconds : sector.Seconds;
                    string duration = data.HasReference ? Values.Signed(time, 2) : Values.Number(time, 2);
                    Button button = ActionButton("S" + (i + 1) + "  " + duration + Ui.T(" с", " s"), 99);
                    if (data.HasReference) button.ForeColor = time > 0 ? Theme.Red : Theme.Blue;
                    button.Click += delegate { session.Window(sector.Start, sector.End, true); };
                    tips.SetToolTip(button, Ui.T("Приблизить сектор", "Zoom to sector"));
                    sectors.Controls.Add(button);
                }
            }
            sectors.ResumeLayout();
        }

        private void UpdateWindow()
        {
            Comparison data = session.Data;
            if (data == null) windowSummary.Text = "";
            else
            {
                string scope = session.End - session.Start >= data.Length - 0.1 ? (data.A.IsRally ? Ui.T("Доп", "Stage") : Ui.T("Круг", "Lap")) : Ui.T("Отрезок", "Section");
                PairPoint start = data.At(session.Start), end = data.At(session.End);
                string time = data.HasReference ? Values.Signed(end.Gap - start.Gap, 3) + Ui.T(" с", " s") :
                    Values.LapTime(end.A.Time - start.A.Time);
                windowSummary.Text = scope + "   " + (data.A.IsRally ? "≈ " : "") + time;
            }
            UpdateReadout();
        }

        private void UpdateReadout()
        {
            Comparison data = session.Data;
            if (data == null)
            {
                for (int i = 0; i < values.Length; i++) values[i].Text = "—";
                return;
            }
            PairPoint point = session.CursorPoint;
            positionTitle.Text = session.Pinned ? Ui.T("ТОЧКА ЗАКРЕПЛЕНА", "POSITION PINNED") : Ui.T("ПОЗИЦИЯ", "DISTANCE");
            values[0].Text = Values.Number(point.Distance, 0) + Ui.T(" м", " m");
            if (data.HasReference)
            {
                values[1].Text = double.IsNaN(point.Gap) ? "—" : (data.A.IsRally ? "≈ " : "") + Values.Signed(point.Gap, 3) + Ui.T(" с", " s");
                values[2].Text = double.IsNaN(point.Offset) ? "—" : (data.Mixed ? "≈ " : "") +
                    Values.Number(Math.Abs(point.Offset), 1) + Ui.T(" м", " m") + (Math.Abs(point.Offset) < 0.05 ? "" : point.Offset > 0 ? Ui.T(" левее", " left") : Ui.T(" правее", " right"));
            }
            else
            {
                values[1].Text = (data.A.IsRally ? "≈ " : "") + Values.LapTime(point.A.Time);
                double gear = data.A.SignalAt(point.A, Signal.Gear);
                values[2].Text = Values.Gear(gear);
            }
            values[3].Text = ShowSignal(data, point, Signal.Speed, Ui.T(" км/ч", " km/h"), 1);
            values[4].Text = ShowSignal(data, point, Signal.Throttle, " %", 100);
            values[5].Text = ShowSignal(data, point, Signal.Brake, " %", 100);
        }

        private static string ShowSignal(Comparison data, PairPoint point, Signal signal, string unit, int scale)
        {
            double first = data.A.SignalAt(point.A, signal, point.SpeedA) * scale;
            double second = data.B == null ? double.NaN : data.B.SignalAt(point.B, signal, point.SpeedB) * scale;
            if (double.IsNaN(first) && double.IsNaN(second)) return "—";
            return Values.Number(first, 0) + (data.HasReference ? " / " + Values.Number(second, 0) : "") + unit;
        }

        private void ShowFullLap()
        {
            if (session.Data != null) session.Window(0, session.Data.Length, true);
        }

        private void ShowPeak()
        {
            if (!HasReference) return;
            double distance = session.Data.PeakOffsetDistance;
            session.Window(distance - 65, distance + 65, true);
            session.Point(distance, true);
        }

        private void WireDrop(Control control)
        {
            control.AllowDrop = true;
            control.DragEnter -= OnFileDrag;
            control.DragDrop -= OnFileDrop;
            control.DragEnter += OnFileDrag;
            control.DragDrop += OnFileDrop;
            foreach (Control child in control.Controls) WireDrop(child);
        }

        private void OnFileDrag(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (paths != null && paths.Length >= 1 && paths.Length <= 2) e.Effect = DragDropEffects.Copy;
        }

        private void OnFileDrop(object sender, DragEventArgs e)
        {
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null) TryOpen(paths);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key == (Keys.Control | Keys.O)) { SelectLaps(); return true; }
            if (raceOpen && racePanel != null)
            {
                if (racePanel.SpeedMenuOpen) return base.ProcessCmdKey(ref message, key);
                if (racePanel.HandlePlaybackKey(key, (message.LParam.ToInt64() & (1L << 30)) != 0)) return true;
            }
            if (raceOpen || faqOpen || liveOpen)
            {
                if (key == Keys.Escape) { ShowTab(false); return true; }
                return base.ProcessCmdKey(ref message, key);
            }
            if (session.Data != null)
            {
                if (key == Keys.Escape)
                {
                    if (!map.CancelGesture()) session.Unpin();
                    return true;
                }
                if (key == Keys.F) { ShowFullLap(); return true; }
                if ((key & Keys.KeyCode) == Keys.Left || (key & Keys.KeyCode) == Keys.Right)
                {
                    double step = (key & Keys.Shift) == Keys.Shift ? 20 : 2;
                    double distance = session.Cursor + ((key & Keys.KeyCode) == Keys.Left ? -step : step);
                    if (distance < session.Start || distance > session.End)
                        session.Window(session.Start + distance - session.Cursor, session.End + distance - session.Cursor, false);
                    session.Point(distance, true);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref message, key);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTitleBar();
        }

        private void ApplyTitleBar()
        {
            if (!IsHandleCreated) return;
            int dark = Theme.IsLight ? 0 : 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { liveOverlay.Dispose(); liveSession.Dispose(); tips.Dispose(); session.Dispose(); }
            base.Dispose(disposing);
        }

        [STAThread]
        private static void Main(string[] paths)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (WindowsUpdater.HandleStartup(ref paths)) return;
            MainForm form = new MainForm();
            if (paths.Length > 0) form.Shown += delegate { form.TryOpen(paths); };
            Application.Run(form);
        }
    }

    internal sealed class MenuPalette : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Raised; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Raised; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Raised; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color MenuItemSelected { get { return Theme.Hover; } }
        public override Color MenuItemBorder { get { return Theme.Border; } }
        public override Color CheckBackground { get { return Theme.Active; } }
        public override Color CheckSelectedBackground { get { return Theme.Active; } }
    }
}
