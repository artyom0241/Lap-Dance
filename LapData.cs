using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace LapDance
{
    internal static class Values
    {
        internal static double Clamp(double value, double min, double max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        internal static double Angle(double value)
        {
            return Math.Atan2(Math.Sin(value), Math.Cos(value));
        }

        internal static string LapTime(double seconds)
        {
            if (double.IsNaN(seconds)) return "—";
            long milliseconds = (long)Math.Round(seconds * 1000);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}{2}{3:000}", milliseconds / 60000, milliseconds / 1000 % 60,
                Ui.Culture.NumberFormat.NumberDecimalSeparator, milliseconds % 1000);
        }

        internal static string Number(double value, int decimals)
        {
            return double.IsNaN(value) ? "—" : value.ToString("F" + decimals, Ui.Culture);
        }

        internal static string Gear(double value)
        {
            return value == Lap.UnknownGear ? "—" : value == -1 ? "R" : value == 0 ? "N" : Number(value, 0);
        }

        internal static string Signed(double value, int decimals)
        {
            if (double.IsNaN(value)) return "—";
            if (Math.Abs(value) < 0.5 * Math.Pow(10, -decimals)) return Number(0, decimals);
            return (value < 0 ? "−" : "+") + Number(Math.Abs(value), decimals);
        }

        internal static string LayoutLabel(string name)
        {
            string[] parts = name.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" · ", parts);
        }
    }

    internal sealed class Sector
    {
        internal double Start, End, Seconds;
        internal int Bins;
    }

    internal struct Sample
    {
        internal double Distance, Time, Lateral, Yaw, Pitch, Roll, Gas, Brake, X, Y, Z, Speed, Rpm, Steering, Handbrake;
        internal bool Jump;
        internal int Gear;
    }

    internal sealed class Lap
    {
        internal string FileName, Driver, Track, Car, TrackTitle;
        internal bool Optimal, FromIbt;
        internal bool RecordedRpm, RecordedSteering;
        internal const int UnknownGear = int.MinValue;
        internal IbtLap Telemetry;
        internal NgpTelemetry Ngp;
        internal int RallyMap = -1;
        internal RunFormat Format;
        internal bool HasWorld { get { return FromIbt || Format != RunFormat.IRacing; } }
        internal bool HasAuxiliaryTelemetry { get { return !HasWorld || IsRally; } }
        internal double OfficialTime;
        internal bool IsRally { get { return Format == RunFormat.Rbr; } }
        internal string FormatLabel { get { return Path.GetExtension(FileName).TrimStart('.').ToUpperInvariant(); } }
        internal string TelemetryFile { get { return IsRally ? (Ngp == null ? null : Ngp.FileName) : (Telemetry == null ? null : Telemetry.FileName); } }
        internal double Duration, Length;
        internal Sector[] Sectors;
        internal Sample[] Samples;

        // BLAP v3: 16-byte table at 0x5b0 followed by sector records and distance samples.
        // https://github.com/BoYanZh/GhostCarGenerator/blob/master/docs/iracing-v3-lap-format.md
        internal static Lap Read(string filename)
        {
            switch (Path.GetExtension(filename).ToLowerInvariant())
            {
                case ".ibt": return IbtRecording.Read(filename);
                case ".rpl": return RbrReplay.Read(filename);
                case ".acreplay": return CircuitReplay.ReadAssetto(filename);
                case ".raf": return CircuitReplay.ReadLfs(filename);
                case ".spr":
                case ".mpr": throw new InvalidDataException(Ui.T("Для Live for Speed выбери экспорт .raf из повтора.", "For Live for Speed, open a .raf export from the replay."));
            }
            const int table = 0x5b0;
            const int records = 0x5c0;
            const int sectorSize = 32;
            const int sampleSize = 28;
            using (FileStream stream = File.OpenRead(filename))
            using (BinaryReader reader = new BinaryReader(stream))
            {
                if (stream.Length < records || stream.Length > 32 * 1024 * 1024)
                    throw new InvalidDataException(Ui.T("Размер файла не соответствует формату BLAP/OLAP.", "The file size doesn't match the BLAP/OLAP format."));
                string magic = Encoding.ASCII.GetString(reader.ReadBytes(4));
                if (magic != "BLAP" && magic != "OLAP")
                    throw new InvalidDataException(Ui.T("Выбери файл круга iRacing с расширением .blap или .olap.", "Choose an iRacing .blap or .olap lap file."));
                if (reader.ReadInt32() != 3)
                    throw new InvalidDataException(Ui.T("Поддерживается версия 3 формата BLAP/OLAP.", "Lap Dance supports BLAP/OLAP version 3."));

                Lap lap = new Lap();
                lap.FileName = Path.GetFileName(filename);
                lap.Driver = ReadText(reader, 0x10, 64);
                lap.Car = ReadText(reader, 0x90, 64);
                lap.Track = ReadText(reader, 0x53e, 64);
                lap.Optimal = magic == "OLAP";
                if (string.IsNullOrWhiteSpace(lap.Track))
                    throw new InvalidDataException(Ui.T("В заголовке круга отсутствует конфигурация трассы.", "The lap header is missing the track configuration."));
                stream.Position = table + 4;
                lap.Duration = ReadNumber(reader);
                reader.ReadUInt32();
                int count = reader.ReadInt32();
                if (count < 1 || count > 128 || lap.Duration <= 0 || records + count * sectorSize > stream.Length)
                    throw new InvalidDataException(Ui.T("Повреждён заголовок секторов.", "The sector header is invalid."));

                lap.Sectors = new Sector[count];
                double expectedStart = 0, totalTime = 0;
                long bins = 0;
                for (int i = 0; i < count; i++)
                {
                    Sector sector = new Sector();
                    sector.Start = ReadNumber(reader);
                    sector.End = ReadNumber(reader);
                    sector.Bins = reader.ReadInt32();
                    double spacing = ReadNumber(reader);
                    reader.ReadSingle();
                    reader.ReadSingle();
                    sector.Seconds = ReadNumber(reader);
                    reader.ReadUInt32();

                    if (sector.Bins < 2 || sector.Seconds <= 0 || sector.End <= sector.Start || spacing <= 0 ||
                        Math.Abs(sector.Start - expectedStart) > 0.05 ||
                        Math.Abs((sector.Bins - 1L) * spacing - (sector.End - sector.Start)) > 0.12)
                        throw new InvalidDataException(Ui.T("Секторы содержат некорректную сетку дистанции.", "The sectors contain an invalid distance grid."));
                    bins += sector.Bins;
                    totalTime += sector.Seconds;
                    expectedStart = sector.End;
                    lap.Sectors[i] = sector;
                }
                if (stream.Position + bins * sampleSize != stream.Length || Math.Abs(lap.Duration - totalTime) > 0.06)
                    throw new InvalidDataException(Ui.T("Размер записи или время секторов не совпадает с заголовком круга.", "The recorded length or sector times don't match the lap header."));

                lap.Length = expectedStart;
                List<Sample> samples = new List<Sample>((int)bins - count + 1);
                double elapsed = 0;
                foreach (Sector sector in lap.Sectors)
                {
                    for (int i = 0; i < sector.Bins; i++)
                    {
                        Sample point = new Sample();
                        double sectorTime = ReadNumber(reader);
                        point.Lateral = ReadNumber(reader);
                        point.Yaw = ReadNumber(reader);
                        point.Pitch = ReadOptionalAngle(reader);
                        point.Roll = ReadOptionalAngle(reader);
                        reader.ReadSingle();
                        uint controls = reader.ReadUInt32();
                        if (Math.Abs(point.Lateral) > 1000 || sectorTime < -0.02 || sectorTime > sector.Seconds + 0.02)
                            throw new InvalidDataException(Ui.T("В записи обнаружена некорректная точка.", "The recording contains an invalid sample."));
                        point.Distance = sector.Start + (sector.End - sector.Start) * i / (sector.Bins - 1);
                        point.Time = elapsed + sectorTime;
                        point.Gas = (controls & 255) / 255.0;
                        point.Brake = ((controls >> 8) & 255) / 255.0;
                        // The lapfile byte uses 0=reverse, 1=neutral, 2=first.
                        point.Gear = (int)(controls >> 24) - 1;
                        // The boundary belongs to both sectors. Keep a single station.
                        if (i == 0 && samples.Count > 0) continue;
                        if (samples.Count > 0 && (samples[samples.Count - 1].Time >= point.Time || samples[samples.Count - 1].Distance >= point.Distance))
                            throw new InvalidDataException(Ui.T("Время и дистанция в записи должны возрастать.", "Time and distance must increase in the recording."));
                        samples.Add(point);
                    }
                    elapsed += sector.Seconds;
                }
                lap.Samples = samples.ToArray();
                if (Math.Abs(lap.Samples[0].Time) > 0.06 || Math.Abs(lap.Samples[lap.Samples.Length - 1].Time - lap.Duration) > 0.06)
                    throw new InvalidDataException(Ui.T("Файл не содержит полного круга от старта до финиша.", "The file doesn't contain a complete lap."));
                lap.Samples[0].Time = 0;
                lap.Samples[lap.Samples.Length - 1].Time = lap.Duration;
                return lap;
            }
        }

        private static float ReadOptionalAngle(BinaryReader reader)
        {
            float angle = reader.ReadSingle();
            return float.IsNaN(angle) || float.IsInfinity(angle) ? 0 : angle;
        }

        private static float ReadNumber(BinaryReader reader)
        {
            float number = reader.ReadSingle();
            if (float.IsNaN(number) || float.IsInfinity(number))
                throw new InvalidDataException(Ui.T("В записи есть недопустимое числовое значение.", "The recording contains an invalid number."));
            return number;
        }

        private static string ReadText(BinaryReader reader, int position, int length)
        {
            reader.BaseStream.Position = position;
            return ReadText(reader.ReadBytes(length), 0, length);
        }

        internal static string ReadText(byte[] bytes, int offset, int length)
        {
            byte[] data = new byte[length];
            Array.Copy(bytes, offset, data, 0, length);
            int end = Array.IndexOf(data, (byte)0);
            if (end < 0) end = data.Length;
            try { return new UTF8Encoding(false, true).GetString(data, 0, end).Trim(); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(1252).GetString(data, 0, end).Trim(); }
        }

        internal Sample At(double distance)
        {
            return Interpolate(Samples, distance, false);
        }

        internal Sample AtTime(double time)
        {
            return Interpolate(Samples, time, true);
        }

        internal static Sample Interpolate(Sample[] samples, double value, bool byTime)
        {
            int low = 0, high = samples.Length - 1;
            if (value <= (byTime ? samples[low].Time : samples[low].Distance)) return samples[low];
            if (value >= (byTime ? samples[high].Time : samples[high].Distance)) return samples[high];
            while (high - low > 1)
            {
                int mid = (low + high) / 2;
                double key = byTime ? samples[mid].Time : samples[mid].Distance;
                if (key <= value) low = mid;
                else high = mid;
            }
            Sample a = samples[low], b = samples[high];
            if (value == (byTime ? a.Time : a.Distance)) return a;
            double t = byTime ? (value - a.Time) / (b.Time - a.Time) : (value - a.Distance) / (b.Distance - a.Distance);
            Sample spatial = b.Jump && t < 1 ? a : b;
            double xy = b.Jump ? (t < 1 ? 0 : 1) : t;
            return new Sample
            {
                X = a.X + (b.X - a.X) * xy, Y = a.Y + (b.Y - a.Y) * xy, Z = a.Z + (b.Z - a.Z) * xy,
                Speed = b.Jump ? spatial.Speed : a.Speed + (b.Speed - a.Speed) * t,
                Rpm = a.Rpm + (b.Rpm - a.Rpm) * t,
                Steering = a.Steering + (b.Steering - a.Steering) * t,
                Handbrake = a.Handbrake + (b.Handbrake - a.Handbrake) * t,
                Distance = byTime ? a.Distance + (b.Distance - a.Distance) * t : value,
                Time = byTime ? value : b.Jump && t > 0 ? double.NaN : a.Time + (b.Time - a.Time) * t,
                Lateral = a.Lateral + (b.Lateral - a.Lateral) * t,
                Yaw = a.Yaw + Values.Angle(b.Yaw - a.Yaw) * t,
                Pitch = a.Pitch + Values.Angle(b.Pitch - a.Pitch) * t,
                Roll = a.Roll + Values.Angle(b.Roll - a.Roll) * t,
                Gas = a.Gas + (b.Gas - a.Gas) * t,
                Brake = a.Brake + (b.Brake - a.Brake) * t,
                Gear = (t < 0.5 ? a : b).Gear
            };
        }

        internal bool Has(Signal channel)
        {
            if (channel == Signal.Speed) return true;
            if (FromIbt)
            {
                if (channel == Signal.Handbrake) return false;
                if (channel == Signal.Rpm) return RecordedRpm;
                if (channel == Signal.Steering) return RecordedSteering;
                return true;
            }
            if (IsRally) return Ngp != null && Ngp.Has(channel);
            if (HasWorld) return channel != Signal.Handbrake || Format == RunFormat.LiveForSpeed;
            if (channel == Signal.Rpm) return Telemetry != null && Telemetry.HasRpm;
            if (channel == Signal.Steering) return Telemetry != null && Telemetry.HasSteering;
            return channel != Signal.Handbrake;
        }

        internal double SignalAt(Sample sample, Signal channel, double estimatedSpeed = double.NaN)
        {
            if (double.IsNaN(sample.Time)) return double.NaN;
            if (IsRally)
            {
                double logged = Ngp == null ? double.NaN : Ngp.At(sample.Time, channel);
                return channel == Signal.Speed && double.IsNaN(logged) ? sample.Speed : logged;
            }
            switch (channel)
            {
                case Signal.Speed: return HasWorld ? sample.Speed : double.IsNaN(estimatedSpeed) ? EstimatedSpeed(sample.Distance) : estimatedSpeed;
                case Signal.Throttle: return sample.Gas;
                case Signal.Brake: return sample.Brake;
                case Signal.Gear: return sample.Gear == UnknownGear ? double.NaN : sample.Gear;
                case Signal.Rpm: return HasWorld ? sample.Rpm : Telemetry == null ? double.NaN : Telemetry.At(sample.Time, true);
                case Signal.Steering: return HasWorld ? sample.Steering : Telemetry == null ? double.NaN : Telemetry.At(sample.Time, false);
                case Signal.Handbrake: return HasWorld ? sample.Handbrake : double.NaN;
                default: return double.NaN;
            }
        }

        internal double EstimatedSpeed(double distance)
        {
            double left = Math.Max(0, distance - 6);
            double right = Math.Min(Length, distance + 6);
            double elapsed = At(right).Time - At(left).Time;
            return elapsed > 0 ? (right - left) / elapsed * 3.6 : 0;
        }
    }

    internal struct PairPoint
    {
        internal double Distance, SpeedA, SpeedB;
        internal Sample A, B;
        internal double Gap { get { return A.Time - B.Time; } }
        internal double Offset { get { return double.IsNaN(Gap) ? double.NaN : A.Lateral - B.Lateral; } }
    }

    internal sealed class Comparison
    {
        internal readonly Lap A, B;
        internal readonly double Length, Step;
        internal readonly PairPoint[] Points;
        internal readonly PointF[] Center, RouteA, RouteB;
        internal readonly TrackMap DetailedMap;
        private readonly WorldAxis world;
        internal readonly bool Mixed;
        internal readonly double PeakOffsetDistance, ClosureError;
        internal bool HasReference { get { return B != null; } }
        internal Lap RecordedLap { get { return A.FromIbt ? A : B != null && B.FromIbt ? B : null; } }
        internal Sector[] Sectors { get { return Mixed && A.FromIbt ? B.Sectors : A.Sectors; } }

        internal Comparison(Lap a, Lap b)
        {
            A = a;
            B = b;
            Mixed = b != null && a.Format == RunFormat.IRacing && b.Format == RunFormat.IRacing && a.FromIbt != b.FromIbt;
            if (b != null)
            {
                if (a.Format != b.Format || !SameLayout(a, b) ||
                    (a.HasWorld && b.HasWorld && RbrReplay.Planar(a.Samples[0], b.Samples[0]) > 100))
                    throw new InvalidDataException(Ui.T("Нужны два круга одной конфигурации трассы.", "Choose two laps from the same track configuration.") + "\n\nA: " + Values.LayoutLabel(a.Track) + "\nB: " + Values.LayoutLabel(b.Track));
                double tolerance = Math.Max(10, Math.Min(30, Math.Min(a.Length, b.Length) * .003));
                if (Mixed ? Math.Abs(a.Length - b.Length) > tolerance :
                    !a.HasWorld && (Math.Abs(a.Length - b.Length) > 1 || a.Sectors.Length != b.Sectors.Length))
                    throw new InvalidDataException(Ui.T("У кругов разные версии разметки трассы. Нужны круги с одной версии.", "The lap files use different versions of the track layout."));
                for (int i = 0; !Mixed && !a.HasWorld && i < a.Sectors.Length; i++)
                    if (Math.Abs(a.Sectors[i].End - b.Sectors[i].End) > 1)
                        throw new InvalidDataException(Ui.T("Границы секторов не совпадают. Нужны круги с одной версии трассы.", "The sector boundaries differ. Choose laps from the same version of the track."));
            }
            if (a.HasWorld && !Mixed) world = new WorldAxis(a, b);
            Lap ghost = Mixed ? (a.FromIbt ? b : a) : null;
            Length = Mixed ? ghost.Length : world != null ? world.Reference.Length : HasReference ? Math.Min(a.Length, b.Length) : a.Length;
            DetailedMap = Mixed ? TrackMap.ForMixedPair(ghost, RecordedLap) : TrackMap.ForLap(a);
            int intervals = Math.Max(2, Math.Min(10000, (int)Math.Ceiling(Length / 2)));
            Step = Length / intervals;
            Points = new PairPoint[intervals + 1];
            double peak = 0;
            for (int i = 0; i < Points.Length; i++)
            {
                PairPoint pair = At(i * Step);
                Points[i] = pair;
                if (HasReference && Math.Abs(pair.Offset) > peak)
                {
                    peak = Math.Abs(pair.Offset);
                    PeakOffsetDistance = pair.Distance;
                }
            }
            Center = new PointF[Points.Length];
            RouteA = new PointF[Points.Length];
            if (HasReference) RouteB = new PointF[Points.Length];
            if (Mixed) BuildMixedRoutes();
            else if (a.HasWorld)
            {
                for (int i = 0; i < Points.Length; i++)
                {
                    PairPoint p = Points[i];
                    RouteA[i] = World(p.A);
                    if (HasReference) RouteB[i] = World(p.B);
                    Center[i] = world.Reference == A ? RouteA[i] : RouteB[i];
                }
            }
            else if (DetailedMap == null) ClosureError = BuildMap();
            else BuildDetailedMap();
        }

        internal static PointF World(Sample point) { return new PointF((float)point.X, (float)point.Y); }

        private static bool SameLayout(Lap a, Lap b)
        {
            if (a.IsRally) return a.RallyMap == b.RallyMap;
            if (string.Equals(a.Track, b.Track, StringComparison.OrdinalIgnoreCase)) return true;
            if (a.Format != RunFormat.IRacing) return false;
            string key = TrackElevation.TrackKey(a.Track);
            return key != null && key == TrackElevation.TrackKey(b.Track);
        }

        private void BuildMixedRoutes()
        {
            for (int i = 0; i < Points.Length; i++)
            {
                PairPoint point = Points[i];
                Sample recorded = A.FromIbt ? point.A : point.B;
                Sample ghost = A.FromIbt ? point.B : point.A;
                PointF position = World(recorded), left;
                if (DetailedMap != null) DetailedMap.AtFraction(point.Distance / Length, out Center[i], out left);
                else
                {
                    Center[i] = position;
                    double station = recorded.Distance;
                    Sample before = RecordedLap.At(station - 6), after = RecordedLap.At(station + 6);
                    double dx = after.X - before.X, dy = after.Y - before.Y;
                    double span = Math.Sqrt(dx * dx + dy * dy);
                    left = span < .001 ? PointF.Empty : new PointF((float)(dy / span), (float)(-dx / span));
                }
                PointF reconstructed = Shift(Center[i], left.X, left.Y, ghost.Lateral);
                RouteA[i] = A.FromIbt ? position : reconstructed;
                RouteB[i] = A.FromIbt ? reconstructed : position;
            }
        }

        private void BuildDetailedMap()
        {
            for (int i = 0; i < Points.Length; i++)
            {
                PointF left;
                DetailedMap.At(Points[i].Distance, out Center[i], out left);
                RouteA[i] = Shift(Center[i], left.X, left.Y, Points[i].A.Lateral);
                if (HasReference) RouteB[i] = Shift(Center[i], left.X, left.Y, Points[i].B.Lateral);
            }
        }

        internal PairPoint At(double distance)
        {
            distance = Values.Clamp(distance, 0, Length);
            if (world != null) return world.At(distance);
            if (Mixed)
            {
                Sample a = A.At(NativeDistance(A, distance)), b = B.At(NativeDistance(B, distance));
                Sample gps = A.FromIbt ? a : b;
                gps.Lateral = double.NaN;
                if (DetailedMap != null)
                {
                    PointF center, left;
                    DetailedMap.AtFraction(distance / Length, out center, out left);
                    gps.Lateral = (gps.X - center.X) * left.X + (gps.Y - center.Y) * left.Y;
                }
                if (A.FromIbt) a = gps; else b = gps;
                return new PairPoint { Distance = distance, A = a, B = b, SpeedA = A.SignalAt(a, Signal.Speed), SpeedB = B.SignalAt(b, Signal.Speed) };
            }
            bool finish = distance >= Length;
            double distanceA = finish ? A.Length : distance;
            PairPoint point = new PairPoint { Distance = distance, A = A.At(distanceA), SpeedA = A.EstimatedSpeed(distanceA) };
            if (HasReference)
            {
                double distanceB = finish ? B.Length : distance;
                point.B = B.At(distanceB);
                point.SpeedB = B.EstimatedSpeed(distanceB);
            }
            return point;
        }

        internal double NativeDistance(Lap lap, double distance) { return Mixed ? distance / Length * lap.Length : distance; }
        internal double ReplayDistance(Lap lap, double distance) { return Mixed ? distance / lap.Length * Length : distance; }

        internal PointF ReplayPoint(Lap lap, Sample point, PointF[] route)
        {
            return lap.HasWorld ? World(point) : MapAt(route, ReplayDistance(lap, point.Distance));
        }

        internal PointF MapAt(PointF[] line, double distance)
        {
            double index = Values.Clamp(distance / Step, 0, line.Length - 1);
            int left = (int)Math.Floor(index), right = Math.Min(left + 1, line.Length - 1);
            double t = index - left;
            return new PointF((float)(line[left].X + (line[right].X - line[left].X) * t), (float)(line[left].Y + (line[right].Y - line[left].Y) * t));
        }

        private double BuildMap()
        {
            double[] headings = new double[Points.Length];
            for (int i = 0; i < Points.Length; i++)
            {
                int left = Math.Max(0, i - 1), right = Math.Min(Points.Length - 1, i + 1);
                double width = (right - left) * Step;
                double a = Points[i].A.Yaw - Math.Atan((Points[right].A.Lateral - Points[left].A.Lateral) / width);
                double middle = a;
                if (HasReference)
                {
                    double b = Points[i].B.Yaw - Math.Atan((Points[right].B.Lateral - Points[left].B.Lateral) / width);
                    middle += Values.Angle(b - a) / 2;
                }
                headings[i] = i == 0 ? middle : headings[i - 1] + Values.Angle(middle - headings[i - 1]);
            }
            double[] smooth = new double[headings.Length];
            int radius = Math.Min(12, Math.Max(1, (int)Math.Round(10 / Step)));
            for (int i = 0; i < smooth.Length; i++)
            {
                double sum = 0, weight = 0;
                for (int k = Math.Max(0, i - radius); k <= Math.Min(smooth.Length - 1, i + radius); k++)
                {
                    double w = radius + 1 - Math.Abs(k - i);
                    sum += headings[k] * w;
                    weight += w;
                }
                smooth[i] = sum / weight;
            }
            for (int i = 1; i < Center.Length; i++)
            {
                double angle = (smooth[i - 1] + smooth[i]) / 2;
                Center[i] = new PointF(Center[i - 1].X + (float)(Math.Cos(angle) * Step), Center[i - 1].Y - (float)(Math.Sin(angle) * Step));
            }
            PointF residual = Center[Center.Length - 1];
            for (int i = 0; i < Center.Length; i++)
            {
                float fraction = (float)i / (Center.Length - 1);
                Center[i] = new PointF(Center[i].X - residual.X * fraction, Center[i].Y - residual.Y * fraction);
                float nx = (float)-Math.Sin(smooth[i]);
                float ny = (float)-Math.Cos(smooth[i]);
                RouteA[i] = Shift(Center[i], nx, ny, Points[i].A.Lateral);
                if (HasReference) RouteB[i] = Shift(Center[i], nx, ny, Points[i].B.Lateral);
            }
            return Math.Sqrt(residual.X * residual.X + residual.Y * residual.Y);
        }

        private static PointF Shift(PointF point, float nx, float ny, double distance)
        {
            return new PointF(point.X + nx * (float)distance, point.Y + ny * (float)distance);
        }
    }

    internal sealed class Session : IDisposable
    {
        internal event Action ViewChanged;
        internal event Action CursorChanged;
        internal event Action FocusMap;
        internal event Action PreviewChanged;
        private readonly Control dispatcher;
        private readonly MethodInvoker dispatchHover;
        private bool pendingHover, hoverPosted, disposed;
        private double pendingDistance;
        private Point pendingMouse;
        private Func<Point, double> pendingTrackLookup;
        internal Comparison Data { get; private set; }
        internal double Start { get; private set; }
        internal double End { get; private set; }
        internal double Cursor { get; private set; }
        internal bool Pinned { get; private set; }
        internal PairPoint CursorPoint { get; private set; }
        internal bool HasPreview { get; private set; }
        internal double PreviewStart { get; private set; }
        internal double PreviewEnd { get; private set; }
        internal bool HasSection { get { return Data != null && End - Start < Data.Length - 0.1; } }

        internal Session(Control dispatcher)
        {
            this.dispatcher = dispatcher;
            dispatchHover = delegate {
                hoverPosted = false;
                FlushHover();
            };
        }

        internal void Replace(Comparison comparison)
        {
            pendingHover = false;
            HasPreview = false;
            Data = comparison;
            Start = 0;
            End = comparison == null ? 0 : comparison.Length;
            Cursor = comparison == null ? 0 : comparison.PeakOffsetDistance;
            CursorPoint = comparison == null ? default(PairPoint) : comparison.At(Cursor);
            Pinned = false;
            NotifyView(true);
        }

        internal void Point(double distance, bool pin)
        {
            if (Data == null || (Pinned && !pin)) return;
            pendingHover = false;
            distance = Values.Clamp(distance, 0, Data.Length);
            if (Math.Abs(distance - Cursor) < 0.001 && Pinned == pin) return;
            Cursor = distance;
            CursorPoint = Data.At(distance);
            Pinned = pin;
            if (CursorChanged != null) CursorChanged();
        }

        internal void Hover(double distance)
        {
            if (Data == null || Pinned) return;
            pendingDistance = distance;
            pendingTrackLookup = null;
            PostHover();
        }

        internal void Hover(Point mouse, Func<Point, double> trackLookup)
        {
            if (Data == null || Pinned) return;
            pendingMouse = mouse;
            pendingTrackLookup = trackLookup;
            PostHover();
        }

        private void PostHover()
        {
            if (disposed) return;
            pendingHover = true;
            if (hoverPosted || !dispatcher.IsHandleCreated) return;
            hoverPosted = true;
            dispatcher.BeginInvoke(dispatchHover);
        }

        internal void FlushHover()
        {
            if (!pendingHover || disposed) return;
            pendingHover = false;
            double distance = pendingTrackLookup == null ? pendingDistance : pendingTrackLookup(pendingMouse);
            if (distance >= 0) Point(distance, false);
        }

        internal void Unpin()
        {
            if (!Pinned) return;
            Pinned = false;
            if (CursorChanged != null) CursorChanged();
        }

        internal void Window(double left, double right, bool focusMap)
        {
            if (Data == null) return;
            pendingHover = false;
            HasPreview = false;
            double length = Data.Length;
            double width = Values.Clamp(right - left, Math.Min(30, length), length);
            Start = Values.Clamp(left, 0, length - width);
            End = Start + width;
            if (Cursor < Start || Cursor > End)
            {
                Cursor = (Start + End) / 2;
                CursorPoint = Data.At(Cursor);
                Pinned = false;
            }
            NotifyView(focusMap);
        }

        internal void Preview(double left, double right)
        {
            if (right <= left) { ClearPreview(); return; }
            if (HasPreview && PreviewStart == left && PreviewEnd == right) return;
            pendingHover = false;
            PreviewStart = left;
            PreviewEnd = right;
            HasPreview = true;
            if (PreviewChanged != null) PreviewChanged();
        }

        internal void ClearPreview()
        {
            if (!HasPreview) return;
            HasPreview = false;
            if (PreviewChanged != null) PreviewChanged();
        }

        internal void RefreshTelemetry() { NotifyView(false); }

        private void NotifyView(bool fit)
        {
            if (fit && FocusMap != null) FocusMap();
            if (ViewChanged != null) ViewChanged();
        }

        public void Dispose() { disposed = true; pendingHover = false; }
    }
}
