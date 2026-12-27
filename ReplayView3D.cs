using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class ReplayView3D : Control
    {
        private const double Near = 1.0;
        private const double DefaultTilt = .68;
        private const double DefaultOrbit = -.28;
        private const int SegmentsPerSpan = 32;
        private readonly Comparison data;
        private readonly RaceReplay replay;
        private Vec overviewCenter;
        private readonly Font badgeFont = Theme.Font(9, true);
        private readonly PointF[] left, right, leftLine, rightLine;
        private readonly bool hasRoad;
        private readonly GroundSpan[] roadSpans, routeSpansA, routeSpansB;
        private readonly bool[] visibleRoad;
        private readonly double circuitSpan;
        private TrackElevation elevation;
        private Vec[] terrainLeft, terrainRight, terrainA, terrainB;
        private GroundSpan[] terrainSpans;
        private readonly List<TerrainOrder> terrainOrder = new List<TerrainOrder>();
        private readonly List<ScreenFace> cars = new List<ScreenFace>();
        private readonly Vec[] entry = new Vec[4], clipped = new Vec[6];
        private readonly PointF[][] projectedQuads = { null, null, null, new PointF[3], new PointF[4], new PointF[5], new PointF[6] };
        private readonly PointF[][] ribbons = new PointF[SegmentsPerSpan + 2][];
        private Vec target;
        private double azimuth, tilt = DefaultTilt, distance, zoom = 1, bearing, orbit = DefaultOrbit;
        private Camera camera;
        private bool cameraReady;
        private MouseButtons drag;
        private Point pointer;

        internal event Action FollowChanged;
        internal bool Following { get; private set; }

        internal ReplayView3D(Comparison data, RaceReplay replay)
        {
            this.data = data;
            this.replay = replay;
            TrackSurface surface = data.DetailedMap == null ? null : data.DetailedMap.Surface;
            hasRoad = surface != null;
            left = hasRoad ? surface.Left : new PointF[0];
            right = hasRoad ? surface.Right : new PointF[0];
            leftLine = new PointF[left.Length];
            rightLine = new PointF[left.Length];

            for (int i = 0; i < left.Length; i++)
            {
                double width = (Vec.Ground(left[i]) - Vec.Ground(right[i])).Length;
                double safeWidth = Math.Max(1, width);
                leftLine[i] = Between(left[i], right[i], .13 / safeWidth);
                rightLine[i] = Between(right[i], left[i], .13 / safeWidth);
            }
            RectangleF extent = hasRoad ? RectangleF.Union(GroundBounds(left, 0, left.Length - 1), GroundBounds(right, 0, right.Length - 1)) :
                GroundBounds(data.RouteA, 0, data.RouteA.Length - 1);
            if (data.RecordedLap != null)
            {
                if (hasRoad) extent = RectangleF.Union(extent, GroundBounds(data.RouteA, 0, data.RouteA.Length - 1));
                if (replay.HasReference) extent = RectangleF.Union(extent, GroundBounds(data.RouteB, 0, data.RouteB.Length - 1));
            }
            overviewCenter = new Vec(extent.Left + extent.Width * .5, extent.Top + extent.Height * .5, 0);
            circuitSpan = Math.Max(extent.Width, extent.Height);
            roadSpans = hasRoad ? SplitGround(left, right) : new GroundSpan[0];
            routeSpansA = SplitGround(data.RouteA, null);
            routeSpansB = replay.HasReference ? SplitGround(data.RouteB, null) : null;
            visibleRoad = new bool[roadSpans.Length];
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            TabStop = true;
            BackColor = Color.FromArgb(21, 33, 38);
            AccessibleName = Ui.T("Тестовый 3D-повтор", "Experimental 3D replay");
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Following = true;
        }

        internal void RestoreCamera(ReplayView3D previous)
        {
            Following = previous.Following;
            target = previous.target;
            azimuth = previous.azimuth;
            tilt = previous.tilt;
            distance = previous.distance;
            zoom = previous.zoom;
            bearing = previous.bearing;
            orbit = previous.orbit;
            cameraReady = previous.cameraReady;
        }

        internal void SetElevation(TrackElevation profile, bool reset)
        {
            elevation = profile;
            overviewCenter = new Vec(overviewCenter.X, overviewCenter.Y, profile == null ? 0 : (profile.Minimum + profile.Maximum) / 2);
            terrainLeft = terrainRight = terrainA = terrainB = null;
            terrainSpans = null;
            if (profile != null && hasRoad)
            {
                terrainLeft = Raised(left);
                terrainRight = Raised(right);
                terrainA = RaisedRoute(data.RouteA);
                if (replay.HasReference) terrainB = RaisedRoute(data.RouteB);
                const int stride = 5;
                terrainSpans = new GroundSpan[(left.Length - 2) / stride + 1];
                for (int i = 0; i < terrainSpans.Length; i++)
                {
                    int first = i * stride, last = Math.Min(left.Length - 1, first + stride);
                    RectangleF bounds = RectangleF.Union(GroundBounds(left, first, last), GroundBounds(right, first, last));
                    double low = terrainLeft[first].Z, high = low;
                    for (int j = first; j <= last; j++)
                    {
                        low = Math.Min(low, terrainLeft[j].Z);
                        high = Math.Max(high, terrainLeft[j].Z);
                        bounds = Include(bounds, terrainA[j]);
                        if (terrainB != null) bounds = Include(bounds, terrainB[j]);
                    }
                    terrainSpans[i] = new GroundSpan(first, last, bounds, low, high);
                }
            }
            if (reset && !Following) FitTrack();
            else Frame(true);
        }

        private static RectangleF Include(RectangleF bounds, Vec point)
        {
            return RectangleF.FromLTRB(Math.Min(bounds.Left, (float)point.X), Math.Min(bounds.Top, (float)point.Y),
                Math.Max(bounds.Right, (float)point.X), Math.Max(bounds.Bottom, (float)point.Y));
        }

        private Vec[] Raised(PointF[] points)
        {
            var raised = new Vec[points.Length];
            for (int i = 0; i < points.Length; i++)
                raised[i] = Vec.Ground(points[i], elevation.At(i / (double)(points.Length - 1)));
            return raised;
        }

        private Vec[] RaisedRoute(PointF[] route)
        {
            var raised = new Vec[left.Length];
            for (int i = 0; i < raised.Length; i++)
                raised[i] = Position(route, data.Length * i / (raised.Length - 1));
            return raised;
        }

        internal void SetFollow(bool enabled)
        {
            if (Following == enabled) return;
            Following = enabled;
            if (enabled) { orbit = DefaultOrbit; zoom = 1; }
            Frame(true);
            if (FollowChanged != null) FollowChanged();
        }

        internal void FitTrack()
        {
            SetFollow(false);
            target = overviewCenter;
            azimuth = -Math.PI / 2;
            tilt = 1.20;
            // In camera coordinates, pulling back changes depth without changing X or Y.
            var view = new Camera(target, azimuth, tilt, 1, Focal, Width, Height);
            double fitted = Math.Max(FitDistance(left, view), FitDistance(right, view));
            if (data.RecordedLap != null)
            {
                fitted = Math.Max(fitted, FitDistance(data.RouteA, view));
                if (replay.HasReference) fitted = Math.Max(fitted, FitDistance(data.RouteB, view));
            }
            distance = Math.Max(15, fitted * 1.03);
            zoom = 1;
            cameraReady = true;
            Invalidate();
        }

        private double Focal { get { return Math.Max(1, Height) * 1.05; } }

        private double FitDistance(PointF[] edge, Camera view)
        {
            double result = 0;
            double halfWidth = Math.Max(1, Width * .43), halfHeight = Math.Max(1, Height * .40);
            for (int i = 0; i < edge.Length; i++)
            {
                double height = HeightAt(i / (double)(edge.Length - 1));
                Vec location = view.View(Vec.Ground(edge[i], height));
                double depth = Focal * Math.Max(Math.Abs(location.X) / halfWidth, Math.Abs(location.Y) / halfHeight);
                result = Math.Max(result, Math.Max(Near, depth) - location.Z + 1);
            }
            return result;
        }

        internal void Frame(bool snap)
        {
            if (Following)
            {
                Vec a = CarPosition(replay.A.Lap, replay.A.Position, data.RouteA);
                Vec b = replay.HasReference ? CarPosition(replay.B.Lap, replay.B.Position, data.RouteB) : a;
                target = (a + b) * .5 + new Vec(0, 0, .45);
                double station = data.ReplayDistance(replay.A.Lap, replay.A.Position.Distance);
                if (replay.HasReference)
                    station = (station + data.ReplayDistance(replay.B.Lap, replay.B.Position.Distance)) * .5;
                Vec nose = Forward(data.Center, station, 9);
                double heading = Math.Atan2(nose.Y, nose.X);
                bearing = snap || !cameraReady ? heading : bearing + Values.Angle(heading - bearing) * .10;
                azimuth = bearing + orbit;
                double gap = (a - b).Length;
                double margin = Math.Max(10, Math.Min(Width, Height) * .37);
                double required = gap / 2 + Focal * (gap / 2 + 4) / margin + 6;
                double desired = Math.Max(required, 38 * zoom + gap * .62);
                distance = snap || !cameraReady || desired > distance ? desired : distance + (desired - distance) * .13;
                cameraReady = true;
            }
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Following) Frame(true);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Form host = FindForm();
            if (host != null && host.ContainsFocus && Control.MouseButtons == MouseButtons.None) Focus();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Right && e.Button != MouseButtons.Middle) return;
            drag = e.Button;
            pointer = e.Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag == MouseButtons.None) return;
            int dx = e.X - pointer.X, dy = e.Y - pointer.Y;
            pointer = e.Location;
            if (drag == MouseButtons.Right)
            {
                if (Following) orbit = Values.Angle(orbit - dx * .011);
                else azimuth = Values.Angle(azimuth - dx * .011);
                tilt = Values.Clamp(tilt + dy * .009, .24, 1.49);
            }
            else if (drag == MouseButtons.Middle)
            {
                SetFollow(false);
                double units = distance / Focal;
                Vec rightward = new Vec(-Math.Sin(azimuth), Math.Cos(azimuth), 0);
                Vec forward = new Vec(Math.Cos(azimuth), Math.Sin(azimuth), 0);
                target += (rightward * -dx + forward * (dy / Math.Sin(tilt))) * units;
            }
            Frame(false);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (drag == e.Button) Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) drag = MouseButtons.None;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            double scale = Math.Pow(.82, e.Delta / 120.0);
            if (Following) zoom = Values.Clamp(zoom * scale, .52, 8);
            else distance = Values.Clamp(distance * scale, 15, 6000);
            Frame(true);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            if (Width < 3 || Height < 3) return;
            if (!cameraReady) Frame(true);
            camera = new Camera(target, azimuth, tilt, distance, Focal, Width, Height);
            Graphics g = args.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            using (var lawn = new LinearGradientBrush(ClientRectangle, Color.FromArgb(28, 46, 49), Color.FromArgb(15, 26, 33), 90))
                g.FillRectangle(lawn, ClientRectangle);
            PaintGrid(g);
            if (elevation == null && hasRoad)
            {
                for (int i = 0; i < roadSpans.Length; i++) visibleRoad[i] = camera.CanSeeGround(roadSpans[i].Bounds);
                PaintStrip(g, left, right, Color.FromArgb(59, 65, 73));
                PaintStrip(g, left, leftLine, Color.FromArgb(210, 213, 215));
                PaintStrip(g, right, rightLine, Color.FromArgb(210, 213, 215));
                if (visibleRoad[0]) PaintStart(g);
            }
            if (elevation == null || !hasRoad)
            {
                PaintRoute(g, data.RouteA, routeSpansA, Theme.Red);
                if (replay.HasReference) PaintRoute(g, data.RouteB, routeSpansB, Theme.Blue);
            }

            Vec a = CarPosition(replay.A.Lap, replay.A.Position, data.RouteA);
            Vec b = replay.HasReference ? CarPosition(replay.B.Lap, replay.B.Position, data.RouteB) : a;
            bool overlap = replay.HasReference && (b - a).Length < 3.4;
            cars.Clear();
            AddCar(g, a, data.RouteA, replay.A, Theme.Red, overlap);
            if (replay.HasReference) AddCar(g, b, data.RouteB, replay.B, Theme.Blue, overlap);
            cars.Sort((first, second) => second.Depth.CompareTo(first.Depth));
            if (terrainSpans == null)
            {
                foreach (ScreenFace face in cars) PaintFace(g, face);
            }
            else PaintTerrain(g);
            PaintBadge(g, a, Theme.Red, "A", replay.HasReference ? -1 : 0);
            if (replay.HasReference) PaintBadge(g, b, Theme.Blue, "B", 1);
        }

        private static void PaintFace(Graphics g, ScreenFace face)
        {
            using (var fill = new SolidBrush(face.Color)) g.FillPolygon(fill, face.Points);
        }

        private void PaintTerrain(Graphics g)
        {
            terrainOrder.Clear();
            for (int i = 0; i < terrainSpans.Length; i++)
            {
                GroundSpan span = terrainSpans[i];
                if (!camera.CanSeeGround(span.Bounds, span.Low, span.High)) continue;
                int middle = (span.First + span.Last) / 2;
                terrainOrder.Add(new TerrainOrder(i, camera.View((terrainLeft[middle] + terrainRight[middle]) * .5).Z));
            }
            terrainOrder.Sort((a, b) => b.Depth.CompareTo(a.Depth));
            int overlap = data.RecordedLap != null ? (int)Math.Ceiling(9 * (left.Length - 1) / data.Length) : 0;
            using (var edge = new Pen(Color.FromArgb(210, 213, 215), 1f))
            using (var red = new Pen(Color.FromArgb(170, Theme.Red), 1.7f))
            using (var blue = new Pen(Color.FromArgb(170, Theme.Blue), 1.7f))
            using (var asphalt = new SolidBrush(Color.Black))
            using (var shape = new GraphicsPath(FillMode.Winding))
            {
                int car = 0;
                foreach (TerrainOrder order in terrainOrder)
                {
                    while (car < cars.Count && cars[car].Depth > order.Depth + 4) PaintFace(g, cars[car++]);
                    GroundSpan span = terrainSpans[order.Index];
                    shape.Reset();
                    for (int i = span.First + 1; i <= span.Last; i++)
                    {
                        entry[0] = terrainLeft[i - 1]; entry[1] = terrainLeft[i];
                        entry[2] = terrainRight[i]; entry[3] = terrainRight[i - 1];
                        PointF[] polygon = Polygon(entry, true);
                        if (polygon != null) shape.AddPolygon(polygon);
                    }
                    if (shape.PointCount == 0) continue;
                    Vec slope = terrainLeft[span.Last] - terrainLeft[span.First];
                    double horizontal = Math.Max(1, Math.Sqrt(slope.X * slope.X + slope.Y * slope.Y));
                    int light = (int)Values.Clamp(slope.Z / horizontal * 69, -17, 17);
                    asphalt.Color = Color.FromArgb(59 + light, 65 + light, 73 + light);
                    g.FillPath(asphalt, shape);
                    DrawTerrainLine(g, edge, terrainLeft, span);
                    DrawTerrainLine(g, edge, terrainRight, span);
                    if (order.Index == 0) PaintStart(g);
                    // A GPS trace can cross a road span's end before the corresponding lap-distance sample.
                    // Overlap the trace across nearby spans, which still paint in depth order.
                    DrawTerrainLine(g, red, terrainA, span, overlap);
                    if (terrainB != null) DrawTerrainLine(g, blue, terrainB, span, overlap);
                }
                while (car < cars.Count) PaintFace(g, cars[car++]);
            }
        }

        private void DrawTerrainLine(Graphics g, Pen pen, Vec[] line, GroundSpan span, int overlap = 0)
        {
            int first = Math.Max(0, span.First - overlap), last = Math.Min(line.Length - 1, span.Last + overlap);
            for (int i = first + 1; i <= last; i++)
            {
                PointF from, to;
                if (Segment(line[i - 1], line[i], out from, out to)) g.DrawLine(pen, from, to);
            }
        }

        private static GroundSpan[] SplitGround(PointF[] a, PointF[] b)
        {
            var spans = new GroundSpan[(a.Length - 2) / SegmentsPerSpan + 1];
            for (int i = 0; i < spans.Length; i++)
            {
                int first = i * SegmentsPerSpan, last = Math.Min(a.Length - 1, first + SegmentsPerSpan);
                RectangleF bounds = GroundBounds(a, first, last);
                if (b != null) bounds = RectangleF.Union(bounds, GroundBounds(b, first, last));
                spans[i] = new GroundSpan(first, last, bounds);
            }
            return spans;
        }

        private static RectangleF GroundBounds(PointF[] points, int first, int last)
        {
            PointF start = points[first];
            float left = start.X, right = start.X, top = start.Y, bottom = start.Y;
            for (int i = first + 1; i <= last; i++)
            {
                PointF point = points[i];
                left = Math.Min(left, point.X);
                right = Math.Max(right, point.X);
                top = Math.Min(top, point.Y);
                bottom = Math.Max(bottom, point.Y);
            }
            return RectangleF.FromLTRB(left, top, right, bottom);
        }

        private void PaintGrid(Graphics g)
        {
            double major = distance > 1500 ? 200 : distance > 700 ? 100 : 50;
            int extent = (int)Math.Ceiling(Math.Max(circuitSpan * 2.4, distance * 3.2) / major);
            double x = Math.Floor(target.X / major) * major, y = Math.Floor(target.Y / major) * major;
            double span = extent * major;
            double floor = elevation == null ? 0 : elevation.Minimum - 1.5;
            // Thin distant grid lines fade before they merge into a bright band at the horizon.
            double fadeDepth = Math.Max(100, Math.Sqrt(Focal * major * Math.Max(0, camera.Altitude - floor) / 1.5));
            var pens = new[] {
                new Pen(Color.FromArgb(29, 153, 184, 182), 1),
                new Pen(Color.FromArgb(14, 153, 184, 182), 1),
                new Pen(Color.FromArgb(4, 153, 184, 182), 1)
            };
            try
            {
                for (int i = -extent; i <= extent; i++)
                {
                    double u = x + i * major, v = y + i * major;
                    DrawMajorGridLine(g, pens, new Vec(u, y - span, floor), new Vec(u, y + span, floor), fadeDepth);
                    DrawMajorGridLine(g, pens, new Vec(x - span, v, floor), new Vec(x + span, v, floor), fadeDepth);
                }
            }
            finally { foreach (Pen pen in pens) pen.Dispose(); }

            if (distance >= 270) return;
            double minor = distance > 95 ? 20 : 10;
            int detail = (int)Math.Ceiling(distance * 2.7 / minor);
            x = Math.Floor(target.X / minor) * minor;
            y = Math.Floor(target.Y / minor) * minor;
            span = detail * minor;
            for (int i = -detail + 1; i < detail; i++)
            {
                double u = x + i * minor, v = y + i * minor;
                int fade = (int)(36 * (1 - Math.Abs(i) / (double)detail));
                if (u % major != 0) DrawFadingGridLine(g, new Vec(u, y - span, floor), new Vec(u, y + span, floor), fade);
                if (v % major != 0) DrawFadingGridLine(g, new Vec(x - span, v, floor), new Vec(x + span, v, floor), fade);
            }
        }

        private void DrawMajorGridLine(Graphics g, Pen[] pens, Vec from, Vec to, double range)
        {
            Vec a = camera.View(from), b = camera.View(to);
            if ((camera.Outside(a) & camera.Outside(b)) != 0) return;
            if (a.Z > b.Z) { Vec swap = a; a = b; b = swap; }
            double span = b.Z - a.Z;
            double low = Math.Max(a.Z, Near);
            double high = Math.Min(b.Z, range);
            if (low > high) return;
            if (span < .0001)
            {
                int index = Math.Min(pens.Length - 1, (int)(low / range * pens.Length));
                g.DrawLine(pens[index], camera.Project(a), camera.Project(b));
                return;
            }
            for (int i = 0; i < pens.Length; i++)
            {
                double start = Math.Max(low, range * i / pens.Length);
                double end = Math.Min(high, range * (i + 1) / pens.Length);
                if (end <= start) continue;
                Vec first = a + (b - a) * ((start - a.Z) / span);
                Vec last = a + (b - a) * ((end - a.Z) / span);
                g.DrawLine(pens[i], camera.Project(first), camera.Project(last));
            }
        }

        private void DrawFadingGridLine(Graphics g, Vec a, Vec b, int alpha)
        {
            PointF from, to;
            if (!Segment(a, b, out from, out to)) return;
            double dx = to.X - from.X, dy = to.Y - from.Y;
            if (dx * dx + dy * dy < 1) return;
            Color ink = Color.FromArgb(alpha, 153, 184, 182);
            Color clear = Color.FromArgb(0, ink);
            using (var fade = new LinearGradientBrush(from, to, clear, clear))
            {
                fade.InterpolationColors = new ColorBlend {
                    Positions = new[] { 0f, .24f, .76f, 1f },
                    Colors = new[] { clear, ink, ink, clear }
                };
                using (var pen = new Pen(fade, 1)) g.DrawLine(pen, from, to);
            }
        }

        private void PaintStrip(Graphics g, PointF[] a, PointF[] b, Color color)
        {
            using (var path = new GraphicsPath(FillMode.Winding))
            using (var paint = new SolidBrush(color))
            {
                for (int span = 0; span < roadSpans.Length; span++)
                {
                    if (!visibleRoad[span]) continue;
                    GroundSpan batch = roadSpans[span];
                    if (AddRibbon(path, a, b, batch)) continue;
                    for (int i = batch.First + 1; i <= batch.Last; i++)
                    {
                        entry[0] = Vec.Ground(a[i - 1]); entry[1] = Vec.Ground(a[i]);
                        entry[2] = Vec.Ground(b[i]); entry[3] = Vec.Ground(b[i - 1]);
                        PointF[] quad = Polygon(entry, true);
                        if (quad != null) path.AddPolygon(quad);
                    }
                }
                if (path.PointCount > 0) g.FillPath(paint, path);
            }
        }

        private bool AddRibbon(GraphicsPath path, PointF[] a, PointF[] b, GroundSpan span)
        {
            int count = span.Last - span.First + 1;
            PointF[] ribbon = ribbons[count] ?? (ribbons[count] = new PointF[2 * count]);
            for (int i = 0; i < count; i++)
            {
                Vec leftEdge = camera.View(Vec.Ground(a[span.First + i]));
                Vec rightEdge = camera.View(Vec.Ground(b[span.First + i]));
                // Clip individual quads where the near plane cuts the road, to avoid connecting separated parts of a bend.
                if (leftEdge.Z < Near || rightEdge.Z < Near) return false;
                ribbon[i] = camera.Project(leftEdge);
                ribbon[ribbon.Length - 1 - i] = camera.Project(rightEdge);
            }
            path.AddPolygon(ribbon);
            return true;
        }

        private void PaintStart(Graphics g)
        {
            Vec l = elevation == null ? Vec.Ground(left[0]) : terrainLeft[0];
            Vec r = elevation == null ? Vec.Ground(right[0]) : terrainRight[0];
            Vec forward = Forward(data.Center, 0, 4) * .48;
            using (var light = new SolidBrush(Color.FromArgb(222, 224, 226)))
            using (var dark = new SolidBrush(Color.FromArgb(34, 40, 45)))
                for (int i = 0; i < 16; i++)
                    for (int row = 0; row < 2; row++)
                    {
                        Vec a = l + (r - l) * (i / 16.0) + forward * row;
                        Vec b = l + (r - l) * ((i + 1) / 16.0) + forward * row;
                        entry[0] = a; entry[1] = b; entry[2] = b + forward; entry[3] = a + forward;
                        PointF[] tile = Polygon(entry, true);
                        if (tile != null) g.FillPolygon((i + row) % 2 == 0 ? light : dark, tile);
                    }
        }

        private void PaintRoute(Graphics g, PointF[] route, GroundSpan[] spans, Color color)
        {
            using (var line = new Pen(Color.FromArgb(151, color), 1.7f) { LineJoin = LineJoin.Round })
            using (var path = new GraphicsPath())
            {
                bool active = false;
                double low = elevation == null ? 0 : elevation.Minimum, high = elevation == null ? 0 : elevation.Maximum;
                foreach (GroundSpan span in spans)
                {
                    if (!camera.CanSeeGround(span.Bounds, low, high))
                    {
                        active = false;
                        continue;
                    }
                    for (int i = span.First + 1; i <= span.Last; i++)
                    {
                        PointF a, b;
                        double fraction = (double)(route.Length - 1);
                        Vec first = Vec.Ground(route[i - 1], HeightAt((i - 1) / fraction));
                        Vec second = Vec.Ground(route[i], HeightAt(i / fraction));
                        if (!Segment(first, second, out a, out b))
                        {
                            active = false;
                            continue;
                        }
                        if (!active) path.StartFigure();
                        path.AddLine(a, b);
                        active = true;
                    }
                }
                if (path.PointCount > 0) g.DrawPath(line, path);
            }
        }

        private void AddCar(Graphics g, Vec center, PointF[] route, RaceReplay.Car car, Color tint, bool ghost)
        {
            Sample sample = car.Position;
            Vec forward = car.Lap.FromIbt ? RecordedHeading(car.Lap, sample.Distance) :
                Forward(route, data.ReplayDistance(car.Lap, sample.Distance), 5);
            Vec across = new Vec(-forward.Y, forward.X, 0).Unit;
            double pitch = double.IsNaN(sample.Pitch) ? 0 : Values.Clamp(sample.Pitch, -.22, .22);
            double roll = double.IsNaN(sample.Roll) ? 0 : Values.Clamp(sample.Roll, -.28, .28);
            Vec nose = elevation == null ? forward * Math.Cos(pitch) + new Vec(0, 0, Math.Sin(pitch)) : forward;
            Vec up = Vec.Cross(nose, across);
            Vec side = across * Math.Cos(roll) + up * Math.Sin(roll);
            up = Vec.Cross(nose, side);
            Vec basePoint = center + new Vec(0, 0, .37);
            entry[0] = center - forward * 1.9 - across * .9;
            entry[1] = center + forward * 2.05 - across * .9;
            entry[2] = center + forward * 2.05 + across * .9;
            entry[3] = center - forward * 1.9 + across * .9;
            PointF[] shadow = Polygon(entry);
            if (shadow != null)
            {
                var face = new ScreenFace(shadow, Color.FromArgb(88, 5, 8, 10), camera.View(center).Z + 1);
                if (terrainSpans == null) PaintFace(g, face);
                else cars.Add(face);
            }

            foreach (BodyFace face in CarBody.Faces)
            {
                double depth = 0;
                Vec[] vertices = face.Points.Length == 4 ? entry : new Vec[face.Points.Length];
                for (int i = 0; i < face.Points.Length; i++)
                {
                    Vec p = face.Points[i];
                    vertices[i] = basePoint + nose * p.X + side * p.Y + up * (p.Z - .37);
                    depth += camera.View(vertices[i]).Z;
                }
                PointF[] shape = Polygon(vertices);
                if (shape == null) continue;
                Color color = face.Painted ? Theme.Mix(tint, face.Shade, face.Blend) : face.Shade;
                cars.Add(new ScreenFace(shape, ghost ? Color.FromArgb(190, color) : color, depth / vertices.Length));
            }
        }

        private void PaintBadge(Graphics g, Vec center, Color tint, string name, int side)
        {
            Vec view = camera.View(center + new Vec(0, 0, 1.45));
            if (view.Z < Near) return;
            PointF dot = camera.Project(view);
            float w = 23, h = 20, x = dot.X - w / 2 + 17 * side, y = dot.Y - 22;
            if (x + w < 0 || x > Width || y + h < 0 || y > Height) return;
            Rectangle label = Rectangle.Round(new RectangleF(x, y, w, h));
            using (Pen stem = Theme.TrackPen(tint, 1.2f))
            using (SolidBrush bg = new SolidBrush(tint))
            using (SolidBrush ink = new SolidBrush(Color.FromArgb(15, 22, 29)))
            using (GraphicsPath shape = Chrome.Rounded(label, 6))
            using (StringFormat layout = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawLine(stem, dot, new PointF(x + w / 2, y + h));
                g.FillPath(bg, shape);
                g.DrawString(name, badgeFont, ink, label, layout);
            }
        }

        private Vec Position(PointF[] route, double station)
        {
            return Vec.Ground(data.MapAt(route, station), HeightAt(station / data.Length));
        }

        private double HeightAt(double fraction) { return elevation == null ? 0 : elevation.At(fraction); }

        private Vec CarPosition(Lap lap, Sample sample, PointF[] route)
        {
            return lap.FromIbt ? new Vec(sample.X, sample.Y, HeightAt(sample.Distance / lap.Length)) :
                Position(route, data.ReplayDistance(lap, sample.Distance));
        }

        private Vec RecordedHeading(Lap lap, double station)
        {
            Sample before = lap.At(station - 5), after = lap.At(station + 5);
            Vec direction = CarPosition(lap, after, null) - CarPosition(lap, before, null);
            return direction.Length > .0001 ? direction.Unit : new Vec(1, 0, 0);
        }

        private Vec Forward(PointF[] route, double station, double span)
        {
            double from = Math.Max(0, station - span);
            double to = Math.Min(data.Length, station + span);
            Vec direction = Position(route, to) - Position(route, from);
            return direction.Length > .0001 ? direction.Unit : new Vec(1, 0, 0);
        }

        private static PointF Between(PointF a, PointF b, double t)
        {
            return new PointF((float)(a.X + (b.X - a.X) * t), (float)(a.Y + (b.Y - a.Y) * t));
        }

        private PointF[] Polygon(Vec[] points, bool reuseQuad = false)
        {
            Vec[] result = points.Length <= 4 ? clipped : new Vec[points.Length * 2];
            int count = 0, outside = Camera.OutsideMask;
            Vec previous = camera.View(points[points.Length - 1]);
            foreach (Vec point in points)
            {
                Vec next = camera.View(point);
                outside &= camera.Outside(next);
                if ((previous.Z < Near) != (next.Z < Near)) result[count++] = CrossNear(previous, next);
                if (next.Z >= Near) result[count++] = next;
                previous = next;
            }
            if (count < 3 || outside != 0) return null;
            PointF[] pixels = reuseQuad ? projectedQuads[count] : new PointF[count];
            for (int i = 0; i < count; i++) pixels[i] = camera.Project(result[i]);
            return pixels;
        }

        private bool Segment(Vec x, Vec y, out PointF from, out PointF to)
        {
            Vec a = camera.View(x), b = camera.View(y);
            if ((camera.Outside(a) & camera.Outside(b)) != 0) { from = to = PointF.Empty; return false; }
            if (a.Z < Near) a = CrossNear(a, b);
            if (b.Z < Near) b = CrossNear(b, a);
            from = camera.Project(a); to = camera.Project(b);
            return true;
        }

        private static Vec CrossNear(Vec a, Vec b) { return a + (b - a) * ((Near - a.Z) / (b.Z - a.Z)); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) badgeFont.Dispose();
            base.Dispose(disposing);
        }

        private struct ScreenFace
        {
            internal readonly PointF[] Points;
            internal readonly Color Color;
            internal readonly double Depth;
            internal ScreenFace(PointF[] points, Color tint, double depth) { Points = points; Color = tint; Depth = depth; }
        }

        private struct GroundSpan
        {
            internal readonly int First, Last;
            internal readonly RectangleF Bounds;
            internal readonly double Low, High;
            internal GroundSpan(int first, int last, RectangleF bounds, double low = 0, double high = 0)
            { First = first; Last = last; Bounds = bounds; Low = low; High = high; }
        }

        private struct TerrainOrder
        {
            internal readonly int Index;
            internal readonly double Depth;
            internal TerrainOrder(int index, double depth) { Index = index; Depth = depth; }
        }

        private struct Camera
        {
            internal const int OutsideMask = 31;
            internal double Altitude { get { return position.Z; } }
            private readonly Vec position, right, up, forward;
            private readonly double focal, x, y, bottom;

            internal Camera(Vec target, double azimuth, double tilt, double distance, double focal, int width, int height)
            {
                double across = Math.Cos(tilt) * distance;
                position = target + new Vec(-Math.Cos(azimuth) * across, -Math.Sin(azimuth) * across, Math.Sin(tilt) * distance);
                forward = (target - position).Unit;
                // The map uses screen coordinates for the ground plane: +X right and +Y down.
                right = Vec.Cross(new Vec(0, 0, 1), forward).Unit;
                up = Vec.Cross(forward, right);
                this.focal = focal;
                x = width * .5; y = height * .49; bottom = height - y;
            }

            internal bool CanSeeGround(RectangleF bounds)
            {
                return BoundsMask(bounds, 0) == 0;
            }

            internal bool CanSeeGround(RectangleF bounds, double low, double high)
            {
                int mask = BoundsMask(bounds, low);
                return mask == 0 || (mask & BoundsMask(bounds, high)) == 0;
            }

            private int BoundsMask(RectangleF bounds, double height)
            {
                // A whole ground span can be skipped when its bounds are outside one view plane.
                int mask = Outside(View(new Vec(bounds.Left, bounds.Top, height)));
                if (mask == 0) return 0;
                mask &= Outside(View(new Vec(bounds.Right, bounds.Top, height)));
                if (mask == 0) return 0;
                mask &= Outside(View(new Vec(bounds.Left, bounds.Bottom, height)));
                return mask & Outside(View(new Vec(bounds.Right, bounds.Bottom, height)));
            }

            internal int Outside(Vec point)
            {
                const double padding = 3;
                double px = point.X * focal, py = point.Y * focal;
                double side = (x + padding) * point.Z;
                int result = point.Z < Near ? 1 : 0;
                if (px < -side) result |= 2;
                if (px > side) result |= 4;
                if (py > (y + padding) * point.Z) result |= 8;
                if (py < -(bottom + padding) * point.Z) result |= 16;
                return result;
            }

            internal Vec View(Vec point)
            {
                Vec delta = point - position;
                return new Vec(Vec.Dot(delta, right), Vec.Dot(delta, up), Vec.Dot(delta, forward));
            }

            internal PointF Project(Vec point)
            {
                return new PointF((float)(x + focal * point.X / point.Z), (float)(y - focal * point.Y / point.Z));
            }
        }

        private struct Vec
        {
            internal readonly double X, Y, Z;
            internal Vec(double x, double y, double z) { X = x; Y = y; Z = z; }
            internal static Vec Ground(PointF point, double height = 0) { return new Vec(point.X, point.Y, height); }
            internal double Length { get { return Math.Sqrt(Dot(this, this)); } }
            internal Vec Unit { get { return this * (1 / Length); } }
            internal static double Dot(Vec a, Vec b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
            internal static Vec Cross(Vec a, Vec b) { return new Vec(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }
            public static Vec operator +(Vec a, Vec b) { return new Vec(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
            public static Vec operator -(Vec a, Vec b) { return new Vec(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
            public static Vec operator *(Vec a, double scale) { return new Vec(a.X * scale, a.Y * scale, a.Z * scale); }
        }

        private sealed class BodyFace
        {
            internal readonly Vec[] Points;
            internal readonly Color Shade;
            internal readonly bool Painted;
            internal readonly double Blend;
            internal BodyFace(Color shade, bool painted, double blend, params Vec[] points)
            { Points = points; Shade = shade; Painted = painted; Blend = blend; }
        }

        private static class CarBody
        {
            internal static readonly BodyFace[] Faces = Build();

            private static BodyFace[] Build()
            {
                var faces = new List<BodyFace>();
                Color glass = Color.FromArgb(32, 50, 62);
                Color trim = Color.FromArgb(17, 23, 29);
                Color tire = Color.FromArgb(20, 25, 30);
                for (int side = -1; side <= 1; side += 2)
                {
                    Tire(faces, -1.17, side * .79, tire);
                    Tire(faces, 1.19, side * .79, tire);
                    double s = side;
                    faces.Add(Face(Color.Black, true, side < 0 ? .34 : .49,
                        P(-2, .72*s, .33), P(1.98, .70*s, .33), P(1.98, .74*s, .59), P(-2, .76*s, .67)));
                    faces.Add(Face(Color.Black, true, side < 0 ? .10 : .23,
                        P(-2, .76*s, .67), P(1.98, .74*s, .59), P(1.54, .80*s, .79), P(-1.57, .81*s, .83)));
                    faces.Add(Face(glass, false, 0,
                        P(-1.02, .65*s, .84), P(.81, .64*s, .84), P(.27, .48*s, 1.24), P(-.68, .48*s, 1.24)));
                    faces.Add(Face(Color.FromArgb(240, 240, 213), false, 0,
                        P(1.98, .38*s, .60), P(1.98, .70*s, .60), P(1.72, .72*s, .70), P(1.70, .39*s, .74)));
                    faces.Add(Face(Color.FromArgb(221, 48, 59), false, 0,
                        P(-2.006, .37*s, .57), P(-2.006, .70*s, .55), P(-2.006, .70*s, .65), P(-2.006, .37*s, .65)));
                }
                faces.Add(Face(Color.White, true, .17, P(-2,-.76,.67), P(-2,.76,.67), P(-1.57,.81,.83), P(-1.57,-.81,.83)));
                faces.Add(Face(Color.White, true, .24, P(-1.57,-.81,.83), P(-1.57,.81,.83), P(1.54,.80,.79), P(1.54,-.80,.79)));
                faces.Add(Face(Color.White, true, .14, P(1.54,-.80,.79), P(1.54,.80,.79), P(1.98,.74,.59), P(1.98,-.74,.59)));
                faces.Add(Face(Color.Black, true, .55, P(-2,-.76,.67), P(-2,.76,.67), P(-2,.72,.33), P(-2,-.72,.33)));
                faces.Add(Face(Color.Black, true, .38, P(1.98,-.74,.59), P(1.98,.74,.59), P(1.98,.70,.33), P(1.98,-.70,.33)));
                faces.Add(Face(trim,false,0, P(1.985,-.46,.39), P(1.985,.46,.39), P(1.985,.47,.53), P(1.985,-.47,.53)));
                faces.Add(Face(Color.FromArgb(57,76,89),false,0, P(.81,-.64,.84), P(.81,.64,.84), P(.27,.48,1.24), P(.27,-.48,1.24)));
                faces.Add(Face(glass,false,0, P(-1.02,-.65,.84), P(-1.02,.65,.84), P(-.68,.48,1.24), P(-.68,-.48,1.24)));
                faces.Add(Face(Color.FromArgb(31,40,52),false,0, P(-.68,-.48,1.24), P(-.68,.48,1.24), P(.27,.48,1.24), P(.27,-.48,1.24)));
                return faces.ToArray();
            }

            private static void Tire(List<BodyFace> faces, double x, double y, Color tire)
            {
                const int sides = 10;
                double outer = y + Math.Sign(y) * .14, inner = y - Math.Sign(y) * .14;
                Vec[] rim = new Vec[sides];
                for (int i = 0; i < sides; i++)
                {
                    double ang = i * Math.PI * 2 / sides, next = (i + 1) * Math.PI * 2 / sides;
                    Vec a = Wheel(x, outer, ang, .305), b = Wheel(x, outer, next, .305);
                    rim[i] = Wheel(x, outer + Math.Sign(y) * .003, ang, .178);
                    faces.Add(Face(tire, false, 0, a, b, Wheel(x, inner, next, .305), Wheel(x, inner, ang, .305)));
                }
                Vec[] end = new Vec[sides];
                for (int i = 0; i < sides; i++) end[i] = Wheel(x, outer, i * Math.PI * 2 / sides, .305);
                faces.Add(Face(tire, false, 0, end));
                faces.Add(Face(Color.FromArgb(115, 128, 138), false, 0, rim));
            }

            private static Vec Wheel(double x, double y, double angle, double radius)
            { return P(x + radius * Math.Cos(angle), y, .305 + radius * Math.Sin(angle)); }
            private static Vec P(double x, double y, double z) { return new Vec(x, y, z); }
            private static BodyFace Face(Color c, bool paint, double blend, params Vec[] vertices)
            { return new BodyFace(c, paint, blend, vertices); }
        }
    }
}
