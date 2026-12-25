using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LapDance
{
    internal sealed class IbtLap
    {
        private struct Frame
        {
            internal double Time, Progress;
            internal float Rpm, Steering;
        }

        internal readonly string FileName;
        internal readonly bool HasRpm, HasSteering;
        private readonly Frame[] frames;

        private IbtLap(string filename, Frame[] frames, bool rpm, bool steering)
        {
            FileName = Path.GetFileName(filename);
            this.frames = frames;
            HasRpm = rpm;
            HasSteering = steering;
        }

        internal double At(double time, bool rpm)
        {
            if (rpm ? !HasRpm : !HasSteering) return double.NaN;
            time += frames[0].Time;
            int low = 0, high = frames.Length - 1;
            while (high - low > 1)
            {
                int mid = (low + high) / 2;
                if (frames[mid].Time < time) low = mid;
                else high = mid;
            }
            Frame a = frames[low], b = frames[high];
            double part = Values.Clamp((time - a.Time) / (b.Time - a.Time), 0, 1);
            return rpm ? a.Rpm + (b.Rpm - a.Rpm) * part : (a.Steering + (b.Steering - a.Steering) * part) * 180 / Math.PI;
        }

        internal static IbtLap Read(string filename, Lap target)
        {
            if (target.Optimal)
                throw new InvalidDataException(Ui.T("Оптимальный OLAP может состоять из секторов разных кругов. Для сопоставления выбери BLAP.",
                    "An optimal OLAP can combine sectors from different laps. Select the recorded BLAP to attach an IBT."));

            // Disk headers and scalar variable descriptors follow the public iRacing SDK layout.
            using (FileStream bytes = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            using (BinaryReader reader = new BinaryReader(bytes))
            {
                const int headerSize = 144, variableSize = 144, typeFloat = 4, typeDouble = 5;
                if (bytes.Length < headerSize || reader.ReadInt32() != 2) throw InvalidIbt();
                bytes.Position = 8;
                int sampleRate = reader.ReadInt32();
                bytes.Position = 24;
                int variables = reader.ReadInt32(), table = reader.ReadInt32();
                int buffers = reader.ReadInt32(), rowSize = reader.ReadInt32();
                bytes.Position = 52;
                int dataOffset = reader.ReadInt32();
                bytes.Position = 140;
                int rows = reader.ReadInt32();
                if (sampleRate <= 0 || variables < 1 || variables > 8192 || table < headerSize || buffers < 1 || buffers > 4 ||
                    rowSize < 12 || rowSize > 1048576 || dataOffset < table + (long)variables * variableSize ||
                    rows <= 1 || dataOffset + (long)rows * rowSize > bytes.Length)
                    throw InvalidIbt();

                int time = -1, progress = -1, rpm = -1, steering = -1;
                for (int i = 0; i < variables; i++)
                {
                    bytes.Position = table + (long)i * variableSize;
                    int type = reader.ReadInt32(), offset = reader.ReadInt32(), count = reader.ReadInt32();
                    reader.ReadInt32();
                    string name = Encoding.ASCII.GetString(reader.ReadBytes(32)).TrimEnd('\0');
                    if (count != 1 || offset < 0) continue;
                    if (name == "SessionTime" && type == typeDouble && offset <= rowSize - 8) time = offset;
                    if (type != typeFloat || offset > rowSize - 4) continue;
                    if (name == "LapDistPct") progress = offset;
                    else if (name == "RPM") rpm = offset;
                    else if (name == "SteeringWheelAngle") steering = offset;
                }
                if (time < 0 || progress < 0 || (rpm < 0 && steering < 0)) throw InvalidIbt();

                bytes.Position = dataOffset;
                Frame[] matched = MatchLap(reader, rows, rowSize, time, progress, rpm, steering, target);
                if (matched == null)
                    throw new InvalidDataException(Ui.T("В IBT не найден полный круг, совпадающий с BLAP по времени и профилю прохождения.",
                        "No complete IBT lap matched the BLAP lap time and distance profile."));
                return new IbtLap(filename, matched, rpm >= 0, steering >= 0);
            }
        }

        private static InvalidDataException InvalidIbt()
        {
            return new InvalidDataException(Ui.T("Этот IBT повреждён или в нём отсутствуют нужные каналы телеметрии.",
                "This IBT is damaged or missing the required telemetry channels."));
        }

        private static Frame[] MatchLap(BinaryReader reader, int rows, int stride, int time, int progress, int rpm, int steering, Lap target)
        {
            List<Frame> lap = new List<Frame>();
            Frame previous = default(Frame);
            bool validPrevious = false;
            Frame[] best = null;
            double bestError = double.PositiveInfinity;
            int blockRows = Math.Max(1, 524288 / stride);
            byte[] block = new byte[blockRows * stride];
            for (int row = 0; row < rows;)
            {
                int count = Math.Min(blockRows, rows - row);
                int length = count * stride;
                int read = 0;
                while (read < length)
                {
                    int received = reader.Read(block, read, length - read);
                    if (received == 0) throw InvalidIbt();
                    read += received;
                }
                for (int at = 0; at < length; at += stride)
                {
                    Frame current = new Frame {
                        Time = BitConverter.ToDouble(block, at + time),
                        Progress = BitConverter.ToSingle(block, at + progress),
                        Rpm = rpm < 0 ? 0 : BitConverter.ToSingle(block, at + rpm),
                        Steering = steering < 0 ? 0 : BitConverter.ToSingle(block, at + steering)
                    };
                    bool valid = current.Progress >= -.005 && current.Progress <= 1.005 &&
                        !double.IsInfinity(current.Time) && !double.IsNaN(current.Time) &&
                        Math.Abs(current.Rpm) < 100000 && Math.Abs(current.Steering) < 100;
                    if (!valid)
                    {
                        lap.Clear();
                        validPrevious = false;
                        continue;
                    }
                    current.Progress = Values.Clamp(current.Progress, 0, 1);
                    if (validPrevious && current.Time > previous.Time && current.Time - previous.Time < .3)
                    {
                        if (previous.Progress > .97 && current.Progress < .03)
                        {
                            Frame crossing = Finish(previous, current);
                            if (lap.Count > 8)
                            {
                                if (crossing.Time > lap[lap.Count - 1].Time) lap.Add(crossing);
                                else lap[lap.Count - 1] = crossing;
                                double error = ProfileError(lap, target);
                                if (error < bestError) { best = lap.ToArray(); bestError = error; }
                            }
                            lap.Clear();
                            crossing.Progress = 0;
                            if (crossing.Time < current.Time)
                            {
                                lap.Add(crossing);
                                previous = crossing;
                            }
                            else { current.Progress = 0; lap.Add(current); previous = current; continue; }
                        }
                        if (lap.Count > 0)
                        {
                            if (current.Time - lap[0].Time > target.Duration + 1 || current.Progress + .003 < previous.Progress)
                                lap.Clear();
                            else
                            {
                                current.Progress = Math.Max(lap[lap.Count - 1].Progress, current.Progress);
                                lap.Add(current);
                            }
                        }
                    }
                    else lap.Clear();
                    previous = current;
                    validPrevious = true;
                }
                row += count;
            }
            return best;
        }

        private static Frame Finish(Frame a, Frame b)
        {
            double length = 1 - a.Progress + b.Progress;
            double ratio = length < 1e-9 ? .5 : (1 - a.Progress) / length;
            return new Frame {
                Time = a.Time + (b.Time - a.Time) * ratio, Progress = 1,
                Rpm = (float)(a.Rpm + (b.Rpm - a.Rpm) * ratio), Steering = (float)(a.Steering + (b.Steering - a.Steering) * ratio)
            };
        }

        private static double ProfileError(List<Frame> lap, Lap target)
        {
            double start = lap[0].Time, durationError = Math.Abs(lap[lap.Count - 1].Time - start - target.Duration);
            if (durationError > .20) return double.PositiveInfinity;
            const int checkpoints = 24;
            double squares = 0;
            int right = 1;
            for (int i = 1; i < checkpoints; i++)
            {
                double progress = i / (double)checkpoints;
                while (lap[right].Progress < progress) right++;
                Frame a = lap[right - 1], b = lap[right];
                double part = (progress - a.Progress) / (b.Progress - a.Progress);
                double delta = a.Time + (b.Time - a.Time) * part - start - target.At(progress * target.Length).Time;
                if (Math.Abs(delta) > .65) return double.PositiveInfinity;
                squares += delta * delta;
            }
            double rms = Math.Sqrt(squares / (checkpoints - 1));
            return rms > .30 ? double.PositiveInfinity : rms + durationError;
        }
    }
}
