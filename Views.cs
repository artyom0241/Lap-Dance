using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LapDance
{
    internal static class Theme
    {
        internal static Color Background, Surface, Raised, Plot, Border, Grid, Text, Muted, Red, Blue, Track, TrackEdge, KerbRed, KerbWhite, Active, Hover, Pressed, Accent, AccentInk;
        internal static bool IsLight;

        static Theme() { Apply(false, Palette.Dark[0]); }

        internal static void Apply(bool light, Palette palette)
        {
            IsLight = light;
            Background = palette.Background;
            Surface = palette.Surface;
            Plot = palette.Plot;
            Border = palette.Border;
            Text = palette.Text;
            Muted = palette.Muted;
            Accent = palette.Accent;
            AccentInk = palette.AccentInk;
            Raised = Mix(Surface, Text, 0.065);
            Hover = Mix(Surface, Text, 0.115);
            Pressed = Mix(Surface, Text, 0.17);
            Active = Mix(Surface, Accent, light ? 0.15 : 0.21);
            Grid = Mix(Plot, Muted, light ? 0.22 : 0.18);
            Track = Mix(Plot, Muted, 0.25);
            TrackEdge = Mix(Plot, Muted, 0.57);
            Red = Palette.Rgb(light ? 0xbc2941 : 0xff6579);
            Blue = Palette.Rgb(light ? 0x145cbb : 0x68aaff);
            KerbRed = Palette.Rgb(light ? 0xb84946 : 0xa75f5e);
            KerbWhite = Palette.Rgb(0xfff4e8);
        }

        internal static Color Mix(Color basis, Color ink, double part)
        {
            return Color.FromArgb((int)Math.Round(basis.R + (ink.R - basis.R) * part),
                (int)Math.Round(basis.G + (ink.G - basis.G) * part),
                (int)Math.Round(basis.B + (ink.B - basis.B) * part));
        }

        internal static Font Font(float size, bool bold = false)
        {
            return new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        internal static void TextAt(Graphics g, string text, Font font, Color color, float x, float y)
        {
            using (SolidBrush brush = new SolidBrush(color)) g.DrawString(text, font, brush, x, y);
        }

        internal static void CenterText(Graphics g, Rectangle box, string title, string detail)
        {
            using (Font headline = Font(15, true))
            using (Font body = Font(10))
            using (StringFormat format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (SolidBrush text = new SolidBrush(Text))
            using (SolidBrush muted = new SolidBrush(Muted))
            {
                g.DrawString(title, headline, text, new RectangleF(box.X + 12, box.Y + box.Height / 2 - 37, box.Width - 24, 33), format);
                g.DrawString(detail, body, muted, new RectangleF(box.X + 20, box.Y + box.Height / 2, box.Width - 40, 58), format);
            }
        }

        internal static Pen TrackPen(Color color, float width)
        {
            return new Pen(color, width) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        }

        internal static double NiceStep(double rough)
        {
            if (rough <= 0) return 1;
            double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double scaled = rough / power;
            return power * (scaled <= 1 ? 1 : scaled <= 2 ? 2 : scaled <= 5 ? 5 : 10);
        }
    }

    internal abstract class CachedPlot : Control
    {
        private RasterSurface layer, frame;
        private bool dirty = true;
        private Rectangle cursorBounds;
        internal int LayerBuilds { get; private set; }

        protected CachedPlot()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            RefreshAppearance();
        }

        internal void RefreshAppearance()
        {
            BackColor = Theme.Plot;
            InvalidateLayer();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            InvalidateLayer();
        }

        protected void InvalidateLayer()
        {
            dirty = true;
            cursorBounds = Rectangle.Empty;
            Invalidate();
        }

        protected void InvalidateCursor()
        {
            if (dirty || !Visible) return;
            Rectangle next = CursorBounds();
            if (!cursorBounds.IsEmpty) Invalidate(cursorBounds);
            if (!next.IsEmpty && next != cursorBounds) Invalidate(next);
            cursorBounds = next;
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 1 || Height < 1) return;
            if (dirty || layer == null)
            {
                if (layer == null || layer.Width != Width || layer.Height != Height)
                {
                    ReleaseBuffers();
                    layer = new RasterSurface(Width, Height);
                    frame = new RasterSurface(Width, Height);
                }
                layer.SetResolution(e.Graphics.DpiX, e.Graphics.DpiY);
                frame.SetResolution(e.Graphics.DpiX, e.Graphics.DpiY);
                using (Graphics background = layer.BeginDraw())
                {
                    background.Clear(Theme.Plot);
                    background.SmoothingMode = SmoothingMode.AntiAlias;
                    RenderLayer(background);
                }
                LayerBuilds++;
                dirty = false;
                cursorBounds = CursorBounds();
            }
            Rectangle clip = Rectangle.Intersect(ClientRectangle, e.ClipRectangle);
            if (clip.Width < 1 || clip.Height < 1) return;
            frame.CopyFrom(layer, clip);
            using (Graphics overlay = frame.BeginDraw())
            {
                overlay.SetClip(clip);
                overlay.SmoothingMode = SmoothingMode.AntiAlias;
                RenderOverlay(overlay);
            }
            frame.PaintTo(e.Graphics, clip);
        }

        protected abstract void RenderLayer(Graphics g);
        protected abstract void RenderOverlay(Graphics g);
        protected abstract Rectangle CursorBounds();

        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseBuffers();
            base.Dispose(disposing);
        }

        private void ReleaseBuffers()
        {
            if (layer != null) { layer.Dispose(); layer = null; }
            if (frame != null) { frame.Dispose(); frame = null; }
        }
    }

    internal sealed class MapView : CachedPlot
    {
        private readonly Session session;
        private readonly RaceReplay replay;
        private readonly Func<Point, double> trackAt;
        private PointF center;
        private RectangleF bounds;
        private double zoom = 1;
        private double rotation, cosRotation = 1, sinRotation;
        private MouseButtons gesture;
        private bool dragged;
        private Point press;
        private PointF centerAtPress;
        private double rotationAtPress;
        private double selectionStart;
        internal TrackMode Mode { get; private set; }
        internal double ZoomFactor { get { return zoom; } }

        private TrackDiagram ActiveDiagram
        {
            get
            {
                Comparison data = session.Data;
                return Mode == TrackMode.Diagram && data != null && data.DetailedMap != null ? data.DetailedMap.Diagram : null;
            }
        }

        private PointF[] RouteA { get { return ActiveDiagram == null ? session.Data.RouteA : session.Data.DiagramA; } }
        private PointF[] RouteB { get { return ActiveDiagram == null ? session.Data.RouteB : session.Data.DiagramB; } }
        private Color LineA { get { return ActiveDiagram == null || Theme.IsLight ? Theme.Red : Theme.Mix(Theme.Red, Color.Black, .24); } }
        private Color LineB { get { return ActiveDiagram == null || Theme.IsLight ? Theme.Blue : Theme.Mix(Theme.Blue, Color.Black, .29); } }

        private TrackSurface RoadSurface
        {
            get
            {
                TrackDiagram diagram = ActiveDiagram;
                if (diagram != null) return diagram.Surface;
                NavarraMap detailed = session.Data.DetailedMap;
                return detailed == null ? null : detailed.Surface;
            }
        }

        internal MapView(Session session, RaceReplay replay = null)
        {
            this.session = session;
            this.replay = replay;
            trackAt = Nearby;
            BackColor = Theme.Plot;
            Cursor = Cursors.Cross;
            TabStop = true;
            session.ViewChanged += InvalidateLayer;
            session.CursorChanged += InvalidateCursor;
            session.PreviewChanged += InvalidateCursor;
            session.FocusMap += FitSelection;
        }

        internal void RaceFrame() { InvalidateCursor(); }

        private Rectangle Camera
        {
            get { return new Rectangle(14, 10, Math.Max(1, Width - 28), Math.Max(1, Height - 26)); }
        }

        private double WorldScale
        {
            get { return zoom * Math.Min(Camera.Width / Math.Max(1.0, bounds.Width), Camera.Height / Math.Max(1.0, bounds.Height)); }
        }

        internal void FitSelection()
        {
            Comparison data = session.Data;
            if (data == null) { InvalidateLayer(); return; }
            int left = Math.Max(0, (int)(session.Start / data.Step));
            int right = Math.Min(data.Points.Length - 1, (int)Math.Ceiling(session.End / data.Step));
            FitRange(left, right);
        }

        internal void FitLap()
        {
            if (session.Data == null) return;
            SetRotation(0);
            FitRange(0, session.Data.Points.Length - 1);
        }

        internal void SetMode(TrackMode mode)
        {
            if (Mode == mode) return;
            bool wasDiagram = ActiveDiagram != null;
            Mode = mode;
            if (wasDiagram != (ActiveDiagram != null)) FitSelection();
            else InvalidateLayer();
        }

        private void FitRange(int left, int right)
        {
            PointF[] routeA = RouteA, routeB = RouteB;
            float x1 = float.MaxValue, y1 = float.MaxValue, x2 = float.MinValue, y2 = float.MinValue;
            for (int i = left; i <= right; i++)
            {
                PointF a = Rotate(routeA[i].X, routeA[i].Y);
                PointF b = Rotate(routeB[i].X, routeB[i].Y);
                x1 = Math.Min(x1, Math.Min(a.X, b.X));
                x2 = Math.Max(x2, Math.Max(a.X, b.X));
                y1 = Math.Min(y1, Math.Min(a.Y, b.Y));
                y2 = Math.Max(y2, Math.Max(a.Y, b.Y));
            }
            float pad = Math.Max(12, Math.Max(x2 - x1, y2 - y1) * 0.10f);
            bounds = RectangleF.FromLTRB(x1 - pad, y1 - pad, x2 + pad, y2 + pad);
            center = Unrotate((x1 + x2) / 2, (y1 + y2) / 2);
            zoom = 1;
            InvalidateLayer();
        }

        internal void ZoomIn() { ZoomRelative(1.5, new Point(Width / 2, Height / 2)); }
        internal void ZoomOut() { ZoomRelative(1 / 1.5, new Point(Width / 2, Height / 2)); }

        private void ZoomRelative(double amount, Point anchor)
        {
            if (session.Data == null) return;
            PointF old = World(anchor);
            zoom = Values.Clamp(zoom * amount, 0.2, 160);
            PointF next = World(anchor);
            center = new PointF(center.X + old.X - next.X, center.Y + old.Y - next.Y);
            InvalidateLayer();
        }

        private PointF Screen(PointF world)
        {
            Rectangle viewport = Camera;
            double zoomScale = WorldScale;
            PointF offset = Rotate(world.X - center.X, world.Y - center.Y);
            return new PointF((float)(viewport.Left + viewport.Width / 2.0 + offset.X * zoomScale),
                              (float)(viewport.Top + viewport.Height / 2.0 + offset.Y * zoomScale));
        }

        private PointF World(Point screen)
        {
            Rectangle viewport = Camera;
            double s = WorldScale;
            PointF offset = Unrotate((screen.X - viewport.Left - viewport.Width / 2.0) / s, (screen.Y - viewport.Top - viewport.Height / 2.0) / s);
            return new PointF(center.X + offset.X, center.Y + offset.Y);
        }

        private PointF Rotate(double x, double y)
        {
            return new PointF((float)(x * cosRotation - y * sinRotation), (float)(x * sinRotation + y * cosRotation));
        }

        private PointF Unrotate(double x, double y)
        {
            return new PointF((float)(x * cosRotation + y * sinRotation), (float)(-x * sinRotation + y * cosRotation));
        }

        private void SetRotation(double angle)
        {
            rotation = angle;
            cosRotation = Math.Cos(angle);
            sinRotation = Math.Sin(angle);
        }

        protected override void RenderLayer(Graphics g)
        {
            if (session.Data == null)
            {
                Theme.CenterText(g, ClientRectangle, Ui.T("Открой два круга", "Open two laps"), Ui.T("Перетащи сюда файлы .blap или .olap.", "Drop .blap or .olap files here."));
                return;
            }
            Comparison data = session.Data;
            bool aerial = data.DetailedMap != null && Mode == TrackMode.Photo;
            TrackDiagram diagram = ActiveDiagram;
            if (aerial) DrawAerial(g, data.DetailedMap);
            if (diagram != null)
            {
                Color road = Theme.IsLight ? Theme.Mix(Theme.Plot, Theme.Text, .26) : Color.FromArgb(233, 233, 239);
                using (SolidBrush ink = new SolidBrush(road)) g.FillPolygon(ink, Project(diagram.Surface.Asphalt), FillMode.Alternate);
            }
            else if (!aerial && data.DetailedMap != null && data.DetailedMap.Surface != null) DrawDiagram(g, data.DetailedMap.Surface);
            else if (!aerial)
                using (Pen baseLine = Theme.TrackPen(Theme.Track, 9)) g.DrawLines(baseLine, Project(data.Center));
            if (session.HasSection)
            {
                DrawRoadTint(g, session.Start, session.End, 69);
                DrawLines(g, Project(RouteA), Project(RouteB), aerial, 146);
                DrawRangeLines(g, session.Start, session.End, aerial);
            }
            else DrawLines(g, Project(RouteA), Project(RouteB), aerial, 255);
            if (diagram != null) DrawTurnLabels(g, diagram);
            else
            {
                DrawRouteMarks(g, data, aerial);
                DrawScale(g, aerial);
            }
        }

        private void DrawLines(Graphics g, PointF[] a, PointF[] b, bool aerial, int opacity)
        {
            if (aerial)
            {
                using (Pen outline = Theme.TrackPen(Color.FromArgb(Math.Min(196, opacity), 18, 19, 20), 4.4f))
                {
                    g.DrawLines(outline, a);
                    g.DrawLines(outline, b);
                }
            }
            using (Pen red = Theme.TrackPen(Color.FromArgb(opacity, LineA), 2.05f)) g.DrawLines(red, a);
            using (Pen blue = Theme.TrackPen(Color.FromArgb(opacity, LineB), 2.05f)) g.DrawLines(blue, b);
        }

        private void DrawRangeLines(Graphics g, double from, double to, bool aerial)
        {
            DrawLines(g, Trace(RouteA, from, to), Trace(RouteB, from, to), aerial, 255);
        }

        private PointF[] Trace(PointF[] route, double from, double to)
        {
            Comparison data = session.Data;
            int first = (int)Math.Floor(from / data.Step) + 1;
            int last = (int)Math.Ceiling(to / data.Step) - 1;
            PointF[] points = new PointF[Math.Max(0, last - first + 1) + 2];
            points[0] = Screen(data.MapAt(route, from));
            for (int i = 1; i < points.Length - 1; i++) points[i] = Screen(route[first + i - 1]);
            points[points.Length - 1] = Screen(data.MapAt(route, to));
            return points;
        }

        private PointF[] RoadSection(double from, double to)
        {
            Comparison data = session.Data;
            TrackSurface surface = RoadSurface;
            return surface == null ? Trace(data.Center, from, to) : Project(surface.Section(from, to, data.Length));
        }

        private void DrawRoadTint(Graphics g, double from, double to, int opacity)
        {
            PointF[] ribbon = RoadSection(from, to);
            Color tint = Color.FromArgb(opacity, Theme.Blue);
            if (RoadSurface != null)
                using (SolidBrush fill = new SolidBrush(tint)) g.FillPolygon(fill, ribbon);
            else
                using (Pen pen = Theme.TrackPen(tint, 9)) g.DrawLines(pen, ribbon);
        }

        protected override void RenderOverlay(Graphics g)
        {
            Comparison data = session.Data;
            if (data == null) return;
            if (replay != null)
            {
                DrawRaceMarker(g, RaceLocation(RouteA, replay.A.Position), Theme.Red, "A", -1);
                DrawRaceMarker(g, RaceLocation(RouteB, replay.B.Position), Theme.Blue, "B", 1);
                return;
            }
            if (session.HasPreview)
            {
                DrawRoadTint(g, session.PreviewStart, session.PreviewEnd, 116);
                DrawRangeLines(g, session.PreviewStart, session.PreviewEnd, Mode == TrackMode.Photo);
            }
            double ahead = ArrowStation(data.Length);
            DrawMarker(g, RouteA, LineA, ahead);
            DrawMarker(g, RouteB, LineB, ahead);
        }

        protected override Rectangle CursorBounds()
        {
            Comparison data = session.Data;
            if (data == null) return Rectangle.Empty;
            PointF[] routeA = RouteA, routeB = RouteB;
            if (replay != null)
            {
                Rectangle markers = BoundsOf(new[] { RaceLocation(routeA, replay.A.Position), RaceLocation(routeB, replay.B.Position) });
                markers.Inflate(27, 29);
                return Rectangle.Intersect(ClientRectangle, markers);
            }
            double ahead = ArrowStation(data.Length);
            Rectangle dirty = BoundsOf(new[] {
                Screen(data.MapAt(routeA, session.Cursor)), Screen(data.MapAt(routeA, ahead)),
                Screen(data.MapAt(routeB, session.Cursor)), Screen(data.MapAt(routeB, ahead))
            });
            if (session.HasPreview)
            {
                double lo = session.PreviewStart, hi = session.PreviewEnd;
                dirty = Rectangle.Union(dirty, BoundsOf(RoadSection(lo, hi)));
                dirty = Rectangle.Union(dirty, BoundsOf(Trace(routeA, lo, hi)));
                dirty = Rectangle.Union(dirty, BoundsOf(Trace(routeB, lo, hi)));
            }
            dirty.Inflate(10, 10);
            return Rectangle.Intersect(ClientRectangle, dirty);
        }

        private double ArrowStation(double length)
        {
            return Math.Min(length, session.Cursor + Math.Min(78, 21 / WorldScale) * 0.87);
        }

        private PointF RaceLocation(PointF[] route, Sample point)
        {
            return Screen(session.Data.MapAt(route, point.Distance));
        }

        private void DrawRaceMarker(Graphics g, PointF dot, Color color, string letter, int side)
        {
            PointF badge = new PointF(dot.X + side * 13, dot.Y - 15);
            using (Pen leader = Theme.TrackPen(color, 1.5f)) g.DrawLine(leader, dot, badge);
            using (SolidBrush edge = new SolidBrush(Theme.Plot))
            using (SolidBrush fill = new SolidBrush(color))
            {
                float r = side < 0 ? 6 : 4;
                g.FillEllipse(edge, dot.X - r - 1, dot.Y - r - 1, 2 * r + 2, 2 * r + 2);
                g.FillEllipse(fill, dot.X - r, dot.Y - r, 2 * r, 2 * r);
                g.FillEllipse(fill, badge.X - 9, badge.Y - 9, 18, 18);
            }
            using (SolidBrush text = new SolidBrush(Theme.IsLight ? Color.White : Color.FromArgb(15, 18, 24)))
            using (StringFormat format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(letter, Font, text, badge, format);
        }

        private static Rectangle BoundsOf(PointF[] path)
        {
            RectangleF extent = ExtentOf(path);
            return Rectangle.FromLTRB((int)Math.Floor(extent.Left), (int)Math.Floor(extent.Top),
                (int)Math.Ceiling(extent.Right), (int)Math.Ceiling(extent.Bottom));
        }

        private static RectangleF ExtentOf(PointF[] path)
        {
            float left = path[0].X, right = left, top = path[0].Y, bottom = top;
            foreach (PointF p in path)
            {
                left = Math.Min(left, p.X); right = Math.Max(right, p.X);
                top = Math.Min(top, p.Y); bottom = Math.Max(bottom, p.Y);
            }
            return RectangleF.FromLTRB(left, top, right, bottom);
        }

        private void DrawMarker(Graphics g, PointF[] route, Color color, double ahead)
        {
            Comparison data = session.Data;
            PointF dot = Screen(data.MapAt(route, session.Cursor));
            double tangent = Math.Max(0.25, Math.Min(4, 5 / WorldScale));
            PointF a = Screen(data.MapAt(route, Math.Max(0, ahead - tangent)));
            PointF b = Screen(data.MapAt(route, Math.Min(data.Length, ahead + tangent)));
            PointF tip = Screen(data.MapAt(route, ahead));
            double angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
            using (Pen pen = Theme.TrackPen(color, 2f))
                g.DrawLines(pen, new[] { ShiftPoint(tip, angle + 2.62, 8), tip, ShiftPoint(tip, angle - 2.62, 8) });
            DrawDot(g, dot, color);
        }

        private void DrawDiagram(Graphics g, TrackSurface surface)
        {
            using (SolidBrush asphalt = new SolidBrush(Theme.Track)) g.FillPolygon(asphalt, Project(surface.Asphalt), FillMode.Alternate);
            if (WorldScale > .38)
                using (Pen edge = Theme.TrackPen(Theme.TrackEdge, 1.05f))
                {
                    g.DrawLines(edge, Project(surface.Left));
                    g.DrawLines(edge, Project(surface.Right));
                }
            using (SolidBrush red = new SolidBrush(Theme.KerbRed))
            using (SolidBrush white = new SolidBrush(Theme.KerbWhite))
            {
                foreach (KerbStrip curb in surface.Kerbs)
                {
                    g.FillPolygon(red, Project(curb.Outline));
                    if (WorldScale > .38)
                        foreach (PointF[] stripe in curb.Stripes) g.FillPolygon(white, Project(stripe));
                }
            }
            using (Pen stripe = Theme.TrackPen(Theme.KerbWhite, 1.7f)) g.DrawLine(stripe, Screen(surface.Left[0]), Screen(surface.Right[0]));
        }

        private void DrawAerial(Graphics g, NavarraMap detailed)
        {
            RectangleF visible = RectangleF.Intersect(detailed.Coverage, ExtentOf(new[] {
                World(Point.Empty), World(new Point(Width, 0)), World(new Point(0, Height)), World(new Point(Width, Height))
            }));
            if (visible.Width <= 0 || visible.Height <= 0) return;
            float scaleX = detailed.Photo.Width / detailed.Coverage.Width;
            float scaleY = detailed.Photo.Height / detailed.Coverage.Height;
            RectangleF source = new RectangleF((visible.X - detailed.Coverage.X) * scaleX, (visible.Y - detailed.Coverage.Y) * scaleY,
                                               visible.Width * scaleX, visible.Height * scaleY);
            GraphicsState previous = g.Save();
            g.InterpolationMode = IsNavigating ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            PointF corner = Screen(visible.Location);
            if (rotation == 0)
            {
                PointF opposite = Screen(new PointF(visible.Right, visible.Bottom));
                g.DrawImage(detailed.Photo, RectangleF.FromLTRB(corner.X, corner.Y, opposite.X, opposite.Y), source, GraphicsUnit.Pixel);
            }
            else
                g.DrawImage(detailed.Photo, new[] { corner,
                    Screen(new PointF(visible.Right, visible.Top)), Screen(new PointF(visible.Left, visible.Bottom))
                }, source, GraphicsUnit.Pixel);
            g.Restore(previous);
        }

        private PointF[] Project(PointF[] line)
        {
            PointF[] result = new PointF[line.Length];
            for (int i = 0; i < line.Length; i++) result[i] = Screen(line[i]);
            return result;
        }

        private void DrawTurnLabels(Graphics g, TrackDiagram diagram)
        {
            using (Font font = Theme.Font(9, true))
            using (SolidBrush ink = new SolidBrush(Theme.Text))
            using (StringFormat format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                for (int i = 0; i < diagram.TurnLabels.Length; i++)
                {
                    PointF screen = Screen(diagram.TurnLabels[i]);
                    if (!ClientRectangle.Contains(Point.Round(screen))) continue;
                    g.DrawString((i + 1).ToString(Ui.Culture), font, ink, new RectangleF(screen.X - 14, screen.Y - 10, 28, 20), format);
                }
            }
        }

        private void DrawRouteMarks(Graphics g, Comparison data, bool aerial)
        {
            using (Font font = Theme.Font(8, true))
            using (SolidBrush brush = new SolidBrush(Theme.Muted))
            {
                for (int index = 0; index < data.A.Sectors.Length; index++)
                {
                    PointF screen = Screen(data.MapAt(data.Center, data.A.Sectors[index].Start));
                    if (!ClientRectangle.Contains(Point.Round(screen))) continue;
                    g.FillRectangle(brush, screen.X - 2, screen.Y - 2, 4, 4);
                    string label = index == 0 ? Ui.T("Старт", "Start") : "S" + (index + 1);
                    if (aerial)
                    {
                        SizeF text = g.MeasureString(label, font);
                        using (SolidBrush background = new SolidBrush(Color.FromArgb(226, Theme.Plot)))
                        using (GraphicsPath chip = Chrome.Rounded(new RectangleF(screen.X + 6, screen.Y - 21, text.Width + 4, text.Height + 2), 4))
                            g.FillPath(background, chip);
                    }
                    Theme.TextAt(g, label, font, Theme.Text, screen.X + 8, screen.Y - 20);
                }
            }
        }

        private static PointF ShiftPoint(PointF from, double angle, double distance)
        {
            return new PointF(from.X + (float)(Math.Cos(angle) * distance), from.Y + (float)(Math.Sin(angle) * distance));
        }

        private static void DrawDot(Graphics g, PointF point, Color color)
        {
            using (SolidBrush brush = new SolidBrush(color)) g.FillEllipse(brush, point.X - 4, point.Y - 4, 8, 8);
        }

        private void DrawScale(Graphics g, bool aerial)
        {
            double upper = Math.Min(105, Width / 4) / WorldScale;
            double meters = Theme.NiceStep(upper / 2.25);
            float length = (float)(meters * WorldScale);
            float left = 16, y = Height - 16;
            if (aerial)
                using (SolidBrush background = new SolidBrush(Color.FromArgb(218, Theme.Plot)))
                    g.FillRectangle(background, left - 6, y - 21, Math.Max(48, length + 12), 27);
            using (Pen pen = new Pen(aerial ? Theme.Text : Theme.Muted, 1.3f))
            {
                g.DrawLine(pen, left, y, left + length, y);
                g.DrawLine(pen, left, y - 4, left, y);
                g.DrawLine(pen, left + length, y - 4, left + length, y);
            }
            using (Font font = Theme.Font(8)) Theme.TextAt(g, Values.Number(meters, meters < 1 ? 1 : 0) + Ui.T(" м", " m"), font, Theme.Muted, left, y - 19);
        }

        private double Nearby(Point point)
        {
            if (session.Data == null || !ClientRectangle.Contains(point)) return -1;
            Comparison data = session.Data;
            PointF test = World(point);
            double radius = 24 / WorldScale, closest = radius * radius;
            double first = ClosestStation(RouteA, test, radius, data.Step, ref closest);
            double second = ClosestStation(RouteB, test, radius, data.Step, ref closest);
            return second >= 0 ? second : first;
        }

        private static double ClosestStation(PointF[] route, PointF test, double radius, double step, ref double closest)
        {
            double station = -1;
            for (int i = 1; i < route.Length; i++)
            {
                PointF a = route[i - 1], b = route[i];
                if (test.X < Math.Min(a.X, b.X) - radius || test.X > Math.Max(a.X, b.X) + radius ||
                    test.Y < Math.Min(a.Y, b.Y) - radius || test.Y > Math.Max(a.Y, b.Y) + radius) continue;
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double x = test.X - a.X, y = test.Y - a.Y;
                double lengthSquared = dx * dx + dy * dy;
                double t = lengthSquared > 0 ? Values.Clamp((x * dx + y * dy) / lengthSquared, 0, 1) : 0;
                x -= t * dx;
                y -= t * dy;
                double distance = x * x + y * y;
                if (distance >= closest) continue;
                closest = distance;
                station = (i - 1 + t) * step;
            }
            return station;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (gesture == MouseButtons.None) ZoomRelative(Math.Pow(1.24, e.Delta / 120.0), e.Location);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (session.Data == null || gesture != MouseButtons.None ||
                (e.Button != MouseButtons.Left && e.Button != MouseButtons.Middle && e.Button != MouseButtons.Right)) return;
            if (e.Button == MouseButtons.Left)
            {
                if (replay != null) return;
                selectionStart = Nearby(e.Location);
                if (selectionStart < 0) return;
            }
            Focus();
            gesture = e.Button;
            dragged = false;
            press = e.Location;
            centerAtPress = center;
            rotationAtPress = rotation;
            Capture = true;
        }

        private void UpdateGesture(Point point)
        {
            int dx = point.X - press.X, dy = point.Y - press.Y;
            if (!dragged && Math.Abs(dx) + Math.Abs(dy) <= 4) return;
            dragged = true;
            if (gesture == MouseButtons.Middle)
            {
                Cursor = Cursors.SizeAll;
                double scale = WorldScale;
                PointF offset = Unrotate(dx / scale, dy / scale);
                PointF next = new PointF(centerAtPress.X - offset.X, centerAtPress.Y - offset.Y);
                if (center != next) { center = next; InvalidateLayer(); }
            }
            else if (gesture == MouseButtons.Right)
            {
                Cursor = Cursors.SizeWE;
                double next = Values.Angle(rotationAtPress + dx * Math.PI / 360);
                if (next != rotation) { SetRotation(next); InvalidateLayer(); }
            }
            else
            {
                double end = Nearby(point);
                if (end < 0) return;
                if (Math.Abs(end - selectionStart) < 1) session.ClearPreview();
                else session.Preview(Math.Min(selectionStart, end), Math.Max(selectionStart, end));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (gesture != MouseButtons.None) { UpdateGesture(e.Location); return; }
            if (replay == null) session.Hover(e.Location, trackAt);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (gesture == MouseButtons.None || gesture != e.Button) return;
            UpdateGesture(e.Location);
            EndGesture();
            if (e.Button != MouseButtons.Left) return;
            if (dragged && session.HasPreview) session.Window(session.PreviewStart, session.PreviewEnd, true);
            else if (!dragged) session.Point(selectionStart, true);
        }

        private bool IsNavigating
        {
            get { return dragged && (gesture == MouseButtons.Middle || gesture == MouseButtons.Right); }
        }

        private void EndGesture()
        {
            if (IsNavigating && Mode == TrackMode.Photo) InvalidateLayer();
            gesture = MouseButtons.None;
            Capture = false;
            Cursor = Cursors.Cross;
        }

        internal bool CancelGesture()
        {
            if (gesture == MouseButtons.None) return false;
            if (gesture == MouseButtons.Left) session.ClearPreview();
            EndGesture();
            return true;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) CancelGesture();
        }
    }

}
