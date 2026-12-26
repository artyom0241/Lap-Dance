using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LapDance
{
    internal static class Chrome
    {
        internal static GraphicsPath Rounded(RectangleF area, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float diameter = Math.Min(2 * radius, Math.Min(area.Width, area.Height));
            if (diameter <= 1) { path.AddRectangle(area); return path; }
            path.AddArc(area.Left, area.Top, diameter, diameter, 180, 90);
            path.AddArc(area.Right - diameter, area.Top, diameter, diameter, 270, 90);
            path.AddArc(area.Right - diameter, area.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(area.Left, area.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void Clip(Control control, float radius)
        {
            Region old = control.Region;
            if (control.Width < 2 || control.Height < 2) control.Region = null;
            else
                using (GraphicsPath shape = Rounded(control.ClientRectangle, radius))
                    control.Region = new Region(shape);
            if (old != null) old.Dispose();
        }
    }

    internal sealed class CardPanel : TableLayoutPanel
    {
        private readonly int radius;
        private readonly bool border, header;

        internal CardPanel(int radius, bool border, bool header)
        {
            this.radius = radius;
            this.border = border;
            this.header = header;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Chrome.Clip(this, radius);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (!header || Width < 2 || Height < 2)
            {
                base.OnPaintBackground(e);
                return;
            }
            using (LinearGradientBrush gradient = new LinearGradientBrush(ClientRectangle,
                Theme.Mix(BackColor, Theme.Accent, Theme.IsLight ? .05 : .10), BackColor, LinearGradientMode.Horizontal))
                e.Graphics.FillRectangle(gradient, e.ClipRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!border || Width < 3 || Height < 3) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Theme.Border))
            using (GraphicsPath shape = Chrome.Rounded(new RectangleF(.5f, .5f, Width - 1.1f, Height - 1.1f), radius))
                e.Graphics.DrawPath(pen, shape);
        }
    }

    internal sealed class CapsuleButton : Button
    {
        private bool hot, pressed;
        internal bool Primary { get; set; }
        internal Glyph Glyph { get; set; }

        internal CapsuleButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Chrome.Clip(this, Height / 2f);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 3 || Height < 3) return;
            bool active = Enabled && pressed;
            Color fill = !Enabled ? Theme.Surface : Primary ? Theme.Accent : active ? Theme.Pressed : hot ? Theme.Hover : Theme.Raised;
            if (Primary && Enabled && (hot || active)) fill = Theme.Mix(Theme.Accent, Theme.AccentInk, active ? .20 : .10);
            Color stroke = Focused && ShowFocusCues ? Theme.Accent : Primary && Enabled ? fill : Theme.Border;
            Color ink = !Enabled ? Theme.Muted : Primary ? Theme.AccentInk : ForeColor;
            e.Graphics.Clear(stroke);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath shape = Chrome.Rounded(new RectangleF(1, 1, Width - 2, Height - 2), Height / 2f - 1))
            using (SolidBrush brush = new SolidBrush(fill))
                e.Graphics.FillPath(brush, shape);
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            Rectangle area = ClientRectangle;
            if (Glyph != Glyph.None)
            {
                int size = (int)(16 * e.Graphics.DpiX / 96);
                int label = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width + 4;
                int x = Math.Max(8, (Width - size - label) / 2);
                ButtonGlyph.Draw(e.Graphics, Glyph, ink, x, (Height - size) / 2, size);
                if (label == 0) return;
                int left = x + size + 4;
                area = new Rectangle(left, 0, Math.Max(0, Math.Min(label, Width - left - 6)), Height);
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, area, ink, flags);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) { pressed = false; Invalidate(); } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    internal enum Glyph { None, Settings, Compare, Race, Play, Pause, Restart, Clock, Follow, Fit, Download, Refresh, Folder, Layers }

    internal static class ButtonGlyph
    {
        internal static void Draw(Graphics g, Glyph glyph, Color color, int x, int y, int size)
        {
            GraphicsState state = g.Save();
            g.TranslateTransform(x, y); g.ScaleTransform(size / 16f, size / 16f);
            using (Pen p = Theme.TrackPen(color, 1.4f))
            {
                switch (glyph)
                {
                    case Glyph.Settings:
                        g.DrawEllipse(p, 3.5f, 3.5f, 9, 9); g.DrawEllipse(p, 6.4f, 6.4f, 3.2f, 3.2f);
                        for (int i = 0; i < 8; i++) {
                            double a = i * Math.PI / 4; float cx = (float)Math.Cos(a), cy = (float)Math.Sin(a);
                            g.DrawLine(p, 8 + 4.7f * cx, 8 + 4.7f * cy, 8 + 6.6f * cx, 8 + 6.6f * cy);
                        }
                        break;
                    case Glyph.Race:
                        g.DrawLine(p, 3, 1, 3, 15); g.DrawRectangle(p, 3, 2, 11, 8);
                        using (SolidBrush b = new SolidBrush(color)) {
                            g.FillRectangle(b, 3, 2, 3.7f, 4); g.FillRectangle(b, 6.7f, 6, 3.7f, 4);
                            g.FillRectangle(b, 10.4f, 2, 3.6f, 4);
                        }
                        break;
                    case Glyph.Compare: Line(g,p,1,11,5,6,9,9,15,3); Line(g,p,1,14,5,11,8,12,15,8); break;
                    case Glyph.Play:
                        using (SolidBrush b = new SolidBrush(color)) g.FillPolygon(b, new[] { new Point(4,2), new Point(14,8), new Point(4,14) });
                        break;
                    case Glyph.Pause: g.DrawLine(p,5,3,5,13); g.DrawLine(p,11,3,11,13); break;
                    case Glyph.Restart: g.DrawLine(p,3,3,3,13); Line(g,p,12,3,5,8,12,13,12,3); break;
                    case Glyph.Clock: g.DrawEllipse(p,2,2,12,12); Line(g,p,8,4,8,8,11,9); break;
                    case Glyph.Follow:
                        g.DrawEllipse(p,3,3,10,10); g.DrawEllipse(p,7,7,2,2);
                        Line(g,p,8,1,8,4); Line(g,p,8,12,8,15); Line(g,p,1,8,4,8); Line(g,p,12,8,15,8); break;
                    case Glyph.Fit: Line(g,p,2,6,2,2,6,2); Line(g,p,10,2,14,2,14,6); Line(g,p,14,10,14,14,10,14); Line(g,p,6,14,2,14,2,10); break;
                    case Glyph.Download: Line(g,p,8,1,8,10); Line(g,p,5,7,8,10,11,7); Line(g,p,2,11,2,14,14,14,14,11); break;
                    case Glyph.Refresh: g.DrawArc(p,2,2,12,12,26,291); Line(g,p,14,2,14,6,10,6); break;
                    case Glyph.Folder: Line(g,p,2,13,2,4,7,4,9,6,14,6,14,13,2,13); break;
                    case Glyph.Layers: Line(g,p,1,6,8,2,15,6,8,10,1,6); Line(g,p,1,10,8,14,15,10); break;
                }
            }
            g.Restore(state);
        }

        private static void Line(Graphics g, Pen pen, params int[] coords)
        {
            Point[] points = new Point[coords.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = new Point(coords[i*2], coords[i*2+1]);
            g.DrawLines(pen, points);
        }
    }

    internal sealed class CaptionLabel : Label
    {
        private string caption = "";
        internal Color Chip { get; set; }

        public override string Text
        {
            get { return caption ?? ""; }
            set
            {
                string next = value ?? "";
                if (caption == next) return;
                caption = next;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle area = new Rectangle(Padding.Left, Padding.Top, Math.Max(0, Width - Padding.Horizontal), Math.Max(0, Height - Padding.Vertical));
            if (!Chip.IsEmpty && Width > 2 && Height > 2)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = Chrome.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), Height / 2f))
                using (SolidBrush fill = new SolidBrush(Chip))
                    e.Graphics.FillPath(fill, path);
            }
            TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
            if (TextAlign == ContentAlignment.MiddleCenter) flags |= TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(e.Graphics, Text, Font, area, ForeColor, flags);
        }
    }
}
