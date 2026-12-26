using System;
using System.Diagnostics;

namespace LapDance
{
    internal sealed class RaceReplay
    {
        internal const double HistorySeconds = 4;
        internal const double SteeringRange = 180;

        internal sealed class Car
        {
            internal const int HistorySteps = 120;
            internal readonly Lap Lap;
            internal readonly double[] Gas = new double[HistorySteps + 1];
            internal readonly double[] Brake = new double[HistorySteps + 1];
            internal readonly double[] Handbrake = new double[HistorySteps + 1];
            internal readonly double[] Wheel = new double[HistorySteps + 1];
            internal int Count;
            internal Sample Position;
            internal double Speed, Rpm, Steering, Gear, HistoryWidth;
            private object lastTelemetry;
            internal bool HasWheel { get { return Lap.Has(Signal.Steering); } }
            internal bool Finished { get { return Position.Time >= Lap.Duration; } }

            internal Car(Lap lap) { Lap = lap; }

            internal void Read(double elapsed)
            {
                double time = Math.Min(elapsed, Lap.Duration);
                object telemetry = Lap.IsRally ? (object)Lap.Ngp : Lap.Telemetry;
                if (Count != 0 && Position.Time == time && lastTelemetry == telemetry) return;
                lastTelemetry = telemetry;
                Position = Lap.AtTime(time);
                Speed = Lap.SignalAt(Position, Signal.Speed);
                Rpm = Lap.SignalAt(Position, Signal.Rpm);
                Steering = Lap.SignalAt(Position, Signal.Steering);
                Gear = Lap.SignalAt(Position, Signal.Gear);
                double range = Lap.IsRally ? 1 : SteeringRange;
                double start = Math.Max(0, time - HistorySeconds);
                HistoryWidth = (time - start) / HistorySeconds;
                int intervals = (int)Math.Ceiling(HistoryWidth * HistorySteps);
                Count = intervals + 1;
                for (int i = 0; i < Count; i++)
                {
                    double t = intervals == 0 ? time : start + (time - start) * i / intervals;
                    Sample frame = Lap.AtTime(t);
                    Gas[i] = Lap.SignalAt(frame, Signal.Throttle);
                    Brake[i] = Lap.SignalAt(frame, Signal.Brake);
                    if (Lap.Has(Signal.Handbrake)) Handbrake[i] = Lap.SignalAt(frame, Signal.Handbrake);
                    if (HasWheel) Wheel[i] = (Values.Clamp(Lap.SignalAt(frame, Signal.Steering) / range, -1, 1) + 1) / 2;
                }
            }
        }

        private readonly Stopwatch clock = new Stopwatch();
        private double origin;
        internal readonly Car A, B;
        internal readonly double Duration;
        internal double Elapsed { get; private set; }
        internal double Rate { get; private set; }
        internal bool Playing { get { return clock.IsRunning; } }
        internal bool HasReference { get { return B != null; } }

        internal RaceReplay(Comparison data)
        {
            A = new Car(data.A);
            if (data.HasReference) B = new Car(data.B);
            Duration = HasReference ? Math.Max(A.Lap.Duration, B.Lap.Duration) : A.Lap.Duration;
            Rate = 1;
            Seek(0);
        }

        internal double Gap
        {
            get
            {
                if (!HasReference || A.Lap.HasWorld) return double.NaN;
                if (A.Finished && B.Finished) return A.Lap.Duration - B.Lap.Duration;
                double station = Math.Min(A.Position.Distance, B.Position.Distance);
                return A.Lap.At(station).Time - B.Lap.At(station).Time;
            }
        }

        internal void Play()
        {
            if (Playing) return;
            if (Elapsed >= Duration) Seek(0);
            clock.Restart();
        }

        internal void Pause()
        {
            Advance();
            clock.Reset();
            origin = Elapsed;
        }

        internal void Seek(double seconds)
        {
            SetFrame(seconds);
            origin = Elapsed;
            if (Playing && Elapsed < Duration) clock.Restart();
            else clock.Reset();
        }

        internal void SetRate(double rate)
        {
            bool resume = Playing;
            Pause();
            Rate = rate;
            if (resume && Elapsed < Duration) Play();
        }

        internal void Advance()
        {
            if (!Playing) return;
            SetFrame(origin + clock.Elapsed.TotalSeconds * Rate);
            if (Elapsed >= Duration) clock.Reset();
        }

        private void SetFrame(double seconds)
        {
            Elapsed = Values.Clamp(seconds, 0, Duration);
            RefreshInputs();
        }

        internal void RefreshInputs()
        {
            A.Read(Elapsed);
            if (HasReference) B.Read(Elapsed);
        }
    }
}
