using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace LapDance
{
    internal enum Signal { Speed, Throttle, Brake, Gear, Rpm, Steering, Handbrake }

    internal sealed class NgpTelemetry
    {
        private static readonly string[] Names = { "speed", "throttle", "brake", "gear", "engineRotation", "steering", "handbrake" };
        private readonly double[] times;
        private readonly double[][] values;
        private readonly bool[] available;
        internal readonly string FileName;

        private NgpTelemetry(string filename, double[] times, double[][] values, bool[] available)
        {
            FileName = Path.GetFileName(filename);
            this.times = times;
            this.values = values;
            this.available = available;
        }

        internal bool Has(Signal channel) { return available[(int)channel]; }
        internal int FrameCount { get { return times.Length; } }
        internal double TimeAt(int index) { return times[index]; }

        internal double At(double time, Signal channel)
        {
            if (!Has(channel) || !(time >= times[0] && time <= times[times.Length - 1])) return double.NaN;
            int low = 0, high = times.Length - 1;
            while (high - low > 1)
            {
                int middle = (high + low) / 2;
                if (times[middle] <= time) low = middle;
                else high = middle;
            }
            int index = (int)channel;
            double a = values[low][index], b = values[high][index];
            double f = (time - times[low]) / (times[high] - times[low]);
            if (f <= 0) return a;
            if (f >= 1) return b;
            if (channel == Signal.Gear) return a;
            return a + (b - a) * f;
        }

        internal static NgpTelemetry Read(string filename, Lap target)
        {
            if (new FileInfo(filename).Length > 512L * 1024 * 1024) throw InvalidLog();
            using (StreamReader reader = new StreamReader(filename, Encoding.UTF8, true, 65536))
                return Read(reader, filename, target);
        }

        internal static NgpTelemetry Read(TextReader reader, string filename, Lap target)
        {
            string line;
            string[] names = null;
            char[] delimiter = null;
            int timeColumn = -1;
            for (int i = 0; i < 40 && (line = reader.ReadLine()) != null; i++)
            {
                delimiter = line.IndexOf('\t') >= 0 ? new[] { '\t' } : line.IndexOf(';') >= 0 ? new[] { ';' } :
                    line.IndexOf(',') >= 0 ? new[] { ',' } : null;
                names = Columns(line.TrimStart('\uFEFF', '#', ' '), delimiter);
                timeColumn = Column(names, "raceTime", "time", "time (s)");
                if (timeColumn >= 0) break;
            }
            if (timeColumn < 0) throw InvalidLog();
            int steps = Column(names, "totalSteps"), stage = Column(names, "stage", "mapId");
            int x = Column(names, "position.x"), y = Column(names, "position.y"), z = Column(names, "position.z");
            int[] channels = new int[Names.Length];
            for (int i = 0; i < channels.Length; i++) channels[i] = Column(names, Names[i]);
            if (channels[(int)Signal.Rpm] < 0) channels[(int)Signal.Rpm] = Column(names, "rpm");
            bool[] available = new bool[channels.Length];
            List<double> times = new List<double>();
            List<double[]> rows = new List<double[]>();
            List<Sample> positions = new List<Sample>();
            int stageRows = 0, matchingStage = 0;
            double firstTick = double.NaN, prior = double.NaN, time = 0, firstRaceTime = 0;
            while ((line = reader.ReadLine()) != null)
            {
                string[] fields = Columns(line, delimiter);
                double clock = Get(fields, timeColumn);
                if (!(clock >= 0 && clock < 86400)) continue;
                double tick = Get(fields, steps);
                if (rows.Count == 0)
                {
                    firstRaceTime = clock;
                    firstTick = tick;
                    prior = clock;
                }
                else if (!double.IsNaN(tick) && !double.IsNaN(firstTick))
                    time = (tick - firstTick) / 720;
                else
                {
                    double elapsed = clock - prior;
                    if (elapsed <= 0) continue;
                    // Race time can jump when a reset penalty is applied.
                    time += elapsed > 1 ? .02 : elapsed;
                }
                prior = clock;
                time = Math.Max(0, time);
                if (times.Count > 0 && time <= times[times.Count - 1]) continue;
                if (rows.Count >= 1000000) throw InvalidLog();

                double stageValue = Get(fields, stage);
                if (stageValue > 0 && stageValue == Math.Truncate(stageValue))
                {
                    stageRows++;
                    if (stageValue == target.RallyMap) matchingStage++;
                }
                double[] row = new double[channels.Length];
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] = Get(fields, channels[i]);
                    if (!double.IsNaN(row[i])) available[i] = true;
                }
                double px = Get(fields, x), py = Get(fields, y), pz = Get(fields, z);
                positions.Add(new Sample { X = px, Y = -py, Z = pz });
                times.Add(time);
                rows.Add(row);
            }
            if (times.Count < 2 || !Array.Exists(available, present => present)) throw InvalidLog();
            if (stageRows > 0 && matchingStage * 2 < stageRows) throw WrongRun();

            double offset = firstRaceTime;
            int anchorCount = 0, matches = 0;
            List<KeyValuePair<double, double>> anchors = new List<KeyValuePair<double, double>>();
            double duration = times[times.Count - 1];
            for (int n = 1; n <= 9; n++)
            {
                int index = n * (times.Count - 1) / 10;
                Sample logged = positions[index];
                if (double.IsNaN(logged.X) || double.IsNaN(logged.Y)) continue;
                anchorCount++;
                double estimate = times[index] + firstRaceTime;
                double window = Math.Max(35, estimate * .18);
                double best = double.PositiveInfinity;
                double matchedTime = 0;
                foreach (Sample sample in target.Samples)
                {
                    double difference = sample.Time - estimate;
                    if (difference > window) break;
                    if (difference < -window) continue;
                    double vertical = double.IsNaN(logged.Z) ? 0 : sample.Z - logged.Z;
                    double error = RbrReplay.Planar(sample, logged) + Math.Abs(vertical) + Math.Abs(difference) * .03;
                    if (error < best) { best = error; matchedTime = sample.Time; }
                }
                if (best < 8) { matches++; anchors.Add(new KeyValuePair<double, double>(times[index], matchedTime)); }
            }
            double scale = 1;
            if (anchorCount >= 3)
            {
                if (matches < Math.Max(3, anchorCount / 2)) throw WrongRun();
                List<double> slopes = new List<double>(), offsets = new List<double>();
                for (int i = 0; i < anchors.Count; i++)
                    for (int j = i + 1; j < anchors.Count; j++)
                    {
                        double span = anchors[j].Key - anchors[i].Key;
                        if (span > duration * .2) slopes.Add((anchors[j].Value - anchors[i].Value) / span);
                    }
                if (slopes.Count > 0) scale = Values.Clamp(Median(slopes), .8, 1.2);
                foreach (KeyValuePair<double, double> anchor in anchors) offsets.Add(anchor.Value - anchor.Key * scale);
                offset = Median(offsets);
            }
            else if (duration + firstRaceTime > target.Duration * 1.25 + 10 ||
                     (firstRaceTime < 1 && duration + 15 < target.Duration * .65))
                throw WrongRun();

            for (int i = 0; i < times.Count; i++) times[i] = times[i] * scale + offset;
            return new NgpTelemetry(filename, times.ToArray(), rows.ToArray(), available);
        }

        private static double Median(List<double> values)
        {
            values.Sort();
            return values[values.Count / 2];
        }

        private static string[] Columns(string line, char[] delimiter)
        {
            return line.Split(delimiter, delimiter == null ? StringSplitOptions.RemoveEmptyEntries : StringSplitOptions.None);
        }

        private static int Column(string[] columns, params string[] names)
        {
            for (int i = 0; i < columns.Length; i++)
                foreach (string name in names)
                    if (columns[i].Trim().Trim('"').Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static double Get(string[] fields, int index)
        {
            double value;
            return index >= 0 && index < fields.Length &&
                double.TryParse(fields[index].Trim().Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                !double.IsInfinity(value) ? value : double.NaN;
        }

        private static InvalidDataException InvalidLog()
        {
            return new InvalidDataException(Ui.T("Нужен текстовый лог NGP с колонкой raceTime и хотя бы одним каналом телеметрии.",
                "Choose a text NGP log with a raceTime column and at least one telemetry channel."));
        }

        private static InvalidDataException WrongRun()
        {
            return new InvalidDataException(Ui.T("Лог не совпадает с выбранным реплеем. Выбери запись того же заезда.",
                "The log doesn't match the selected replay. Choose a recording of the same run."));
        }
    }
}
