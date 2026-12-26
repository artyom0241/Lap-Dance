using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace LapDance
{
    internal static class RbrReplay
    {
        private const int BlockSize = 1024, FrameSize = 32, SampleStride = 4;
        // RPL position records do not carry timestamps. This cadence is an estimate;
        // the optional RSF sidecar separately supplies the official finish time.
        private const double FramesPerSecond = 144;

        internal static Lap Read(string filename)
        {
            FileInfo info = new FileInfo(filename);
            if (info.Length < 64 || info.Length > 128 * 1024 * 1024) throw InvalidReplay();
            byte[] data = File.ReadAllBytes(filename);
            if (BitConverter.ToInt32(data, 4) != data.Length || BitConverter.ToInt32(data, 8) != 8)
                throw InvalidReplay();
            int map = BitConverter.ToInt32(data, 28);
            if (map < 0 || map > 100000) throw InvalidReplay();

            List<Sample> points = null;
            for (int pos = 36; pos <= data.Length - 12; pos += 4)
            {
                if (BitConverter.ToInt32(data, pos) != 5 || BitConverter.ToInt32(data, pos + 8) != BlockSize) continue;
                int blocks = BitConverter.ToInt32(data, pos + 4);
                if (blocks < 1 || (blocks - 1L) * (4 + BlockSize * FrameSize) + pos + 12 >= data.Length) continue;
                points = ReadFrames(data, pos + 8, blocks);
                if (points != null) break;
            }
            if (points == null || points.Count < 3 || points[points.Count - 1].Distance < 1) throw InvalidReplay();

            // Most recordings include the start countdown. Keep a short lead-in before first movement.
            int start = 0;
            while (start < points.Count - 2 && points[start].Distance < .25) start++;
            start = Math.Max(0, start - 4);
            if (start > 0) points.RemoveRange(0, start);
            double origin = points[0].Time, distance = points[0].Distance;
            for (int i = 0; i < points.Count; i++)
            {
                Sample point = points[i];
                point.Time -= origin;
                point.Distance -= distance;
                Sample before = points[Math.Max(0, i - 5)], after = points[Math.Min(i + 5, points.Count - 1)];
                // Earlier samples in this loop already have their relative clock.
                double span = after.Time - (i >= 5 ? before.Time + origin : origin);
                double travelled = after.Distance - (i >= 5 ? before.Distance + distance : distance);
                point.Speed = span > 0 ? Math.Max(0, travelled / span * 3.6) : 0;
                points[i] = point;
            }

            Dictionary<string, string> metadata = Metadata(Path.ChangeExtension(filename, ".ini"), map);
            string stage = Field(metadata, "Name"), car = Field(metadata, "CarModel");
            double official;
            double.TryParse(Field(metadata, "FinishTimeSecs"), NumberStyles.Float, CultureInfo.InvariantCulture, out official);
            return new Lap {
                FileName = info.Name, Driver = Lap.ReadText(data, 12, 16),
                Track = stage.Length != 0 ? stage : "RBR · " + map, Car = car.Length != 0 ? car : "RBR RSF",
                RallyMap = map, Format = RunFormat.Rbr, OfficialTime = official > 0 && official < 86400 ? official : 0,
                Duration = points[points.Count - 1].Time, Length = points[points.Count - 1].Distance,
                Sectors = new Sector[0], Samples = points.ToArray()
            };
        }

        private static List<Sample> ReadFrames(byte[] data, int offset, int blocks)
        {
            List<Sample> points = new List<Sample>();
            Sample previous = default(Sample);
            double distance = 0;
            int frame = 0;
            for (int block = 0; block < blocks; block++)
            {
                if (offset > data.Length - 4) return null;
                int count = BitConverter.ToInt32(data, offset);
                offset += 4;
                if (count < 1 || count > BlockSize || (block + 1 < blocks && count != BlockSize) ||
                    count * FrameSize > data.Length - offset) return null;

                for (int j = 0; j < count; j++, frame++, offset += FrameSize)
                {
                    Sample point = new Sample {
                        X = BitConverter.ToSingle(data, offset), Y = -BitConverter.ToSingle(data, offset + 4),
                        Z = BitConverter.ToSingle(data, offset + 8), Time = frame / FramesPerSecond,
                        Gas = double.NaN, Brake = double.NaN, Gear = Lap.UnknownGear
                    };
                    double norm = 0;
                    for (int k = 16; k < FrameSize; k += 4)
                    {
                        double q = BitConverter.ToSingle(data, offset + k);
                        norm += q * q;
                    }
                    if (!(norm > .95 && norm < 1.05) || !(Math.Abs(point.X) < 200000 && Math.Abs(point.Y) < 200000 && Math.Abs(point.Z) < 200000))
                        return null;
                    double move = frame == 0 ? 0 : Planar(previous, point);
                    point.Jump = move > 4;
                    if (point.Jump && points[points.Count - 1].Time < previous.Time) points.Add(previous);
                    if (!point.Jump) distance += move;
                    point.Distance = distance;
                    if (frame % SampleStride == 0 || point.Jump || (block + 1 == blocks && j + 1 == count)) points.Add(point);
                    previous = point;
                }
            }
            return points;
        }

        internal static double Planar(Sample a, Sample b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static Dictionary<string, string> Metadata(string filename, int map)
        {
            Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                FileInfo info = new FileInfo(filename);
                if (!info.Exists || info.Length > 256 * 1024) return fields;
                bool replaySection = false;
                foreach (string line in File.ReadLines(filename))
                {
                    string value = line.Trim();
                    if (value.StartsWith("[", StringComparison.Ordinal))
                        replaySection = value.Equals("[Replay]", StringComparison.OrdinalIgnoreCase);
                    int split = value.IndexOf('=');
                    if (replaySection && split > 0 && value[0] != ';')
                        fields[value.Substring(0, split).Trim()] = value.Substring(split + 1).Trim();
                }
            }
            catch (IOException) { fields.Clear(); }
            catch (UnauthorizedAccessException) { fields.Clear(); }
            int recordedMap;
            if (!int.TryParse(Field(fields, "MapID"), out recordedMap) || map != recordedMap) fields.Clear();
            return fields;
        }

        private static string Field(Dictionary<string, string> fields, string name)
        {
            string value;
            return fields.TryGetValue(name, out value) ? value : "";
        }

        private static InvalidDataException InvalidReplay()
        {
            return new InvalidDataException(Ui.T("Не удалось прочитать траекторию. Поддерживаются реплеи RSF .rpl версии 8.",
                "Couldn't read the trajectory. RSF .rpl replays in version 8 are supported."));
        }
    }

    // Stations follow the longer recorded line. Project the other run in driving order
    // so nearby hairpins and repeated sections do not get matched to the wrong branch.
    internal sealed class WorldAxis
    {
        internal readonly Lap Reference;
        private readonly Sample[] a, b;
        private readonly bool referenceIsA;

        internal WorldAxis(Lap first, Lap second)
        {
            Reference = second != null && second.Length > first.Length ? second : first;
            referenceIsA = Reference == first;
            Lap other = referenceIsA ? second : first;
            if (other == null) return;
            int cursor = 0;
            int steps = Math.Max(2, (int)Math.Ceiling(Reference.Length / 2));
            Sample[] line = new Sample[steps + 1];
            for (int i = 0; i <= steps; i++) line[i] = Reference.At(i * Reference.Length / steps);
            List<Sample> projected = new List<Sample>();
            double last = -1, reach = 0;
            bool interrupted = false;
            Sample previous = other.Samples[0];
            foreach (Sample sample in other.Samples)
            {
                double movement = RbrReplay.Planar(previous, sample);
                previous = sample;
                if (sample.Jump) { reach = Math.Min(2000, reach + movement * 1.5); interrupted = true; }
                int end = Math.Min(steps - 1, cursor + 12 + (int)Math.Ceiling(reach / 2));
                double best = double.PositiveInfinity, station = 0, lateral = 0;
                int selected = cursor;
                for (int i = Math.Max(0, cursor - 3); i <= end; i++)
                {
                    Sample left = line[i], right = line[i + 1];
                    double dx = right.X - left.X, dy = right.Y - left.Y;
                    double size = dx * dx + dy * dy;
                    if (size < .0001 || size > 64) continue;
                    double x = sample.X - left.X, y = sample.Y - left.Y;
                    double t = Values.Clamp((x * dx + y * dy) / size, 0, 1);
                    double ex = x - t * dx, ey = y - t * dy;
                    double error = ex * ex + ey * ey;
                    if (error >= best) continue;
                    best = error;
                    selected = i;
                    station = left.Distance + t * (right.Distance - left.Distance);
                    lateral = (dy * x - dx * y) / Math.Sqrt(size);
                }
                if (best >= 400) { reach = Math.Min(2000, reach + movement); interrupted = true; continue; }
                if (station <= last + .01) continue;
                cursor = selected;
                reach = 0;
                Sample point = sample;
                point.Jump = interrupted;
                interrupted = false;
                point.Distance = station;
                point.Lateral = lateral;
                projected.Add(point);
                last = station;
            }
            if (projected.Count < 2)
                throw new InvalidDataException(Ui.T("Траектории не удалось совместить. Проверь конфигурацию трассы.", "Couldn't align these trajectories. Check the track configuration."));
            if (referenceIsA) b = projected.ToArray();
            else a = projected.ToArray();
        }

        internal PairPoint At(double distance)
        {
            Sample reference = Reference.At(distance);
            Sample other = default(Sample);
            Sample[] path = referenceIsA ? b : a;
            if (path != null)
            {
                other = Lap.Interpolate(path, distance, false);
                if (distance < path[0].Distance || distance > path[path.Length - 1].Distance) other.Time = double.NaN;
            }
            Sample first = referenceIsA ? reference : other, second = referenceIsA ? other : reference;
            return new PairPoint { Distance = distance, A = first, B = second, SpeedA = first.Speed, SpeedB = second.Speed };
        }
    }
}
