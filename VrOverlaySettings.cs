using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class VrOverlaySettings : Form
    {
        private readonly LiveOverlay overlay;
        private readonly Preferences preferences;
        private readonly ComboBox windows;
        private readonly CaptionLabel status;
        private readonly CapsuleButton showWindow, hideWindow;
        private readonly Timer timer = new Timer { Interval = 250 };

        internal VrOverlaySettings(LiveOverlay overlay, Preferences preferences)
        {
            this.overlay = overlay;
            this.preferences = preferences;
            OverlayDialog.Layout(this, Ui.T("Панели в VR", "VR panels"), new Size(670, 486));

            var page = OverlayDialog.Page(this, 6);
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            page.Controls.Add(OverlayDialog.Label(Ui.T("Положение в пространстве", "Position in space"), 17), 0, 0);
            page.Controls.Add(PlacementRow(Ui.T("Телеметрия", "Telemetry"), false), 0, 1);
            page.Controls.Add(PlacementRow(Ui.T("Окно ПК", "Desktop window"), true), 0, 2);
            page.Controls.Add(MouseControls(), 0, 3);

            var capture = new CardPanel(12, true, false, Theme.Background) { Dock = DockStyle.Fill, BackColor = Theme.Surface,
                RowCount = 3, ColumnCount = 2, Padding = new Padding(10, 5, 10, 5), Margin = new Padding(0, 0, 0, 8) };
            capture.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            capture.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 113));
            capture.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            capture.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            capture.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var title = OverlayDialog.Label(Ui.T("Приложение в шлеме", "Application in headset"), 11);
            capture.Controls.Add(title, 0, 0);
            capture.SetColumnSpan(title, 2);
            windows = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Theme.Plot, ForeColor = Theme.Text, Margin = new Padding(0, 5, 6, 0),
                AccessibleName = Ui.T("Окно для показа в VR", "Window to show in VR") };
            windows.SelectedIndexChanged += delegate { UpdateCaptureStatus(); };
            capture.Controls.Add(windows, 0, 1);
            var refresh = MainForm.ActionButton(Ui.T("Обновить", "Refresh"), 107, surrounding: Theme.Surface);
            refresh.Click += delegate { ReloadWindows(); };
            capture.Controls.Add(refresh, 1, 1);

            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 3, RowCount = 1 };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 139));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 99));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            showWindow = MainForm.ActionButton(Ui.T("Показать в VR", "Show in VR"), 133, surrounding: Theme.Surface);
            showWindow.Click += delegate { StartWindow(); };
            actions.Controls.Add(showWindow, 0, 0);
            hideWindow = MainForm.ActionButton(Ui.T("Скрыть", "Hide"), 93, surrounding: Theme.Surface);
            hideWindow.Click += delegate { overlay.StopWindow(); UpdateCaptureStatus(); };
            actions.Controls.Add(hideWindow, 1, 0);
            status = OverlayDialog.Label("", 9, true);
            status.Margin = new Padding(6, 0, 0, 0);
            actions.Controls.Add(status, 2, 0);
            capture.Controls.Add(actions, 0, 2);
            capture.SetColumnSpan(actions, 2);
            page.Controls.Add(capture, 0, 4);

            var anchor = MainForm.ActionButton(Ui.T("Центрировать панели", "Center panels"), 198, surrounding: Theme.Background);
            anchor.Enabled = overlay.OpenXrEnabled;
            anchor.Click += delegate { overlay.CenterVr(); };
            page.Controls.Add(OverlayDialog.Footer(this, anchor), 0, 5);
            ReloadWindows();
            timer.Tick += delegate { UpdateCaptureStatus(); };
            timer.Start();
        }

        private Control PlacementRow(string caption, bool window)
        {
            VrPanelPlacement pose = window ? preferences.VrWindow : preferences.VrHud;
            var row = new CardPanel(12, true, false, Theme.Background) { Dock = DockStyle.Fill, BackColor = Theme.Surface,
                RowCount = 2, ColumnCount = 5, Padding = new Padding(10, 6, 10, 5), Margin = new Padding(0, 0, 0, 7) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.Controls.Add(OverlayDialog.Label(caption, 11), 0, 1);
            string[] names = { Ui.T("Вправо, м", "Right, m"), Ui.T("Вверх, м", "Up, m"),
                Ui.T("Расстояние, м", "Distance, m"), Ui.T("Ширина, м", "Width, m") };
            var fields = new[] {
                OverlayDialog.Number(-3, 3, (decimal)pose.X, 2, .05m, names[0]),
                OverlayDialog.Number(-2, 2, (decimal)pose.Y, 2, .05m, names[1]),
                OverlayDialog.Number(.45m, 4, (decimal)pose.Distance, 2, .05m, names[2]),
                OverlayDialog.Number(.15m, 2.5m, (decimal)pose.Width, 2, .05m, names[3])
            };
            bool updating = false;
            for (int i = 0; i < fields.Length; i++)
            {
                int axis = i;
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 111));
                row.Controls.Add(OverlayDialog.Label(names[i], 9, true), i + 1, 0);
                row.Controls.Add(fields[i], i + 1, 1);
                fields[i].ValueChanged += delegate {
                    if (updating) return;
                    var current = window ? preferences.VrWindow : preferences.VrHud;
                    float value = (float)fields[axis].Value;
                    var next = new VrPanelPlacement(axis == 0 ? value : current.X, axis == 1 ? value : current.Y,
                        axis == 2 ? value : current.Distance, axis == 3 ? value : current.Width);
                    if (window) preferences.VrWindow = next;
                    else preferences.VrHud = next;
                    preferences.Save();
                    overlay.PositionVr();
                };
            }
            timer.Tick += delegate {
                if (row.ContainsFocus) return;
                var current = window ? preferences.VrWindow : preferences.VrHud;
                updating = true;
                fields[0].Value = Math.Round((decimal)current.X, 2);
                fields[1].Value = Math.Round((decimal)current.Y, 2);
                fields[2].Value = Math.Round((decimal)current.Distance, 2);
                fields[3].Value = Math.Round((decimal)current.Width, 2);
                updating = false;
            };
            return row;
        }

        private Control MouseControls()
        {
            var row = new CardPanel(12, true, false, Theme.Background) { Dock = DockStyle.Fill, BackColor = Theme.Surface,
                RowCount = 2, ColumnCount = 3, Padding = new Padding(10, 4, 10, 4), Margin = new Padding(0, 0, 0, 7) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 47));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.Controls.Add(OverlayDialog.Label(Ui.T("Клавиша центрирования", "Centering shortcut"), 11), 0, 0);
            row.Controls.Add(OverlayDialog.Label("Ctrl +", 10), 1, 0);
            var keys = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Theme.Plot, ForeColor = Theme.Text, Margin = new Padding(0, 3, 0, 0),
                AccessibleName = Ui.T("Клавиша центрирования", "Centering key") };
            foreach (Keys key in VrMouseInput.CenterKeys) keys.Items.Add(key);
            keys.SelectedItem = preferences.VrCenterKey;
            keys.SelectedIndexChanged += delegate {
                preferences.VrCenterKey = (Keys)keys.SelectedItem;
                preferences.Save();
            };
            row.Controls.Add(keys, 2, 0);
            string guide = overlay.OpenXrEnabled && !overlay.VrMouseAvailable
                ? Ui.T("Windows не предоставила доступ к мыши.", "Windows could not register mouse input.")
                : Ui.T("Удерживайте Ctrl. Тяните за середину для перемещения, за край или угол для размера.",
                    "In iRacing, hold Ctrl. Drag the middle to move, or an edge or corner to resize.");
            var hint = OverlayDialog.Label(guide, 9, true);
            row.Controls.Add(hint, 0, 1);
            row.SetColumnSpan(hint, 3);
            return row;
        }

        private void ReloadWindows()
        {
            var previous = windows.SelectedItem as WindowTarget;
            windows.BeginUpdate();
            windows.Items.Clear();
            int selected = -1;
            foreach (WindowTarget item in LapDance.WindowTarget.OpenWindows())
            {
                int index = windows.Items.Add(item);
                if (previous != null && previous.Handle == item.Handle && previous.ProcessId == item.ProcessId) selected = index;
            }
            windows.SelectedIndex = selected;
            windows.EndUpdate();
            UpdateCaptureStatus();
        }

        private void StartWindow()
        {
            var target = windows.SelectedItem as WindowTarget;
            if (target == null) return;
            try { overlay.CaptureWindow(target); }
            catch (IOException)
            {
                MessageBox.Show(this, Ui.T("Не удалось начать захват выбранного окна.", "Couldn't start capturing the selected window."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            UpdateCaptureStatus();
        }

        private void UpdateCaptureStatus()
        {
            if (showWindow == null || hideWindow == null || status == null) return;
            showWindow.Enabled = overlay.OpenXrEnabled && NativeWindowCapture.Available && windows.SelectedIndex >= 0;
            CaptureState state = overlay.WindowState;
            hideWindow.Enabled = state != CaptureState.Off;
            string message;
            if (!overlay.OpenXrEnabled) message = Ui.T("Сначала включите оверлей в шлеме.", "Enable the headset overlay first.");
            else if (!NativeWindowCapture.Available) message = Ui.T("Захват окон отсутствует в сборке.", "This build omits window capture.");
            else switch (state)
            {
                case CaptureState.Starting: message = Ui.T("Запускаем захват…", "Starting capture…"); break;
                case CaptureState.Live: message = Ui.T("Захват окна активен", "Window capture is active"); break;
                case CaptureState.Waiting: message = Ui.T("Ожидаем кадры. Разверните окно.", "Waiting for frames. Restore the window."); break;
                case CaptureState.Closed: message = Ui.T("Выбранное окно закрыто.", "The selected window was closed."); break;
                case CaptureState.Failed: message = Ui.T("Windows не смогла захватить окно.", "Windows couldn't capture the window."); break;
                default: message = Ui.T("Выберите одно открытое окно.", "Choose one open window."); break;
            }
            if (status.Text != message) status.Text = message;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class SlipColorSettings : Form
    {
        private readonly LiveOverlay overlay;
        private readonly Preferences preferences;
        private readonly NumericUpDown green, red;
        private readonly Panel scale;
        private bool correcting;

        internal SlipColorSettings(LiveOverlay overlay, Preferences preferences)
        {
            this.overlay = overlay;
            this.preferences = preferences;
            string title = Ui.T("Цвет угла увода", "Slip angle color");
            OverlayDialog.Layout(this, title, new Size(475, 250));
            var page = OverlayDialog.Page(this, 4);
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            page.Controls.Add(OverlayDialog.Label(title, 17), 0, 0);

            var inputs = new CardPanel(12, true, false, Theme.Background) { Dock = DockStyle.Fill, BackColor = Theme.Surface,
                ColumnCount = 2, RowCount = 2, Padding = new Padding(11, 4, 11, 6), Margin = new Padding(0, 0, 0, 6) };
            inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            inputs.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            inputs.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            string greenText = Ui.T("Белый → зелёный, °", "White → green, °");
            string redText = Ui.T("Зелёный → красный, °", "Green → red, °");
            inputs.Controls.Add(OverlayDialog.Label(greenText, 10), 0, 0);
            inputs.Controls.Add(OverlayDialog.Label(redText, 10), 1, 0);
            green = OverlayDialog.Number(.1m, 44.9m, (decimal)preferences.OverlaySlipBands.GreenFrom, 1, .1m, greenText);
            red = OverlayDialog.Number(.2m, 45, (decimal)preferences.OverlaySlipBands.RedFrom, 1, .1m, redText);
            inputs.Controls.Add(green, 0, 1);
            inputs.Controls.Add(red, 1, 1);
            page.Controls.Add(inputs, 0, 1);

            var preview = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            preview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            preview.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
            preview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            scale = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };
            scale.Paint += DrawScale;
            preview.Controls.Add(scale, 0, 0);
            preview.Controls.Add(OverlayDialog.Label(Ui.T("Цвет зависит от модуля угла на каждой оси.", "Color follows the magnitude on each axle."), 9, true), 0, 1);
            page.Controls.Add(preview, 0, 2);
            page.Controls.Add(OverlayDialog.Footer(this), 0, 3);
            green.ValueChanged += delegate { ChangeBands(true); };
            red.ValueChanged += delegate { ChangeBands(false); };
        }

        private void ChangeBands(bool editedGreen)
        {
            if (correcting) return;
            correcting = true;
            if (green.Value >= red.Value)
            {
                if (editedGreen) red.Value = green.Value + .1m;
                else green.Value = red.Value - .1m;
            }
            correcting = false;
            preferences.OverlaySlipBands = new SlipBands((double)green.Value, (double)red.Value);
            preferences.Save();
            overlay.Apply();
            scale.Invalidate();
        }

        private void DrawScale(object sender, PaintEventArgs args)
        {
            if (scale.Width < 2 || scale.Height < 2) return;
            SlipBands bands = preferences.OverlaySlipBands;
            var blend = new ColorBlend(81) { Positions = new float[81], Colors = new Color[81] };
            for (int i = 0; i <= 80; i++)
            {
                blend.Positions[i] = i / 80f;
                blend.Colors[i] = ColorTranslator.FromHtml(bands.Tint(blend.Positions[i] * (bands.RedFrom + 1)));
            }
            Rectangle bounds = scale.ClientRectangle;
            using (var gradient = new LinearGradientBrush(bounds, blend.Colors[0], blend.Colors[80], 0f))
            using (GraphicsPath path = Chrome.Rounded(bounds, 7))
            {
                gradient.InterpolationColors = blend;
                args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                args.Graphics.FillPath(gradient, path);
            }
        }
    }

    internal static class OverlayDialog
    {
        internal static void Layout(Form dialog, string title, Size size)
        {
            dialog.Text = title;
            dialog.StartPosition = FormStartPosition.CenterParent;
            dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
            dialog.MinimizeBox = dialog.MaximizeBox = dialog.ShowInTaskbar = false;
            dialog.AutoScaleMode = AutoScaleMode.Dpi;
            dialog.AutoScaleDimensions = new SizeF(96, 96);
            dialog.ClientSize = size;
            dialog.BackColor = Theme.Background;
            dialog.Font = Theme.Font(10);
        }

        internal static TableLayoutPanel Page(Form dialog, int rows)
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = rows, ColumnCount = 1, Padding = new Padding(16) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dialog.Controls.Add(page);
            return page;
        }

        internal static CaptionLabel Label(string text, float size, bool muted = false)
        {
            return new CaptionLabel { Text = text, Dock = DockStyle.Fill, Font = Theme.Font(size, !muted),
                ForeColor = muted ? Theme.Muted : Theme.Text, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, Margin = Padding.Empty };
        }

        internal static NumericUpDown Number(decimal min, decimal max, decimal value, int decimals, decimal increment, string name)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)),
                DecimalPlaces = decimals, Increment = increment, TextAlign = HorizontalAlignment.Right,
                BackColor = Theme.Plot, ForeColor = Theme.Text, Width = 87, Margin = new Padding(0, 2, 4, 0), AccessibleName = name };
        }

        internal static Control Footer(Form dialog, Control left = null)
        {
            var footer = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            if (left != null) footer.Controls.Add(left, 0, 0);
            var done = MainForm.ActionButton(Ui.T("Готово", "Done"), 105, true, surrounding: Theme.Background);
            done.DialogResult = DialogResult.OK;
            dialog.AcceptButton = done;
            dialog.CancelButton = done;
            footer.Controls.Add(done, 1, 0);
            return footer;
        }
    }
}
