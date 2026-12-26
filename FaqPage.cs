using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class FaqPage : UserControl
    {
        private readonly FlowLayoutPanel articles = new FlowLayoutPanel {
            Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false, FlowDirection = FlowDirection.TopDown
        };
        private readonly List<Label> answers = new List<Label>();

        internal FaqPage()
        {
            BackColor = Theme.Background;
            AccessibleName = Ui.T("Справка Lap Dance", "Lap Dance help");
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(layout);

            var navigation = new FlowLayoutPanel {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Background,
                Padding = new Padding(5, 14, 0, 0), AutoScroll = true
            };
            layout.Controls.Add(navigation, 0, 0);
            layout.Controls.Add(articles, 1, 0);
            articles.BackColor = Theme.Background;
            articles.Padding = new Padding(11, 12, 8, 14);
            Article[] groups;
            using (Stream asset = typeof(FaqPage).Assembly.GetManifestResourceStream("LapDance.Faq"))
            using (var reader = new StreamReader(asset))
                groups = new JavaScriptSerializer().Deserialize<Article[]>(reader.ReadToEnd());

            Label title = TextLabel(Ui.T("Справка Lap Dance", "Lap Dance help"), 25, Theme.Text, true);
            title.Margin = new Padding(1, 2, 0, 12);
            articles.Controls.Add(title);
            var topics = new List<CapsuleButton>();
            foreach (Article group in groups)
            {
                string name = Local(group.title);
                Label heading = TextLabel(name, 14, Theme.Accent, true);
                heading.Margin = new Padding(1, 10, 0, 4);
                articles.Controls.Add(heading);
                var tab = MainForm.ActionButton(name, 183);
                tab.Margin = new Padding(0, 0, 5, 7);
                tab.Click += delegate {
                    foreach (CapsuleButton topic in topics)
                    {
                        topic.Primary = topic == tab;
                        topic.Invalidate();
                    }
                    articles.AutoScrollPosition = new Point(0, heading.Top - articles.AutoScrollPosition.Y - 8);
                };
                topics.Add(tab);
                navigation.Controls.Add(tab);

                foreach (Card entry in group.cards)
                {
                    var card = new CardPanel(14, true, false) {
                        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 2,
                        BackColor = Theme.Surface, Padding = new Padding(15, 11, 15, 11), Margin = new Padding(0, 0, 0, 8)
                    };
                    card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    Label nameLabel = TextLabel(Local(entry.title), 11, Theme.Text, true);
                    Label body = TextLabel(Local(entry.body), 10, Theme.Text, false);
                    nameLabel.Margin = new Padding(0, 0, 0, 6);
                    body.Margin = Padding.Empty;
                    card.Controls.Add(nameLabel, 0, 0);
                    card.Controls.Add(body, 0, 1);
                    answers.Add(body);
                    articles.Controls.Add(card);
                }
            }
            if (topics.Count > 0) topics[0].Primary = true;
            articles.SizeChanged += delegate { ResizeCards(); };
            ResizeCards();
        }

        private void ResizeCards()
        {
            int width = System.Math.Max(200, System.Math.Min(900,
                articles.ClientSize.Width - articles.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 6));
            articles.SuspendLayout();
            foreach (Label body in answers) body.MaximumSize = new Size(width - 34, 0);
            foreach (Control article in articles.Controls)
                if (article is CardPanel) article.MinimumSize = new Size(width, 0);
            articles.ResumeLayout();
        }

        private static string Local(string[] text) { return Ui.T(text[0], text[1]); }

        private static Label TextLabel(string text, int size, Color color, bool bold)
        {
            return new Label { AutoSize = true, Text = text, Font = Theme.Font(size, bold), ForeColor = color, UseMnemonic = false };
        }

        public sealed class Article { public string[] title { get; set; } public Card[] cards { get; set; } }
        public sealed class Card { public string[] title { get; set; } public string[] body { get; set; } }
    }
}
