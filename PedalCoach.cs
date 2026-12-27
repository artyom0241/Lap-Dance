using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Text;

namespace LapDance
{
    internal enum PedalAction { BrakeOn, BrakeOff, ThrottleOn }
    internal enum CueTone { High, Low, Tick, Double }

    internal struct PedalPoint
    {
        internal readonly PedalAction Action;
        internal readonly double Station;

        internal PedalPoint(PedalAction action, double station) { Action = action; Station = station; }
    }

    internal sealed class PedalReference
    {
        internal readonly string Layout, Title, FileName;
        internal readonly double Length;
        internal readonly bool Closed;
        internal readonly PedalPoint[] Points;
        private readonly int[] counts = new int[3];

        private PedalReference(Lap lap, string layout, bool closed, PedalPoint[] points)
        {
            Layout = layout;
            Length = lap.Length;
            Closed = closed;
            Title = Values.LayoutLabel(lap.Track);
            FileName = lap.FileName;
            Points = points;
            foreach (PedalPoint point in Points) counts[(int)point.Action]++;
        }

        internal int Count(PedalAction action) { return counts[(int)action]; }

        internal static PedalReference Read(string path)
        {
            if (!string.Equals(Path.GetExtension(path), ".blap", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Ui.T("Выберите эталонный круг .blap.", "Choose a reference lap in .blap format."));
            Lap lap = Lap.Read(path);
            string layout = TrackElevation.TrackKey(lap.Track);
            if (lap.Optimal || layout == null)
                throw new InvalidDataException(Ui.T("Нужен записанный круг BLAP с известной конфигурацией трассы.",
                    "A recorded BLAP with an identifiable track layout is required."));
            bool closed = OfficialTrackMaps.IsClosed(layout);
            var points = new List<PedalPoint>();
            FindPoints(lap, closed, true, points);
            FindPoints(lap, closed, false, points);
            if (points.Count == 0)
                throw new InvalidDataException(Ui.T("В этом BLAP нет устойчивых нажатий тормоза или газа.",
                    "This BLAP has no sustained brake or throttle inputs."));
            points.Sort((a, b) => a.Station == b.Station ? a.Action.CompareTo(b.Action) : a.Station.CompareTo(b.Station));
            return new PedalReference(lap, layout, closed, points.ToArray());
        }

        internal bool Matches(LiveLapPosition position)
        {
            return position.Layout == Layout &&
                (position.Length <= 0 || Math.Abs(Length - position.Length) <= Math.Max(5, Length * .003));
        }

        private static void FindPoints(Lap lap, bool closed, bool braking, List<PedalPoint> points)
        {
            double startPressure = braking ? .08 : .12;
            double releasePressure = braking ? .04 : .06;
            double releaseGap = braking ? .30 : .25;
            Sample[] samples = lap.Samples;
            int count = samples.Length - (closed ? 1 : 0);
            int first = closed ? QuietStart(samples, count, braking, releasePressure) : 0;
            if (first < 0) return;

            bool active = false;
            double startTime = 0, startStation = 0, lastHeld = 0, peak = 0, onPower = 0;
            double releaseStation = double.NaN;
            Sample previous = samples[first];
            double previousPressure = Pressure(previous, braking);
            int end = first + count;
            for (int i = first; i < end + (closed ? 1 : 0); i++)
            {
                Sample sample = samples[i % count];
                if (i >= count) { sample.Time += lap.Duration; sample.Distance += lap.Length; }
                double pressure = Pressure(sample, braking);
                double interval = sample.Time - previous.Time;
                if (active && previousPressure >= releasePressure && pressure < releasePressure)
                {
                    double blend = (previousPressure - releasePressure) / (previousPressure - pressure);
                    releaseStation = previous.Distance + (sample.Distance - previous.Distance) * blend;
                }
                if (active && sample.Time - lastHeld > releaseGap)
                {
                    Store(points, braking, lap.Length, closed, startStation, releaseStation, lastHeld - startTime, peak, onPower);
                    active = false;
                }
                if (!active && i != end && pressure >= startPressure)
                {
                    double blend = previousPressure < startPressure ? (startPressure - previousPressure) / (pressure - previousPressure) : 1;
                    startTime = previous.Time + interval * blend;
                    startStation = previous.Distance + (sample.Distance - previous.Distance) * blend;
                    peak = onPower = 0;
                    active = true;
                }
                if (active && pressure >= releasePressure)
                {
                    lastHeld = sample.Time;
                    peak = Math.Max(peak, pressure);
                    releaseStation = double.NaN;
                    if (!braking && previous.Brake < .08 && sample.Brake < .08 && previousPressure >= startPressure && pressure >= startPressure)
                        onPower += interval;
                }
                previous = sample;
                previousPressure = pressure;
            }
            if (active) Store(points, braking, lap.Length, closed, startStation, releaseStation, lastHeld - startTime, peak, onPower);
        }

        private static int QuietStart(Sample[] samples, int count, bool braking, double threshold)
        {
            // Cut the circular scan inside the longest pedal-free interval so a press across the line is one event.
            double longest = -1;
            int best = -1, start = -1;
            for (int i = 0; i <= count; i++)
            {
                if (i < count && Pressure(samples[i], braking) < threshold)
                {
                    if (start < 0) start = i;
                    continue;
                }
                if (start < 0) continue;
                double duration = samples[i - 1].Time - samples[start].Time;
                if (duration > longest) { longest = duration; best = (start + i - 1) / 2; }
                start = -1;
            }
            return best;
        }

        private static double Pressure(Sample sample, bool braking) { return braking ? sample.Brake : sample.Gas; }

        private static void Store(List<PedalPoint> points, bool braking, double length, bool closed, double start,
            double release, double duration, double peak, double onPower)
        {
            if (duration < .12 || peak < (braking ? .16 : .18) || (!braking && onPower < .12)) return;
            points.Add(new PedalPoint(braking ? PedalAction.BrakeOn : PedalAction.ThrottleOn, closed ? start % length : start));
            if (braking && !double.IsNaN(release))
                points.Add(new PedalPoint(PedalAction.BrakeOff, closed ? release % length : release));
        }
    }

    internal sealed class PedalCoach
    {
        private readonly bool[] enabled = new bool[3];
        private PedalReference reference;
        private bool tracking;
        private int[] warnedLap;
        private int lap, previousSession;
        private double previousStation, previousSpeed;
        private long previousTime;

        internal double Lead { get; set; }
        internal bool AnyEnabled { get { return enabled[0] || enabled[1] || enabled[2]; } }

        internal PedalReference Reference
        {
            get { return reference; }
            set
            {
                reference = value;
                warnedLap = value == null ? null : new int[value.Points.Length];
                Reset();
            }
        }

        internal PedalCoach() { Lead = .30; }

        internal bool Enabled(PedalAction action) { return enabled[(int)action]; }
        internal void SetEnabled(PedalAction action, bool on)
        {
            if (!AnyEnabled) Reset();
            enabled[(int)action] = on;
        }

        internal void Reset() { tracking = false; }

        internal bool Ready(LiveFrame frame)
        {
            return AnyEnabled && reference != null && frame != null && frame.Position.OnCourse &&
                reference.Matches(frame.Position) && frame.Position.Fraction >= 0 && frame.Position.Fraction <= 1 &&
                !double.IsNaN(frame.Speed);
        }

        internal bool Observe(LiveFrame frame, long now, List<PedalAction> due)
        {
            due.Clear();
            if (!Ready(frame)) { Reset(); return false; }
            LiveLapPosition position = frame.Position;
            double speed = frame.Speed / 3.6;
            double station = position.Fraction * reference.Length;
            double delta = station - previousStation;
            int wrap = 0;
            if (reference.Closed && Math.Abs(delta) > reference.Length * .5)
            {
                wrap = delta < 0 ? 1 : -1;
                delta += wrap * reference.Length;
            }
            double interval = (now - previousTime) / 1000.0;
            double maxMove = Math.Max(speed, previousSpeed) * interval * 1.8 + 3;
            bool continuous = tracking && position.Session == previousSession && interval > 0 && interval <= .45 &&
                Math.Abs(delta) <= maxMove;
            double from = previousStation;
            int fromLap = lap;
            previousStation = station;
            previousTime = now;
            previousSpeed = speed;
            previousSession = position.Session;
            tracking = true;
            if (!continuous)
            {
                lap = 0;
                for (int i = 0; i < warnedLap.Length; i++) warnedLap[i] = int.MinValue;
                return false;
            }
            lap += wrap;
            if (delta <= 0 || speed < 4) return true;

            double ahead = (lap - fromLap) * reference.Length + station + speed * Lead;
            PedalPoint[] points = reference.Points;
            int first = 0;
            while (first < points.Length && points[first].Station <= from) first++;
            for (int j = first; j < first + points.Length; j++)
            {
                bool nextLap = j >= points.Length;
                if (nextLap && !reference.Closed) break;
                int i = j % points.Length, targetLap = fromLap + (nextLap ? 1 : 0);
                PedalPoint point = points[i];
                double target = point.Station + (nextLap ? reference.Length : 0);
                if (target > ahead) break;
                if (!Enabled(point.Action) || targetLap <= warnedLap[i]) continue;
                warnedLap[i] = targetLap;
                if (point.Action != PedalAction.BrakeOn || !(frame.Brake >= .08))
                    due.Add(point.Action);
            }
            return true;
        }
    }

    internal sealed class CueSound : IDisposable
    {
        private const int Rate = 22050;
        private readonly MemoryStream wave;
        private readonly SoundPlayer player;
        internal readonly int Milliseconds;

        internal CueSound(CueTone tone)
        {
            Milliseconds = tone == CueTone.Double ? 140 : tone == CueTone.Tick ? 55 : 110;
            wave = CreateWave(tone, Milliseconds);
            player = new SoundPlayer(wave);
            player.Load();
        }

        internal static string Name(CueTone tone)
        {
            switch (tone)
            {
                case CueTone.Low: return Ui.T("Низкий", "Low");
                case CueTone.Tick: return Ui.T("Щелчок", "Click");
                case CueTone.Double: return Ui.T("Двойной", "Double");
                default: return Ui.T("Высокий", "High");
            }
        }

        internal void Play() { player.Play(); }

        private static MemoryStream CreateWave(CueTone tone, int milliseconds)
        {
            int samples = Rate * milliseconds / 1000;
            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + samples * 2);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(Rate);
                writer.Write(Rate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(samples * 2);
                for (int i = 0; i < samples; i++)
                {
                    double time = i / (double)Rate;
                    double frequency = tone == CueTone.Low ? 500 : tone == CueTone.Tick ? 1560 : 940;
                    double envelope = Math.Min(1, Math.Min(i, samples - 1 - i) / 180.0);
                    if (tone == CueTone.Tick) envelope *= Math.Exp(-55 * time);
                    if (tone == CueTone.Double)
                    {
                        double pulse = time < .08 ? time : time - .08;
                        envelope *= Math.Max(0, Math.Min(1, Math.Min(pulse, .052 - pulse) / .006));
                        frequency = 780;
                    }
                    writer.Write((short)(14000 * envelope * Math.Sin(2 * Math.PI * frequency * time)));
                }
            }
            stream.Position = 0;
            return stream;
        }

        public void Dispose()
        {
            player.Stop();
            player.Dispose();
            wave.Dispose();
        }
    }
}
