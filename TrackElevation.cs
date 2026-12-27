using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace LapDance
{
    internal sealed class TrackElevation
    {
        private const int Samples = 2049;
        private const uint Magic = 0x31454c45; // ELE1
        private static readonly Regex KeyPattern = new Regex(@"\A[a-z0-9_-]+(?:/[a-z0-9_-]+)*\z", RegexOptions.CultureInvariant);
        private readonly float[] heights;
        internal readonly double Length;
        internal readonly double Minimum, Maximum;

        private TrackElevation(double length, float[] heights)
        {
            Length = length;
            this.heights = heights;
            double low = heights[0], high = low;
            foreach (float z in heights) { low = Math.Min(low, z); high = Math.Max(high, z); }
            Minimum = low;
            Maximum = high;
        }

        internal double At(double fraction)
        {
            double index = Values.Clamp(fraction, 0, 1) * (heights.Length - 1);
            int a = (int)index, b = Math.Min(a + 1, heights.Length - 1);
            return heights[a] + (heights[b] - heights[a]) * (index - a);
        }

        internal bool Matches(double length) { return Math.Abs(Length - length) <= Math.Max(10, length * .003); }

        internal static TrackElevation FromRecordedLap(Lap lap)
        {
            if (!lap.FromIbt) return null;
            var values = new float[Samples];
            int first = -1, last = -1, valid = 0;
            for (int i = 0; i < values.Length; i++)
            {
                double height = lap.At(lap.Length * i / (values.Length - 1)).Z;
                if (!(Math.Abs(height) < 16000)) continue;
                valid++;
                values[i] = (float)height;
                if (first < 0) first = i;
                if (last >= 0)
                    for (int j = last + 1; j < i; j++)
                        values[j] = values[last] + (values[i] - values[last]) * (j - last) / (i - last);
                last = i;
            }
            if (valid < values.Length * .95 || first == last) return null;
            for (int i = 0; i < first; i++) values[i] = values[first];
            for (int i = last + 1; i < values.Length; i++) values[i] = values[last];
            float datum = values[0];
            float finishOffset = values[values.Length - 1] - datum;
            if (Math.Abs(finishOffset) > 5 || !OfficialTrackMaps.IsClosed(lap.Track)) finishOffset = 0;
            for (int i = 0; i < values.Length; i++) values[i] -= datum + finishOffset * i / (values.Length - 1);
            return new TrackElevation(lap.Length, values);
        }

        internal static string TrackKey(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string key = string.Join("/", name.ToLowerInvariant().Split(new[] { '\\', '/', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            return key.Length <= 128 && KeyPattern.IsMatch(key) ? key : null;
        }

        internal static TrackElevation Read(BinaryReader file)
        {
            if (file.BaseStream.Length != 12 + Samples * 4 || file.ReadUInt32() != Magic) return null;
            double length = file.ReadDouble();
            if (!ValidLength(length)) return null;
            var values = new float[Samples];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = file.ReadSingle();
                if (!(Math.Abs(values[i]) < 6000)) return null;
            }
            return new TrackElevation(length, values);
        }

        internal void Write(BinaryWriter file)
        {
            file.Write(Magic);
            file.Write(Length);
            foreach (float height in heights) file.Write(height);
        }

        internal sealed class Import
        {
            internal readonly string Key, Title;
            internal readonly TrackElevation Profile;
            internal readonly int Laps;

            internal Import(string key, string title, TrackElevation profile, int laps)
            {
                Key = key; Title = title; Profile = profile; Laps = laps;
            }
        }

        internal static Import FromFile(string filename)
        {
            using (var file = new IbtFile(filename))
            {
                var info = file.WeekendInfo();
                string name = Field(info, "TrackName"), display = Field(info, "TrackDisplayName");
                string config = Field(info, "TrackConfigName");
                int id;
                int.TryParse(Field(info, "TrackID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
                string key = OfficialTrackMaps.PathForId(id) ?? TrackKey(name);
                if (key == null)
                    throw new InvalidDataException(Ui.T("В IBT отсутствует конфигурация трассы.", "The IBT does not identify the track configuration."));
                string title = string.IsNullOrEmpty(display) ? Values.LayoutLabel(key) : display;
                if (!string.IsNullOrEmpty(display) && !string.IsNullOrEmpty(config)) title += " · " + config;
                var laps = ReadLaps(file, NominalLength(info), OfficialTrackMaps.IsClosed(key));
                if (laps.Count == 0)
                    throw new InvalidDataException(Ui.T("В IBT не найден полный круг по трассе. Запиши круг от старта до финиша с включённой телеметрией.",
                        "The IBT has no complete on-track lap. Record from the start to the finish with telemetry enabled."));
                double[] lengths = laps.ConvertAll(lap => lap.Length).ToArray();
                Array.Sort(lengths);
                double length = lengths[lengths.Length / 2];
                laps.RemoveAll(lap => !lap.Matches(length));
                var samples = new float[Samples];
                var heights = new float[laps.Count];
                for (int i = 0; i < Samples; i++)
                {
                    for (int j = 0; j < laps.Count; j++) heights[j] = laps[j].heights[i];
                    Array.Sort(heights);
                    samples[i] = (heights[(heights.Length - 1) / 2] + heights[heights.Length / 2]) * .5f;
                }
                return new Import(key, title, new TrackElevation(length, samples), laps.Count);
            }
        }

        private static List<TrackElevation> ReadLaps(IbtFile file, double nominalLength, bool closed)
        {
            int time = file.Column("SessionTime", IbtFile.Double), progress = file.Column("LapDistPct", IbtFile.Float);
            int altitude = file.Column("Alt", IbtFile.Float), meters = file.Column("LapDist", IbtFile.Float);
            if (time < 0 || progress < 0 || altitude < 0)
                throw new InvalidDataException(Ui.T("Для рельефа IBT должен содержать Alt, LapDistPct и SessionTime.",
                    "Elevation import needs the Alt, LapDistPct and SessionTime channels."));
            int pit = file.Column("OnPitRoad", IbtFile.Boolean), driving = file.Column("IsOnTrackCar", IbtFile.Boolean);
            int surface = file.Column("PlayerTrackSurface", IbtFile.Integer);
            var laps = new List<TrackElevation>();
            var candidate = new List<Observation>();
            Observation previous = default(Observation);
            bool continuous = false;
            double offTrack = 0;
            foreach (IbtFile.Row row in file.ReadRows())
            {
                var current = new Observation {
                    Time = row.Double(time), Fraction = row.Float(progress), Height = row.Float(altitude),
                    Distance = meters < 0 ? double.NaN : row.Float(meters)
                };
                int material = surface < 0 ? 3 : row.Int(surface);
                bool valid = current.Fraction >= -.01 && current.Fraction <= 1.01 && Math.Abs(current.Height) < 16000 &&
                    current.Time >= 0 && current.Time < double.MaxValue && material >= 0 &&
                    (pit < 0 || !row.Bool(pit)) && (driving < 0 || row.Bool(driving));
                if (!valid)
                {
                    FinishLap(laps, candidate, nominalLength, offTrack, closed);
                    candidate.Clear();
                    continuous = false;
                    offTrack = 0;
                    if (laps.Count >= 7) break;
                    continue;
                }
                current.Fraction = Values.Clamp(current.Fraction, 0, 1);
                if (continuous && current.Time == previous.Time) continue;
                double advance = current.Fraction - previous.Fraction;
                bool adjacent = continuous && current.Time > previous.Time && current.Time - previous.Time <= .5;
                bool crossing = adjacent && closed && previous.Fraction >= .988 && current.Fraction <= .012 &&
                    1 + advance <= .012 && Math.Abs(current.Height - previous.Height) < 3;
                if (crossing)
                {
                    double ratio = Math.Abs(1 + advance) < 1e-8 ? 0 : (1 - previous.Fraction) / (1 + advance);
                    var finish = new Observation { Fraction = 1, Height = previous.Height + (current.Height - previous.Height) * ratio };
                    if (candidate.Count != 0) Append(candidate, finish);
                    FinishLap(laps, candidate, nominalLength, offTrack, true);
                    if (laps.Count >= 7) break;
                    candidate.Clear();
                    offTrack = 0;
                    finish.Fraction = 0;
                    candidate.Add(finish);
                }
                else if (!adjacent || advance < -.003 || advance > .012 || Math.Abs(current.Height - previous.Height) > 12)
                {
                    FinishLap(laps, candidate, nominalLength, offTrack, closed);
                    if (laps.Count >= 7) break;
                    candidate.Clear();
                    offTrack = 0;
                }
                if (candidate.Count != 0 || current.Fraction <= .004)
                {
                    if (adjacent && material == 0 && advance > 0) offTrack += advance;
                    Append(candidate, current);
                }
                previous = current;
                continuous = true;
            }
            if (laps.Count < 7) FinishLap(laps, candidate, nominalLength, offTrack, closed);
            return laps;
        }

        private static void Append(List<Observation> points, Observation current)
        {
            if (points.Count == 0 || current.Fraction - points[points.Count - 1].Fraction >= .00005)
                points.Add(current);
            else if (current.Fraction == 1) points[points.Count - 1] = current;
        }

        private static void FinishLap(List<TrackElevation> laps, List<Observation> points, double nominalLength, double offTrack, bool closed)
        {
            if (points.Count < 40 || points[0].Fraction > .004 || points[points.Count - 1].Fraction < .996 || offTrack > .025)
                return;
            double start = points[0].Height, end = points[points.Count - 1].Height;
            if (closed && Math.Abs(end - start) > 5) return;
            var measured = new List<double>();
            for (int i = 1; i < points.Count; i += Math.Max(1, points.Count / 50))
            {
                Observation point = points[i];
                if (point.Fraction < .25 || point.Fraction > .75) continue;
                double length = point.Distance / point.Fraction;
                if (ValidLength(length)) measured.Add(length);
            }
            measured.Sort();
            double reference = measured.Count == 0 ? nominalLength : measured[measured.Count / 2];
            if (!ValidLength(reference)) return;

            var raw = new double[Samples];
            int cursor = 1;
            for (int i = 0; i < Samples; i++)
            {
                double fraction = i / (double)(Samples - 1);
                while (cursor < points.Count - 1 && points[cursor].Fraction < fraction) cursor++;
                Observation a = points[cursor - 1], b = points[cursor];
                double blend = Values.Clamp((fraction - a.Fraction) / (b.Fraction - a.Fraction), 0, 1);
                raw[i] = a.Height + (b.Height - a.Height) * blend - start;
                if (closed) raw[i] -= (end - start) * fraction;
            }
            int radius = Math.Max(1, Math.Min(12, (int)Math.Round(8 * (Samples - 1) / reference)));
            var smoothed = new float[Samples];
            for (int i = 0; i < Samples; i++)
            {
                double sum = 0, weights = 0;
                for (int j = -radius; j <= radius; j++)
                {
                    int sample = closed ? (i + j + Samples - 1) % (Samples - 1) : Math.Max(0, Math.Min(Samples - 1, i + j));
                    int weight = radius + 1 - Math.Abs(j);
                    sum += raw[sample] * weight;
                    weights += weight;
                }
                smoothed[i] = (float)(sum / weights);
            }
            float datum = smoothed[0];
            for (int i = 0; i < Samples; i++) smoothed[i] -= datum;
            laps.Add(new TrackElevation(reference, smoothed));
        }

        internal static string Field(Dictionary<string, string> info, string key)
        {
            string value;
            return info.TryGetValue(key, out value) ? value : "";
        }

        internal static double NominalLength(Dictionary<string, string> info)
        {
            string[] parts = Field(info, "TrackLength").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            double distance;
            if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out distance)) return 0;
            if (parts[1] == "km") return distance * 1000;
            if (parts[1] == "mi") return distance * 1609.344;
            return parts[1] == "m" ? distance : 0;
        }

        private static bool ValidLength(double distance) { return distance >= 100 && distance <= 50000; }

        private struct Observation
        {
            internal double Time, Fraction, Height, Distance;
        }
    }

    internal sealed class ElevationProfiles
    {
        private readonly string root;
        private readonly object writeLock = new object();

        internal ElevationProfiles(string folder) { root = folder; }

        private string FileFor(string key)
        {
            return Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar) + ".elevation");
        }

        internal TrackElevation Load(Lap lap)
        {
            string key = TrackElevation.TrackKey(lap.Track);
            if (lap.Format != RunFormat.IRacing || key == null) return null;
            try
            {
                using (var input = new FileStream(FileFor(key), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var file = new BinaryReader(input))
                {
                    TrackElevation loaded = TrackElevation.Read(file);
                    return loaded != null && loaded.Matches(lap.Length) ? loaded : null;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal void Save(TrackElevation.Import import)
        {
            lock (writeLock) WriteProfile(FileFor(import.Key), import.Profile.Write);
        }

        internal void Remember(Lap lap, TrackElevation elevation)
        {
            string key = TrackElevation.TrackKey(lap.Track);
            if (key == null || elevation == null) return;
            lock (writeLock)
            {
                if (Load(lap) != null) return;
                try { WriteProfile(FileFor(key), elevation.Write); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void WriteProfile(string path, Action<BinaryWriter> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                using (var file = new BinaryWriter(output)) write(file);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
