using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;

namespace LapDance
{
    internal static class OfficialTrackMaps
    {
        private const int HeadingSamples = 96;
        private static readonly Lazy<Dictionary<int, string>> PathsById = new Lazy<Dictionary<int, string>>(ReadPaths);

        internal static string PathForId(int id)
        {
            string path;
            return id > 0 && PathsById.Value.TryGetValue(id, out path) ? path : null;
        }

        internal static bool IsClosed(string key)
        {
            using (Stream package = OpenPackage())
            {
                if (package == null) return true;
                using (var archive = new ZipArchive(package, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry entry = archive.GetEntry(key + ".map");
                    if (entry == null || entry.Length < 16) return true;
                    using (var reader = new BinaryReader(entry.Open()))
                    {
                        if (reader.ReadUInt32() != 0x314d5249) return true;
                        reader.ReadInt32();
                        reader.ReadInt32();
                        return (reader.ReadInt32() & 1) != 0;
                    }
                }
            }
        }

        private static Stream OpenPackage()
        {
            return typeof(OfficialTrackMaps).Assembly.GetManifestResourceStream("LapDance.IRacing.TrackMaps");
        }

        private static Dictionary<int, string> ReadPaths()
        {
            var paths = new Dictionary<int, string>();
            using (Stream source = typeof(OfficialTrackMaps).Assembly.GetManifestResourceStream("LapDance.IRacing.TrackIndex"))
            {
                if (source == null) return paths;
                using (var reader = new StreamReader(source, Encoding.UTF8))
                {
                    SourceIndex index = new JavaScriptSerializer().Deserialize<SourceIndex>(reader.ReadToEnd());
                    foreach (SourceGroup group in index.tracks)
                        foreach (SourceLayout layout in group.configurations)
                        {
                            string key = TrackElevation.TrackKey(layout.track_dirpath);
                            if (key != null) paths[layout.track_id] = key;
                        }
                }
            }
            return paths;
        }

        public sealed class SourceIndex { public SourceGroup[] tracks { get; set; } }
        public sealed class SourceGroup { public SourceLayout[] configurations { get; set; } }
        public sealed class SourceLayout { public int track_id { get; set; } public string track_dirpath { get; set; } }

        internal static TrackMap ForLap(Lap lap)
        {
            string key = lap.Track.Replace('\\', '/').Trim('/').ToLowerInvariant() + ".map";
            using (Stream package = OpenPackage())
            {
                if (package == null) return null;
                using (var archive = new ZipArchive(package, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry entry = archive.GetEntry(key);
                    if (entry == null || entry.Length > 128 * 1024) return null;
                    using (var reader = new BinaryReader(entry.Open(), Encoding.UTF8))
                    {
                        if (reader.ReadUInt32() != 0x314d5249) return null; // IRM1
                        int count = reader.ReadInt32(), labels = reader.ReadInt32(), flags = reader.ReadInt32();
                        float length = reader.ReadSingle(), phase = reader.ReadSingle();
                        int titleLength = reader.ReadInt32();
                        if (count < 3 || count > 8000 || labels < 0 || labels > 200 || (flags & ~1) != 0 ||
                            !(length == 0 || length > 0 && Math.Abs(lap.Length / length - 1) <= .14) || !(phase >= -1 && phase < 1) ||
                            titleLength < 0 || titleLength > 512 || entry.Length != 28 + titleLength + count * 12 + labels * 8)
                            return null;
                        string title = Encoding.UTF8.GetString(reader.ReadBytes(titleLength));
                        var route = new PointF[count];
                        var radii = new float[count];
                        var turns = new PointF[labels];
                        for (int i = 0; i < count; i++)
                        {
                            route[i] = new PointF(reader.ReadSingle(), reader.ReadSingle());
                            radii[i] = reader.ReadSingle();
                            if (!(Math.Abs(route[i].X) <= 10000 && Math.Abs(route[i].Y) <= 10000 && radii[i] > 0 && radii[i] < 300))
                                return null;
                        }
                        for (int i = 0; i < labels; i++) turns[i] = new PointF(reader.ReadSingle(), reader.ReadSingle());
                        return Build(lap, title, route, radii, turns, phase, (flags & 1) != 0);
                    }
                }
            }
        }

        private static TrackMap Build(Lap lap, string title, PointF[] route, float[] radii, PointF[] labels, double phase, bool closed)
        {
            double[] measured = new double[HeadingSamples];
            for (int i = 0; i < measured.Length; i++)
            {
                double station = lap.Length * (i + .5) / measured.Length;
                double before = Math.Max(0, station - 6), after = Math.Min(lap.Length, station + 6);
                Sample first = lap.At(before), last = lap.At(after);
                measured[i] = lap.FromIbt ? Math.Atan2(last.Y - first.Y, last.X - first.X) :
                    -lap.At(station).Yaw + Math.Atan((last.Lateral - first.Lateral) / (after - before));
            }

            double span = 0;
            for (int i = 1; i < route.Length; i++) span += Distance(route[i - 1], route[i]);
            if (closed) span += Distance(route[route.Length - 1], route[0]);
            if (span <= 0) return null;
            double scale = lap.Length / span;
            double start;
            int direction;
            if (!Match(route, measured, phase, closed, out start, out direction))
                return null;

            int segments = Math.Max(48, Math.Min(7000, (int)Math.Ceiling(lap.Length / 2)));
            PointF[] axis = new PointF[segments + 1], normals = new PointF[segments + 1];
            PointF[] left = new PointF[segments + 1], right = new PointF[segments + 1];
            double halfWindow = Math.Max(.75 / route.Length, 2.5 / lap.Length);
            for (int i = 0; i <= segments; i++)
            {
                double position = start + direction * i / (double)segments;
                PointF point = At(route, closed, position);
                PointF before = At(route, closed, position - direction * halfWindow);
                PointF after = At(route, closed, position + direction * halfWindow);
                double norm = Distance(before, after);
                if (norm < .001) return null;
                PointF normal = new PointF((float)((after.Y - before.Y) / norm), (float)((before.X - after.X) / norm));
                axis[i] = Scale(point, scale);
                normals[i] = normal;
                double radius = RadiusAt(radii, closed, position) * scale;
                left[i] = Offset(axis[i], normal, radius);
                right[i] = Offset(axis[i], normal, -radius);
            }

            for (int i = 0; i < labels.Length; i++) labels[i] = Scale(labels[i], scale);
            return new TrackMap(lap.Length, axis, normals, TrackSurface.FromEdges(left, right), new TrackDiagram(labels), title);
        }

        private static bool Match(PointF[] route, double[] measured, double officialStart, bool closed,
            out double start, out int direction)
        {
            double best = double.NegativeInfinity;
            start = 0;
            direction = 1;
            int phases = officialStart < 0 && closed ? HeadingSamples : 1;
            for (int candidate = -1; candidate <= 1; candidate += 2)
                for (int i = 0; i < phases; i++)
                {
                    double phase = closed ? officialStart < 0 ? (double)i / phases : officialStart : candidate < 0 ? 1 : 0;
                    double x = 0, y = 0;
                    for (int k = 0; k < measured.Length; k++)
                    {
                        double position = phase + candidate * (k + .5) / measured.Length;
                        double window = 1.25 / route.Length;
                        PointF before = At(route, closed, position - candidate * window);
                        PointF after = At(route, closed, position + candidate * window);
                        double error = Math.Atan2(after.Y - before.Y, after.X - before.X) - measured[k];
                        x += Math.Cos(error);
                        y += Math.Sin(error);
                    }
                    double score = (x * x + y * y) / (measured.Length * measured.Length);
                    if (score > best)
                    {
                        best = score;
                        start = phase;
                        direction = candidate;
                    }
                }
            return best >= .49;
        }

        private static PointF At(PointF[] points, bool closed, double station)
        {
            double index = Index(points.Length, closed, station);
            int a = (int)index, b = Math.Min(a + 1, points.Length - 1);
            if (closed && a + 1 == points.Length) b = 0;
            float t = (float)(index - a);
            return new PointF(points[a].X + (points[b].X - points[a].X) * t, points[a].Y + (points[b].Y - points[a].Y) * t);
        }

        private static float RadiusAt(float[] radii, bool closed, double station)
        {
            double index = Index(radii.Length, closed, station);
            int a = (int)index, b = Math.Min(a + 1, radii.Length - 1);
            if (closed && a + 1 == radii.Length) b = 0;
            return radii[a] + (radii[b] - radii[a]) * (float)(index - a);
        }

        private static double Index(int count, bool closed, double station)
        {
            return closed ? Math.Min((station - Math.Floor(station)) * count, count - 1e-9) :
                Values.Clamp(station, 0, 1) * (count - 1);
        }

        private static double Distance(PointF a, PointF b)
        {
            double x = a.X - b.X, y = a.Y - b.Y;
            return Math.Sqrt(x * x + y * y);
        }

        private static PointF Scale(PointF p, double scale) { return new PointF((float)(p.X * scale), (float)(p.Y * scale)); }
        private static PointF Offset(PointF p, PointF side, double offset) { return new PointF(p.X + (float)(side.X * offset), p.Y + (float)(side.Y * offset)); }
    }
}
