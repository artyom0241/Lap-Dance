using System;
using System.Collections.Generic;
using System.IO;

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
        internal readonly TrackElevation Elevation;
        private readonly Frame[] frames;

        private IbtLap(string filename, Frame[] frames, bool rpm, bool steering, TrackElevation elevation)
        {
            FileName = Path.GetFileName(filename);
            this.frames = frames;
            HasRpm = rpm;
            HasSteering = steering;
            Elevation = elevation;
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

            Frame[] matched;
            bool hasRpm, hasSteering;
            using (var file = new IbtFile(filename))
            {
                int time = file.Column("SessionTime", IbtFile.Double), progress = file.Column("LapDistPct", IbtFile.Float);
                int rpm = file.Column("RPM", IbtFile.Float), steering = file.Column("SteeringWheelAngle", IbtFile.Float);
                if (time < 0 || progress < 0 || (rpm < 0 && steering < 0)) throw IbtFile.Invalid();

                matched = MatchLap(file, time, progress, rpm, steering, target);
                if (matched == null)
                    throw new InvalidDataException(Ui.T("В IBT не найден полный круг, совпадающий с BLAP по времени и профилю прохождения.",
                        "No complete IBT lap matched the BLAP lap time and distance profile."));
                hasRpm = rpm >= 0;
                hasSteering = steering >= 0;
            }
            return new IbtLap(filename, matched, hasRpm, hasSteering, ReadElevation(filename, target));
        }

        private static TrackElevation ReadElevation(string filename, Lap target)
        {
            string key = TrackElevation.TrackKey(target.Track);
            try
            {
                Lap recorded = IbtRecording.Read(filename);
                if (TrackElevation.TrackKey(recorded.Track) != key) return null;
                TrackElevation elevation = TrackElevation.FromRecordedLap(recorded);
                if (elevation != null && elevation.Matches(target.Length)) return elevation;
            }
            catch (InvalidDataException) { }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }

            try
            {
                TrackElevation.Import profile = TrackElevation.FromFile(filename);
                if (profile.Key == key && profile.Profile.Matches(target.Length))
                    return profile.Profile;
            }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        private static Frame[] MatchLap(IbtFile file, int time, int progress, int rpm, int steering, Lap target)
        {
            List<Frame> lap = new List<Frame>();
            Frame previous = default(Frame);
            bool validPrevious = false;
            Frame[] best = null;
            double bestError = double.PositiveInfinity;
            foreach (IbtFile.Row row in file.ReadRows())
            {
                Frame current = new Frame {
                    Time = row.Double(time), Progress = row.Float(progress),
                    Rpm = rpm < 0 ? 0 : row.Float(rpm),
                    Steering = steering < 0 ? 0 : row.Float(steering)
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
