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
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) { pressed = false; Invalidate(); } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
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
