using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class SettingsForm : Form
    {
        private readonly Preferences preferences;
        private readonly Action<bool, bool, string> apply;
        private readonly Func<Task<ReleaseCheck>> check;
        private TableLayoutPanel layout;
        private Label updateStatus;
        private Button checkButton, download;
        private ReleaseCheck release;
        private bool checking, checkedOnce, failed;

        internal SettingsForm(Preferences preferences, Action<bool, bool, string> apply,
            Func<Task<ReleaseCheck>> check, ReleaseCheck latest)
        {
            this.preferences = preferences;
            this.apply = apply;
            this.check = check;
            release = latest;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(594, 456);
            Build();
        }

        private void Build()
        {
            SuspendLayout();
            if (layout != null) layout.Dispose();
            Text = Ui.T("Настройки Lap Dance", "Lap Dance settings");
            BackColor = Theme.Background;
            layout = Grid(1, 4, Theme.Background);
            layout.Padding = new Padding(16);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            Controls.Add(layout);
            layout.Controls.Add(Caption(Ui.T("Настройки", "Settings"), 19, Theme.Text, true), 0, 0);

            TableLayoutPanel appearance = Grid(2, 1, Theme.Background);
            appearance.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39));
            appearance.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 61));
            TableLayoutPanel theme = Grid(1, 7, Theme.Surface, true);
            theme.Padding = new Padding(10, 6, 10, 6);
            theme.Margin = new Padding(0, 0, 7, 8);
            AddHeading(theme, 0, Ui.T("Тема", "Theme"));
            AddChoice(theme, 1, Ui.T("Тёмная", "Dark"), !preferences.Light, () => Change(preferences.English, false));
            AddChoice(theme, 2, Ui.T("Светлая", "Light"), preferences.Light, () => Change(preferences.English, true));
            AddHeading(theme, 3, Ui.T("Язык", "Language"));
            AddChoice(theme, 4, "Русский", !preferences.English, () => Change(false, preferences.Light));
            AddChoice(theme, 5, "English", preferences.English, () => Change(true, preferences.Light));
            appearance.Controls.Add(theme, 0, 0);

            TableLayoutPanel palette = Grid(1, 7, Theme.Surface, true);
            palette.Padding = new Padding(10, 6, 10, 6);
            palette.Margin = new Padding(0, 0, 0, 8);
            AddHeading(palette, 0, preferences.Light ? Ui.T("Светлая палитра", "Light palette") : Ui.T("Тёмная палитра", "Dark palette"));
            Palette[] options = preferences.Light ? Palette.Light : Palette.Dark;
            for (int i = 0; i < options.Length; i++)
            {
                Palette choice = options[i];
                TableLayoutPanel option = Grid(2, 1, Theme.Surface);
                option.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
                option.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                Panel swatch = new Panel { BackColor = choice.Background, Margin = new Padding(2, 8, 8, 8), Dock = DockStyle.Fill };
                swatch.Controls.Add(new Panel { BackColor = choice.Accent, Width = 15, Dock = DockStyle.Right });
                option.Controls.Add(swatch, 0, 0);
                Button select = MainForm.ActionButton(Ui.T(choice.Russian, choice.English), 180, preferences.CurrentPalette == choice);
                select.Dock = DockStyle.Fill;
                select.Click += delegate { Change(preferences.English, preferences.Light, choice.Id); };
                option.Controls.Add(select, 1, 0);
                palette.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
                palette.Controls.Add(option, 0, i + 1);
            }
            appearance.Controls.Add(palette, 1, 0);
            layout.Controls.Add(appearance, 0, 1);

            TableLayoutPanel updates = Grid(2, 2, Theme.Surface, true);
            updates.Padding = new Padding(10, 6, 10, 6);
            updates.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            updates.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 297));
            updates.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            updates.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label section = Caption(Ui.T("Обновления", "Updates"), 11, Theme.Text, true);
            updates.Controls.Add(section, 0, 0); updates.SetColumnSpan(section, 2);
            updateStatus = Caption("", 9, Theme.Muted, false);
            updates.Controls.Add(updateStatus, 0, 1);
            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            checkButton = MainForm.ActionButton(Ui.T("Проверить", "Check for updates"), 150, glyph: Glyph.Refresh);
            checkButton.Click += async delegate { await Check(); };
            download = MainForm.ActionButton(Ui.T("Обновить", "Update"), 130, true, Glyph.Download);
            download.Click += delegate { if (release != null) MainForm.InstallRelease(this, release); };
            actions.Controls.Add(checkButton); actions.Controls.Add(download);
            updates.Controls.Add(actions, 1, 1);
            layout.Controls.Add(updates, 0, 2);

            FlowLayoutPanel footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 5, 0, 0) };
            Button close = MainForm.ActionButton(Ui.T("Готово", "Done"), 96);
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
            footer.Controls.Add(close);
            layout.Controls.Add(footer, 0, 3);
            UpdateButtons();
            ResumeLayout(true);
        }

        private void Change(bool english, bool light, string palette = null)
        {
            apply(english, light, palette);
            Build();
        }

        private async Task Check()
        {
            if (checking) return;
            checking = true; failed = false;
            UpdateButtons();
            try { release = await check(); checkedOnce = true; }
            catch (IOException) { failed = true; }
            if (IsDisposed || Disposing) return;
            checking = false;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            checkButton.Enabled = !checking;
            download.Enabled = !checking && release != null;
            updateStatus.Text = checking ? Ui.T("Проверяем GitHub…", "Checking GitHub…") :
                failed ? Ui.T("Проверка не удалась", "Couldn't check for updates") :
                release != null ? Ui.T("Доступна версия ", "Available: ") + release.Version :
                checkedOnce ? Ui.T("Установлена актуальная версия", "You're up to date") :
                "Lap Dance " + typeof(SettingsForm).Assembly.GetName().Version.ToString(3);
        }

        private static void AddHeading(TableLayoutPanel parent, int row, string text)
        {
            parent.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            parent.Controls.Add(Caption(text, 11, Theme.Text, true), 0, row);
        }

        private static void AddChoice(TableLayoutPanel parent, int row, string text, bool current, Action select)
        {
            parent.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            Button button = MainForm.ActionButton(text, 130, current);
            button.Dock = DockStyle.Fill;
            button.Click += delegate { select(); };
            parent.Controls.Add(button, 0, row);
        }

        private static Label Caption(string text, float size, Color ink, bool bold)
        {
            return new CaptionLabel {
                Text = text, ForeColor = ink, Font = Theme.Font(size, bold), Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty, AutoEllipsis = true
            };
        }

        private static TableLayoutPanel Grid(int columns, int rows, Color color, bool card = false)
        {
            TableLayoutPanel panel = card ? new CardPanel(12, true, false) : new TableLayoutPanel();
            panel.ColumnCount = columns; panel.RowCount = rows;
            panel.Dock = DockStyle.Fill; panel.Margin = Padding.Empty; panel.BackColor = color;
            if (columns == 1) panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            if (rows == 1) panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return panel;
        }
    }
}
