using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Collections.Generic;

namespace LapDance
{
    internal sealed class NavarraMap
    {
        private const string Code = "navarra\\speedlong";
        private static readonly Lazy<NavarraMap> Shared = new Lazy<NavarraMap>(Load);
        private readonly PointF[] axis;
        private readonly PointF[] normals;
        private readonly double length;
        internal readonly RectangleF Coverage;
        internal readonly Bitmap Photo;
        internal readonly TrackSurface Surface;
        internal readonly TrackDiagram Diagram;

        private NavarraMap(double length, RectangleF coverage, PointF[] axis, PointF[] normals, Bitmap photo, TrackSurface surface, TrackDiagram diagram)
        {
            this.length = length;
            Coverage = coverage;
            this.axis = axis;
            this.normals = normals;
            Photo = photo;
            Surface = surface;
            Diagram = diagram;
        }

        internal static NavarraMap ForLap(Lap lap)
        {
            // Match the sector grid as well as the layout name. A future rescan
            // can otherwise silently reuse a map aligned to an older layout.
            if (!string.Equals(lap.Track.Replace('/', '\\'), Code, StringComparison.OrdinalIgnoreCase) || lap.Sectors.Length != 4)
                return null;
            double[] sectorEnds = { 1049.0703125, 2209.35009765625, 2858.373046875, 3887.38671875 };
            for (int i = 0; i < sectorEnds.Length; i++)
                if (Math.Abs(lap.Sectors[i].End - sectorEnds[i]) > 0.75) return null;
            return Shared.Value;
        }

        internal void At(double distance, out PointF center, out PointF left)
        {
            double index = Values.Clamp(distance / length, 0, 1) * (axis.Length - 1);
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

        private static NavarraMap Load()
        {
            Assembly assembly = typeof(NavarraMap).Assembly;
            using (Stream geometry = assembly.GetManifestResourceStream("LapDance.Navarra.Axis"))
            using (Stream aerial = assembly.GetManifestResourceStream("LapDance.Navarra.Photo"))
            using (Stream edges = assembly.GetManifestResourceStream("LapDance.Navarra.Surface"))
            using (Stream diagram = assembly.GetManifestResourceStream("LapDance.Navarra.Diagram"))
            {
                if (geometry == null || aerial == null) return null;
                using (BinaryReader file = new BinaryReader(geometry))
                {
                    if (file.ReadUInt32() != 0x3152564e) return null; // NVR1
                    double length = file.ReadDouble();
                    int count = file.ReadInt32();
                    RectangleF coverage = new RectangleF(file.ReadSingle(), file.ReadSingle(), file.ReadSingle(), file.ReadSingle());
                    if (count < 2 || count > 12000 || geometry.Length != 32L + count * 16L || length <= 0 || coverage.Width <= 0 || coverage.Height <= 0)
                        return null;
                    PointF[] axis = new PointF[count], normals = new PointF[count];
                    for (int i = 0; i < count; i++)
                    {
                        axis[i] = new PointF(file.ReadSingle(), file.ReadSingle());
                        normals[i] = new PointF(file.ReadSingle(), file.ReadSingle());
                    }
                    TrackSurface surface = edges == null ? null : TrackSurface.Read(edges, axis, normals);
                    TrackDiagram layout = TrackDiagram.Read(diagram, count);
                    using (Bitmap image = new Bitmap(aerial))
                        return new NavarraMap(length, coverage, axis, normals, new Bitmap(image), surface, layout);
                }
            }
        }
    }

    internal sealed class TrackSurface
    {
        internal PointF[] Asphalt, Left, Right;
        internal KerbStrip[] Kerbs;

        internal static TrackSurface Centered(PointF[] axis, PointF[] normals, float width)
        {
            int count = axis.Length;
            TrackSurface surface = new TrackSurface { Left = new PointF[count], Right = new PointF[count], Kerbs = new KerbStrip[0] };
            for (int i = 0; i < count; i++)
            {
                surface.Left[i] = Shift(axis[i], normals[i], width / 2);
                surface.Right[i] = Shift(axis[i], normals[i], -width / 2);
            }
            surface.Asphalt = Ribbon(surface.Left, surface.Right, 0, count - 1);
            return surface;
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
