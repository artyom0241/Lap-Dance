using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Collections.Generic;

namespace LapDance
{
    internal sealed class TrackMap
    {
        private const string Code = "navarra\\speedlong";
        private static readonly Lazy<TrackMap> Navarra = new Lazy<TrackMap>(LoadNavarra);
        private readonly PointF[] axis;
        private readonly PointF[] normals;
        private readonly double length;
        internal readonly TrackSurface Surface;
        internal readonly TrackDiagram Diagram;
        internal readonly string Title;

        internal TrackMap(double length, PointF[] axis, PointF[] normals, TrackSurface surface, TrackDiagram diagram, string title)
        {
            this.length = length;
            this.axis = axis;
            this.normals = normals;
            Surface = surface;
            Diagram = diagram;
            Title = title;
        }

        internal static TrackMap ForLap(Lap lap)
        {
            if (lap.HasWorld && !lap.FromIbt) return null;
            TrackMap source = CalibratedNavarra(lap) ?? OfficialTrackMaps.ForLap(lap);
            return lap.FromIbt && source != null ? source.AlignWithRecording(lap) : source;
        }

        internal static TrackMap ForMixedPair(Lap ghost, Lap recording)
        {
            TrackMap source = ForLap(ghost);
            return (source == null ? null : source.AlignWithRecording(recording)) ?? ForLap(recording);
        }

        private static TrackMap CalibratedNavarra(Lap lap)
        {
            // Match the sector grid as well as the layout name. A future rescan
            // can otherwise silently reuse a map aligned to an older layout.
            if (!string.Equals(lap.Track.Replace('/', '\\'), Code, StringComparison.OrdinalIgnoreCase))
                return null;
            double[] sectorEnds = { 1049.0703125, 2209.35009765625, 2858.373046875, 3887.38671875 };
            if (lap.FromIbt) return Math.Abs(lap.Length - sectorEnds[3]) <= .75 ? Navarra.Value : null;
            if (lap.Sectors.Length != sectorEnds.Length) return null;
            for (int i = 0; i < sectorEnds.Length; i++)
                if (Math.Abs(lap.Sectors[i].End - sectorEnds[i]) > 0.75) return null;
            return Navarra.Value;
        }

        private TrackMap AlignWithRecording(Lap lap)
        {
            int count = axis.Length;
            bool closed = OfficialTrackMaps.IsClosed(lap.Track);
            int unique = closed ? count - 1 : count;
            var measured = new PointF[count];
            double sx = 0, sy = 0, dx = 0, dy = 0;
            for (int i = 0; i < count; i++)
            {
                measured[i] = Comparison.World(lap.At(lap.Length * i / (count - 1)));
                if (i == unique) continue;
                sx += axis[i].X; sy += axis[i].Y;
                dx += measured[i].X; dy += measured[i].Y;
            }
            sx /= unique; sy /= unique; dx /= unique; dy /= unique;
            double dot = 0, cross = 0, area = 0;
            for (int i = 0; i < unique; i++)
            {
                double x = axis[i].X - sx, y = axis[i].Y - sy;
                double u = measured[i].X - dx, v = measured[i].Y - dy;
                dot += x * u + y * v;
                cross += x * v - y * u;
                area += x * x + y * y;
            }
            if (area <= 0) return null;
            double a = dot / area, b = cross / area;
            double scale = Math.Sqrt(a * a + b * b);
            if (!(scale >= .85 && scale <= 1.15)) return null;
            Func<PointF, PointF> transform = point => new PointF(
                (float)(dx + a * (point.X - sx) - b * (point.Y - sy)),
                (float)(dy + b * (point.X - sx) + a * (point.Y - sy)));

            var delta = new PointF[unique];
            double error = 0;
            for (int i = 0; i < unique; i++)
            {
                PointF point = transform(axis[i]);
                float x = measured[i].X - point.X, y = measured[i].Y - point.Y;
                delta[i] = new PointF(x, y);
                error += (double)x * x + (double)y * y;
            }
            // Leave the recorded paths in GPS space. Register the schematic only when it resembles the complete route.
            if (!(Math.Sqrt(error / unique) <= Math.Min(50, Math.Max(14, lap.Length * .012)))) return null;

            var alignedAxis = new PointF[count];
            var left = new PointF[count];
            var right = new PointF[count];
            var alignedNormals = new PointF[count];
            var correction = new PointF[count];
            int radius = Math.Max(1, (int)Math.Round(55 * (count - 1) / lap.Length));
            for (int i = 0; i < count; i++)
            {
                double x = 0, y = 0, weights = 0;
                for (int offset = -radius; offset <= radius; offset++)
                {
                    int index = closed ? (i + offset + unique) % unique : Math.Max(0, Math.Min(unique - 1, i + offset));
                    int weight = radius + 1 - Math.Abs(offset);
                    x += delta[index].X * weight; y += delta[index].Y * weight; weights += weight;
                }
                correction[i] = new PointF((float)(.88 * x / weights), (float)(.88 * y / weights));
                alignedAxis[i] = Add(transform(axis[i]), correction[i]);
                left[i] = Add(transform(Surface.Left[i]), correction[i]);
                right[i] = Add(transform(Surface.Right[i]), correction[i]);
                PointF normal = normals[i];
                alignedNormals[i] = new PointF((float)((a * normal.X - b * normal.Y) / scale),
                    (float)((b * normal.X + a * normal.Y) / scale));
            }
            TrackDiagram diagram = null;
            if (Diagram != null)
            {
                var labels = new PointF[Diagram.TurnLabels.Length];
                for (int i = 0; i < labels.Length; i++)
                {
                    PointF anchor = Diagram.TurnLabels[i];
                    int nearest = 0;
                    double closest = double.PositiveInfinity;
                    for (int j = 0; j < unique; j++)
                    {
                        double x = anchor.X - axis[j].X, y = anchor.Y - axis[j].Y;
                        double distance = x * x + y * y;
                        if (distance < closest) { closest = distance; nearest = j; }
                    }
                    labels[i] = Add(transform(anchor), correction[nearest]);
                }
                diagram = new TrackDiagram(labels);
            }
            return new TrackMap(lap.Length, alignedAxis, alignedNormals, TrackSurface.FromEdges(left, right), diagram, Title);
        }

        private static PointF Add(PointF a, PointF b) { return new PointF(a.X + b.X, a.Y + b.Y); }

        internal void At(double distance, out PointF center, out PointF left)
        {
            AtFraction(distance / length, out center, out left);
        }

        internal void AtFraction(double fraction, out PointF center, out PointF left)
        {
            double index = Values.Clamp(fraction, 0, 1) * (axis.Length - 1);
            int a = (int)Math.Floor(index), b = Math.Min(a + 1, axis.Length - 1);
            float t = (float)(index - a);
            center = Interpolate(axis[a], axis[b], t);
            PointF normal = Interpolate(normals[a], normals[b], t);
            float norm = (float)Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y);
            left = new PointF(normal.X / norm, normal.Y / norm);
        }

        private static PointF Interpolate(PointF a, PointF b, float t)
        {
            return new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }

        private static TrackMap LoadNavarra()
        {
            Assembly assembly = typeof(TrackMap).Assembly;
            using (Stream geometry = assembly.GetManifestResourceStream("LapDance.Navarra.Axis"))
            using (Stream edges = assembly.GetManifestResourceStream("LapDance.Navarra.Surface"))
            using (Stream diagram = assembly.GetManifestResourceStream("LapDance.Navarra.Diagram"))
            {
                if (geometry == null) return null;
                using (BinaryReader file = new BinaryReader(geometry))
                {
                    if (file.ReadUInt32() != 0x3152564e) return null; // NVR1
                    double length = file.ReadDouble();
                    int count = file.ReadInt32();
                    if (count < 2 || count > 12000 || geometry.Length != 32L + count * 16L || length <= 0)
                        return null;
                    geometry.Position = 32;
                    PointF[] axis = new PointF[count], normals = new PointF[count];
                    for (int i = 0; i < count; i++)
                    {
                        axis[i] = new PointF(file.ReadSingle(), file.ReadSingle());
                        normals[i] = new PointF(file.ReadSingle(), file.ReadSingle());
                    }
                    TrackSurface surface = edges == null ? null : TrackSurface.Read(edges, axis, normals);
                    TrackDiagram layout = surface == null ? null : TrackDiagram.Read(diagram, axis);
                    return surface == null ? null : new TrackMap(length, axis, normals, surface, layout, "Navarra Speed Circuit");
                }
            }
        }
    }

    internal sealed class TrackSurface
    {
        internal PointF[] Asphalt, Left, Right;
        internal KerbStrip[] Kerbs;

        internal static TrackSurface FromEdges(PointF[] left, PointF[] right)
        {
            return new TrackSurface { Left = left, Right = right, Asphalt = Ribbon(left, right, 0, left.Length - 1),
                Kerbs = new KerbStrip[0] };
        }

        internal PointF[] Section(double from, double to, double length)
        {
            double start = from / length * (Left.Length - 1), end = to / length * (Left.Length - 1);
            int first = (int)Math.Floor(start) + 1, last = (int)Math.Ceiling(end) - 1;
            int count = Math.Max(0, last - first + 1) + 2;
            PointF[] ribbon = new PointF[count * 2];
            ribbon[0] = EdgeAt(Left, start);
            ribbon[count * 2 - 1] = EdgeAt(Right, start);
            for (int i = 1; i < count - 1; i++)
            {
                ribbon[i] = Left[first + i - 1];
                ribbon[count * 2 - 1 - i] = Right[first + i - 1];
            }
            ribbon[count - 1] = EdgeAt(Left, end);
            ribbon[count] = EdgeAt(Right, end);
            return ribbon;
        }

        private static PointF EdgeAt(PointF[] edge, double index)
        {
            int first = (int)index;
            PointF a = edge[first], b = edge[Math.Min(first + 1, edge.Length - 1)];
            float part = (float)(index - first);
            return new PointF(a.X + (b.X - a.X) * part, a.Y + (b.Y - a.Y) * part);
        }

        internal static TrackSurface Read(Stream edges, PointF[] axis, PointF[] normal)
        {
            using (BinaryReader file = new BinaryReader(edges))
            {
                if (file.ReadUInt32() != 0x3153564e || file.ReadInt32() != axis.Length) return null; // NVS1
                int count = axis.Length;
                if (edges.Length < 12L + count * 8L) return null;
                float[] leftOffset = new float[count], rightOffset = new float[count];
                TrackSurface result = new TrackSurface { Left = new PointF[count], Right = new PointF[count] };
                for (int i = 0; i < count; i++)
                {
                    leftOffset[i] = file.ReadSingle();
                    rightOffset[i] = -file.ReadSingle();
                    float width = leftOffset[i] - rightOffset[i];
                    if (!(Math.Abs(leftOffset[i]) <= 20 && Math.Abs(rightOffset[i]) <= 20 && width >= 5 && width <= 30)) return null;
                    result.Left[i] = Shift(axis[i], normal[i], leftOffset[i]);
                    result.Right[i] = Shift(axis[i], normal[i], rightOffset[i]);
                }
                result.Asphalt = Ribbon(result.Left, result.Right, 0, count - 1);
                int strips = file.ReadInt32();
                if (strips < 0 || strips > 300 || edges.Position + strips * 16L != edges.Length) return null;
                result.Kerbs = new KerbStrip[strips];
                for (int i = 0; i < strips; i++)
                {
                    int side = file.ReadInt32(), start = file.ReadInt32(), end = file.ReadInt32();
                    float width = file.ReadSingle();
                    if ((side != -1 && side != 1) || start < 0 || end >= count || start >= end || !(width > 0 && width < 4)) return null;
                    PointF[] inner = side == 1 ? result.Left : result.Right;
                    PointF[] outer = new PointF[count];
                    for (int j = start; j <= end; j++) outer[j] = Shift(inner[j], normal[j], side * width);
                    List<PointF[]> stripes = new List<PointF[]>();
                    for (int j = start; j < end; j += 2) stripes.Add(Ribbon(inner, outer, j, j + 1));
                    result.Kerbs[i] = new KerbStrip { Outline = Ribbon(inner, outer, start, end), Stripes = stripes.ToArray() };
                }
                return result;
            }
        }

        private static PointF Shift(PointF point, PointF normal, float distance)
        {
            return new PointF(point.X + normal.X * distance, point.Y + normal.Y * distance);
        }

        private static PointF[] Ribbon(PointF[] left, PointF[] right, int start, int end)
        {
            int length = end - start + 1;
            PointF[] ribbon = new PointF[length * 2];
            for (int i = 0; i < length; i++)
            {
                ribbon[i] = left[start + i];
                ribbon[length + i] = right[end - i];
            }
            return ribbon;
        }
    }

    internal sealed class KerbStrip
    {
        internal PointF[] Outline;
        internal PointF[][] Stripes;
    }
}
