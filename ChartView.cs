using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class ChartView : CachedPlot
    {
        private enum Channel { Speed, Throttle, Brake, Gear, Rpm, Steering, Handbrake, LineDifference, TimeDelta }

        private struct Band
        {
            internal Rectangle Plot;
            internal Channel Channel;
            internal double Start, End, Min, Max;
            internal bool Missing;
            internal float X(double station) { return Plot.Left + (float)((station - Start) / (End - Start) * Plot.Width); }
            internal float Y(double value) { return Plot.Bottom - (float)((value - Min) / (Max - Min) * Plot.Height); }
            internal double Station(int x)
            {
                return Start + Values.Clamp((x - Plot.Left) / (double)Plot.Width, 0, 1) * (End - Start);
            }
        }

        private static readonly Channel[] Driving = { Channel.Speed, Channel.Throttle, Channel.Brake, Channel.Gear, Channel.Rpm, Channel.Steering, Channel.Handbrake };
        private static readonly Channel[] ComparisonChannels = { Channel.LineDifference, Channel.TimeDelta };
        private readonly Session session;
        private readonly bool overview;
        private readonly Channel[] channels;
        private readonly Band[] bands;
        private readonly Font readoutFont = Theme.Font(7.5f);
        private bool selecting;
        private Band selectionBand;
        private int selectionStart;

        internal ChartView(Session session, bool overview = false)
        {
            this.session = session;
            this.overview = overview;
            channels = overview ? ComparisonChannels : Driving;
            bands = new Band[channels.Length];
            Cursor = Cursors.Cross;
            TabStop = true;
            session.ViewChanged += InvalidateLayer;
            session.CursorChanged += InvalidateCursor;
            session.PreviewChanged += InvalidateCursor;
        }

        protected override void RenderLayer(Graphics g)
        {
            if (session.Data == null)
            {
                Array.Clear(bands, 0, bands.Length);
                if (overview)
                    Theme.CenterText(g, ClientRectangle, Ui.T("Разница между кругами", "Lap comparison"), "");
                else
                    Theme.CenterText(g, ClientRectangle, Ui.T("Телеметрия по дистанции", "Telemetry by distance"),
                        Ui.T("Открой один или два файла круга.", "Open one or two lap files."));
                return;
            }
            Comparison data = session.Data;
            if (overview && !data.HasReference)
            {
                Array.Clear(bands, 0, bands.Length);
                return;
            }
            int missing = 0, lastAvailable = 0;
            bool handbrake = data.A.IsRally || data.A.Has(Signal.Handbrake) || (data.B != null && data.B.Has(Signal.Handbrake));
            int count = channels.Length - (!overview && !handbrake ? 1 : 0);
            for (int i = 0; i < count; i++)
            {
                if (IsMissing(channels[i], data)) missing++;
                else lastAvailable = i;
            }
            bool compact = overview && Height < 120;
            int emptyHeight = 29, axisHeight = compact ? 9 : 13, overviewGap = overview ? (compact ? 8 : 13) : 0;
            int usable = Math.Max(1, Height - axisHeight - overviewGap - 6);
            int bandHeight = Math.Max(1, (usable - missing * emptyHeight) / Math.Max(1, count - missing));
            int top = 3;
            using (Font heading = Theme.Font(8.3f, true))
            using (Font tickFont = Theme.Font(7.5f))
            {
                for (int i = 0; i < count; i++)
                {
                    Channel channel = channels[i];
                    bool noData = IsMissing(channel, data);
                    int height = noData ? emptyHeight : bandHeight;
                    Band band = new Band {
                        Plot = new Rectangle(49, top + (compact ? 12 : 16), Math.Max(1, Width - 63), Math.Max(1, height - (compact ? 16 : 21))),
                        Start = channel == Channel.TimeDelta ? 0 : session.Start,
                        End = channel == Channel.TimeDelta ? data.Length : session.End,
                        Channel = channel, Missing = noData
                    };
                    double step = data.Step;
                    int first = Math.Max(0, (int)Math.Floor(band.Start / step));
                    int last = Math.Min(data.Points.Length - 1, (int)Math.Ceiling(band.End / step));
                    Theme.TextAt(g, Title(channel, data), heading, Theme.Text, band.Plot.Left, top);
                    if (noData)
                    {
                        string hint = channel == Channel.LineDifference ? Ui.T("Требуется совмещённая схема", "Needs an aligned track map") :
                            data.A.IsRally ? Ui.T("Из лога NGP", "From an NGP log") : data.RecordedLap != null ?
                            Ui.T("Канал отсутствует в записи", "Channel missing from the recording") : Ui.T("Из записи .ibt", "From an .ibt recording");
                        Theme.TextAt(g, hint, tickFont, Theme.Muted, band.Plot.Right - g.MeasureString(hint, tickFont).Width, top + 1);
                        using (Pen divider = new Pen(Theme.Grid)) g.DrawLine(divider, band.Plot.Left, top + height - 5, band.Plot.Right, top + height - 5);
                    }
                    else
                    {
                        double tick = SetScale(ref band, first, last);
                        DrawBand(g, band, tick, first, last, tickFont);
                        if (overview || i == lastAvailable)
                            DrawDistance(g, band, tickFont, overview && i == 0 ? 1 : 3);
                    }
                    bands[i] = band;
                    top += height;
                    if (i == lastAvailable) top += axisHeight;
                    if (overview && i == 0) top += overviewGap;
                }
            }
        }

        private static bool IsMissing(Channel channel, Comparison data)
        {
            if (channel == Channel.LineDifference) return data.Mixed && data.DetailedMap == null;
            if (channel == Channel.TimeDelta) return false;
            Signal signal = (Signal)channel;
            return !data.A.Has(signal) && (data.B == null || !data.B.Has(signal));
        }

        private double SetScale(ref Band band, int first, int last)
        {
            if (band.Channel == Channel.Brake || band.Channel == Channel.Throttle || band.Channel == Channel.Handbrake) { band.Min = 0; band.Max = 100; return 25; }
            bool zero = band.Channel == Channel.LineDifference || band.Channel == Channel.TimeDelta || band.Channel == Channel.Steering;
            double low = zero ? 0 : double.PositiveInfinity, high = zero ? 0 : double.NegativeInfinity;
            for (int i = first; i <= last; i++)
            {
                PairPoint point = session.Data.Points[i];
                double a = Value(point, band.Channel, true), b = Value(point, band.Channel, false);
                if (!double.IsNaN(a)) { low = Math.Min(low, a); high = Math.Max(high, a); }
                if (!double.IsNaN(b)) { low = Math.Min(low, b); high = Math.Max(high, b); }
            }
            if (double.IsInfinity(low)) { low = 0; high = 1; }
            double minimumTick;
            switch (band.Channel)
            {
                case Channel.Speed: minimumTick = 5; break;
                case Channel.Rpm: minimumTick = 200; break;
                case Channel.TimeDelta: minimumTick = .1; break;
                case Channel.LineDifference: minimumTick = .5; break;
                case Channel.Steering: minimumTick = 2; break;
                default: minimumTick = 1; break;
            }
            double tick = Theme.NiceStep(Math.Max(minimumTick, (high - low) / Math.Max(2, band.Plot.Height / 15)));
            band.Min = Math.Floor(low / tick) * tick;
            band.Max = Math.Ceiling(high / tick) * tick;
            if (band.Channel == Channel.TimeDelta || band.Channel == Channel.LineDifference)
            {
                if (low < 0 && -low < tick * .23) band.Min = Math.Floor(low / minimumTick) * minimumTick;
                if (high > 0 && high < tick * .23) band.Max = Math.Ceiling(high / minimumTick) * minimumTick;
            }
            if (band.Max - band.Min < tick * .5) { band.Min -= tick; band.Max += tick; }
            if (band.Channel == Channel.Speed || band.Channel == Channel.Rpm) band.Min = Math.Max(0, band.Min);
            return tick;
        }

        private void DrawBand(Graphics g, Band band, double tick, int first, int last, Font font)
        {
            Rectangle plot = band.Plot;
            if (band.Channel == Channel.TimeDelta && session.HasSection)
                FillRange(g, band, session.Start, session.End, 47);
            using (Pen grid = new Pen(Theme.Grid) { DashPattern = new[] { 3f, 3f } })
            using (Pen axis = new Pen(Theme.TrackEdge))
            {
                double scaleStart = Math.Ceiling(band.Min / tick - .0001) * tick;
                for (double level = scaleStart; level <= band.Max + tick * .001; level += tick)
                {
                    float y = band.Y(level);
                    g.DrawLine(grid, plot.Left, y, plot.Right, y);
                    if (plot.Height < 35 && Math.Abs(level - scaleStart) > tick * .001 && level + tick <= band.Max + tick * .001) continue;
                    string label = band.Channel == Channel.Gear ? Values.Gear(level) : Values.Number(level, tick < 1 ? 1 : 0);
                    Theme.TextAt(g, label, font, Theme.Muted, plot.Left - g.MeasureString(label, font).Width - 4, y - 6);
                }
                g.DrawLine(axis, plot.Left, plot.Top, plot.Left, plot.Bottom);
                g.DrawLine(axis, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
            }
            GraphicsState state = g.Save();
            g.SetClip(new Rectangle(plot.Left, plot.Top - 1, plot.Width + 1, plot.Height + 3), CombineMode.Intersect);
            DrawTrace(g, band, first, last, true);
            if (session.Data.HasReference) DrawTrace(g, band, first, last, false);
            g.Restore(state);
        }

        private void DrawTrace(Graphics g, Band band, int first, int last, bool isA)
        {
            PairPoint[] points = session.Data.Points;
            bool gear = band.Channel == Channel.Gear;
            List<PointF> path = new List<PointF>();
            using (Pen pen = Theme.TrackPen(isA ? Theme.Red : Theme.Blue, 1.45f))
            {
                for (int i = first; i <= last; i++)
                {
                    double value = Value(points[i], band.Channel, isA);
                    if (double.IsNaN(value))
                    {
                        if (path.Count > 1) g.DrawLines(pen, path.ToArray());
                        path.Clear();
                        continue;
                    }
                    float x = band.X(points[i].Distance);
                    if (gear && path.Count > 0) path.Add(new PointF(x, path[path.Count - 1].Y));
                    path.Add(new PointF(x, band.Y(value)));
                }
                if (path.Count > 1) g.DrawLines(pen, path.ToArray());
            }
        }

        private static void DrawDistance(Graphics g, Band band, Font font, int padding)
        {
            double step = Theme.NiceStep((band.End - band.Start) / Math.Max(2, band.Plot.Width / 93));
            for (double s = Math.Ceiling(band.Start / step) * step; s <= band.End + .0001; s += step)
            {
                string text = s >= 1000 && step >= 100 ? (s / 1000).ToString("0.##", Ui.Culture) + Ui.T(" км", " km")
                    : Values.Number(s, 0) + Ui.T(" м", " m");
                float width = g.MeasureString(text, font).Width;
                float x = Math.Min(band.Plot.Right - width, band.X(s) - width / 2);
                Theme.TextAt(g, text, font, Theme.Muted, x, band.Plot.Bottom + padding);
            }
        }

        protected override Rectangle CursorBounds()
        {
            Rectangle dirty = Rectangle.Empty;
            if (session.Data == null) return dirty;
            foreach (Band band in bands)
            {
                if (band.Missing || band.End <= band.Start) continue;
                if (session.Cursor >= band.Start && session.Cursor <= band.End)
                {
                    int x = (int)band.X(session.Cursor);
                    Rectangle readout = ReadoutBox(band, x);
                    Rectangle marker = Rectangle.FromLTRB(x - 5, band.Plot.Top - 2, x + 6, band.Plot.Bottom + 6);
                    Rectangle area = Rectangle.Union(marker, readout);
                    dirty = dirty.IsEmpty ? area : Rectangle.Union(dirty, area);
                }
                if (session.HasPreview && session.PreviewEnd >= band.Start && session.PreviewStart <= band.End)
                {
                    int a = (int)band.X(Math.Max(session.PreviewStart, band.Start));
                    int b = (int)Math.Ceiling(band.X(Math.Min(session.PreviewEnd, band.End))) + 1;
                    Rectangle area = Rectangle.FromLTRB(a, band.Plot.Top, b, band.Plot.Bottom + 1);
                    dirty = dirty.IsEmpty ? area : Rectangle.Union(dirty, area);
                }
            }
            return dirty;
        }

        protected override void RenderOverlay(Graphics g)
        {
            if (session.Data == null) return;
            PairPoint point = session.CursorPoint;
            using (Pen line = new Pen(Color.FromArgb(session.Pinned ? 219 : 163, Theme.Text), 1))
            using (SolidBrush red = new SolidBrush(Theme.Red))
            using (SolidBrush blue = new SolidBrush(Theme.Blue))
            using (SolidBrush background = new SolidBrush(Color.FromArgb(238, Theme.Raised)))
            {
                foreach (Band band in bands)
                {
                    if (band.Missing || band.End <= band.Start) continue;
                    if (session.HasPreview) FillRange(g, band, session.PreviewStart, session.PreviewEnd, 88);
                    if (session.Cursor < band.Start || session.Cursor > band.End) continue;
                    float x = band.X(session.Cursor);
                    g.DrawLine(line, x, band.Plot.Top, x, band.Plot.Bottom);
                    double a = Value(point, band.Channel, true), b = Value(point, band.Channel, false);
                    DrawDot(g, band, x, a, red);
                    if (session.Data.HasReference) DrawDot(g, band, x, b, blue);
                    if (band.Plot.Height >= 32 && !session.HasPreview)
                    {
                        Rectangle box = ReadoutBox(band, (int)x);
                        using (GraphicsPath chip = Chrome.Rounded(box, 5)) g.FillPath(background, chip);
                        DrawReadout(g, box.X + 4, box.Y + 2, a, band.Channel, red);
                        if (session.Data.HasReference) DrawReadout(g, box.X + 54, box.Y + 2, b, band.Channel, blue);
                    }
                }
            }
        }

        private static void FillRange(Graphics g, Band band, double from, double to, int opacity)
        {
            float x = band.X(Math.Max(from, band.Start)), stop = band.X(Math.Min(to, band.End));
            if (stop <= x) return;
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(opacity, Theme.Blue)))
                g.FillRectangle(fill, x, band.Plot.Top, stop - x, band.Plot.Height);
        }

        private Rectangle ReadoutBox(Band band, int x)
        {
            int width = session.Data.HasReference ? 108 : 58;
            int left = x + width + 7 > band.Plot.Right ? Math.Max(band.Plot.Left, x - width - 7) : x + 7;
            return new Rectangle(left, band.Plot.Top + 3, width, 16);
        }

        private void DrawReadout(Graphics g, int x, int y, double value, Channel channel, Brush color)
        {
            int decimals = channel == Channel.TimeDelta || channel == Channel.LineDifference ? 2 : channel == Channel.Speed ? 1 : 0;
            g.FillRectangle(color, x, y + 4, 5, 5);
            string reading = channel == Channel.Gear ? Values.Gear(value) : Values.Number(value, decimals);
            Theme.TextAt(g, reading, readoutFont, Theme.Text, x + 6, y - 1);
        }

        private static void DrawDot(Graphics g, Band band, float x, double value, Brush brush)
        {
            if (double.IsNaN(value)) return;
            float y = band.Y(value);
            if (y >= band.Plot.Top - 1 && y <= band.Plot.Bottom + 1) g.FillEllipse(brush, x - 3, y - 3, 6, 6);
        }

        private double Value(PairPoint point, Channel channel, bool isA)
        {
            if (!isA && !session.Data.HasReference) return double.NaN;
            Sample sample = isA ? point.A : point.B;
            if (channel == Channel.LineDifference) return isA ? point.Offset : double.IsNaN(point.Offset) ? double.NaN : 0;
            if (channel == Channel.TimeDelta) return isA ? point.Gap : double.IsNaN(point.Gap) ? double.NaN : 0;
            Lap lap = isA ? session.Data.A : session.Data.B;
            double value = lap.SignalAt(sample, (Signal)channel, isA ? point.SpeedA : point.SpeedB);
            if (channel == Channel.Throttle || channel == Channel.Brake || channel == Channel.Handbrake || (lap.IsRally && channel == Channel.Steering)) value *= 100;
            return value;
        }

        private static string Title(Channel channel, Comparison data)
        {
            bool rally = data.A.IsRally;
            switch (channel)
            {
                case Channel.Speed: return data.Mixed ? Ui.T("Скорость, км/ч · призрак: оценка", "Speed, km/h · ghost estimated") :
                    data.A.FromIbt ? Ui.T("Скорость, км/ч", "Speed, km/h") : Ui.T("Скорость, км/ч · оценка", "Speed, km/h · estimated");
                case Channel.Throttle: return Ui.T("Газ, %", "Throttle, %");
                case Channel.Brake: return Ui.T("Тормоз, %", "Brake, %");
                case Channel.Gear: return Ui.T("Передача", "Gear");
                case Channel.Rpm: return Ui.T("Обороты двигателя, об/мин", "Engine speed, RPM");
                case Channel.Steering: return rally ? Ui.T("Руль, %", "Steering, %") : Ui.T("Угол руля, °", "Steering wheel angle, °");
                case Channel.Handbrake: return Ui.T("Ручник, %", "Handbrake, %");
                case Channel.LineDifference: return data.Mixed ? Ui.T("Расхождение A − B, м · оценка", "Line difference A − B, m · estimated") :
                    Ui.T("Расхождение A − B, м", "Line difference A − B, m");
                default: return rally ? Ui.T("Дельта A − B, с · оценка", "Time delta A − B, s · estimated") : Ui.T("Дельта A − B за круг, с", "Full lap delta A − B, s");
            }
        }

        private bool FindBand(Point point, out Band result)
        {
            foreach (Band band in bands)
                if (!band.Missing && point.Y >= band.Plot.Top && point.Y <= band.Plot.Bottom + 4 &&
                    point.X >= band.Plot.Left && point.X <= band.Plot.Right)
                {
                    result = band;
                    return true;
                }
            result = default(Band);
            return false;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Band band;
            if (session.Data == null || !FindBand(e.Location, out band)) return;
            double station = band.Station(e.X);
            double width = session.End - session.Start;
            double fraction = Values.Clamp((station - session.Start) / width, 0, 1);
            if (station < session.Start || station > session.End) fraction = .5;
            width = Values.Clamp(width * Math.Pow(.76, e.Delta / 120.0), Math.Min(30, session.Data.Length), session.Data.Length);
            session.Window(station - width * fraction, station + width * (1 - fraction), true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (session.Data == null || e.Button != MouseButtons.Left || !FindBand(e.Location, out selectionBand)) return;
            Focus();
            selecting = true;
            selectionStart = e.X;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (session.Data == null) return;
            if (selecting)
            {
                if (Math.Abs(e.X - selectionStart) > 7)
                    session.Preview(selectionBand.Station(Math.Min(selectionStart, e.X)), selectionBand.Station(Math.Max(selectionStart, e.X)));
                else session.ClearPreview();
            }
            else
            {
                Band band;
                if (FindBand(e.Location, out band)) session.Hover(band.Station(e.X));
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!selecting || e.Button != MouseButtons.Left) return;
            selecting = false;
            Capture = false;
            if (Math.Abs(e.X - selectionStart) > 7)
                session.Window(selectionBand.Station(Math.Min(selectionStart, e.X)), selectionBand.Station(Math.Max(selectionStart, e.X)), true);
            else
            {
                session.ClearPreview();
                session.Point(selectionBand.Station(e.X), true);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && selecting)
            {
                selecting = false;
                session.ClearPreview();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) readoutFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
