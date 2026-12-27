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
            private const int MaxHistorySamples = 2048;
            internal readonly Lap Lap;
            internal double[] HistoryTime = new double[256];
            internal double[] Gas = new double[256], Brake = new double[256], Handbrake = new double[256], Wheel = new double[256];
            internal int Count;
            internal Sample Position;
            internal double Speed, Rpm, Steering, Gear;
            private double lastInputTime;
            private object lastTelemetry;
            internal bool HasWheel { get { return Lap.Has(Signal.Steering); } }
            internal bool Finished { get { return Position.Time >= Lap.Duration; } }

            internal Car(Lap lap) { Lap = lap; }

            internal void Move(double elapsed)
            {
                double time = Math.Min(elapsed, Lap.Duration);
                if (Count == 0 || Position.Time != time) Position = Lap.AtTime(time);
            }

            internal bool ReadInputs()
            {
                double time = Position.Time;
                object telemetry = Lap.IsRally ? (object)Lap.Ngp : Lap.Telemetry;
                if (Count != 0 && lastInputTime == time && lastTelemetry == telemetry) return false;
                lastInputTime = time;
                lastTelemetry = telemetry;
                Speed = Lap.SignalAt(Position, Signal.Speed);
                Rpm = Lap.SignalAt(Position, Signal.Rpm);
                Steering = Lap.SignalAt(Position, Signal.Steering);
                Gear = Lap.SignalAt(Position, Signal.Gear);
                double start = Math.Max(Lap.Samples[0].Time, time - HistorySeconds);
                ReadHistory(start, time);
                return true;
            }

            private void ReadHistory(double start, double end)
            {
                NgpTelemetry log = Lap.IsRally ? Lap.Ngp : null;
                int first = Boundary(start, log, true), stop = Boundary(end, log, false);
                int stride = Math.Max(1, (stop - first + MaxHistorySamples - 1) / MaxHistorySamples);
                if (first % stride != 0) first += stride - first % stride;
                int inside = first < stop ? (stop - first - 1) / stride + 1 : 0;
                int needed = inside + (start < end ? 2 : 1);
                if (needed > HistoryTime.Length)
                {
                    int capacity = Math.Max(needed, HistoryTime.Length * 2);
                    Array.Resize(ref HistoryTime, capacity);
                    Array.Resize(ref Gas, capacity);
                    Array.Resize(ref Brake, capacity);
                    Array.Resize(ref Handbrake, capacity);
                    Array.Resize(ref Wheel, capacity);
                }
                Count = 0;
                bool wheel = HasWheel, handbrake = Lap.Has(Signal.Handbrake);
                double range = Lap.IsRally ? 1 : SteeringRange;
                // Anchor interior vertices to source timestamps and interpolate the two moving window edges.
                if (start < end) Append(Lap.AtTime(start), wheel, handbrake, range);
                for (int i = first; i < stop; i += stride)
                    Append(log == null ? Lap.Samples[i] : new Sample { Time = log.TimeAt(i) }, wheel, handbrake, range);
                Append(Position, wheel, handbrake, range);
            }

            private int Boundary(double time, NgpTelemetry log, bool strict)
            {
                int low = 0, high = log == null ? Lap.Samples.Length : log.FrameCount;
                while (low < high)
                {
                    int mid = low + (high - low) / 2;
                    double stamp = log == null ? Lap.Samples[mid].Time : log.TimeAt(mid);
                    if (stamp < time || (strict && stamp == time)) low = mid + 1;
                    else high = mid;
                }
                return low;
            }

            private void Append(Sample frame, bool wheel, bool handbrake, double range)
            {
                int i = Count++;
                HistoryTime[i] = frame.Time;
                Gas[i] = Lap.SignalAt(frame, Signal.Throttle);
                Brake[i] = Lap.SignalAt(frame, Signal.Brake);
                if (handbrake) Handbrake[i] = Lap.SignalAt(frame, Signal.Handbrake);
                if (wheel) Wheel[i] = (Values.Clamp(Lap.SignalAt(frame, Signal.Steering) / range, -1, 1) + 1) / 2;
            }
        }

        private readonly Stopwatch clock = new Stopwatch();
        private readonly Comparison data;
        private double origin;
        internal readonly Car A, B;
        internal readonly double Duration;
        internal double Elapsed { get; private set; }
        internal double Rate { get; private set; }
        internal bool Playing { get { return clock.IsRunning; } }
        internal bool HasReference { get { return B != null; } }

        internal RaceReplay(Comparison data)
        {
            this.data = data;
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
                if (!HasReference || (A.Lap.HasWorld && !data.Mixed)) return double.NaN;
                if (A.Finished && B.Finished) return A.Lap.Duration - B.Lap.Duration;
                double station = Math.Min(data.ReplayDistance(A.Lap, A.Position.Distance), data.ReplayDistance(B.Lap, B.Position.Distance));
                return A.Lap.At(data.NativeDistance(A.Lap, station)).Time - B.Lap.At(data.NativeDistance(B.Lap, station)).Time;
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

        internal void Advance(bool refreshInputs = true)
        {
            if (!Playing) return;
            SetFrame(origin + clock.Elapsed.TotalSeconds * Rate, refreshInputs);
            if (Elapsed >= Duration) clock.Reset();
        }

        private void SetFrame(double seconds, bool refreshInputs = true)
        {
            Elapsed = Values.Clamp(seconds, 0, Duration);
            A.Move(Elapsed);
            if (HasReference) B.Move(Elapsed);
            if (refreshInputs)
            {
                A.ReadInputs();
                if (HasReference) B.ReadInputs();
            }
        }
    }
}
