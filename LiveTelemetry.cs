using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LapDance
{
    internal struct LiveLapPosition
    {
        internal readonly string Layout;
        internal readonly int Session;
        internal readonly double Fraction, Length;
        internal readonly bool OnCourse;

        internal LiveLapPosition(string layout, int session, double fraction, double length, bool onCourse)
        {
            Layout = layout;
            Session = session;
            Fraction = fraction;
            Length = length;
            OnCourse = onCourse;
        }
    }

    internal sealed class LiveFrame
    {
        internal readonly double Speed, Rpm, Gas, Brake, Clutch, Steering;
        internal readonly int Gear;
        internal readonly LiveLapPosition Position;
        internal readonly AxleSlip Slip;
        internal const int NoGear = int.MinValue;

        internal LiveFrame(double speed, double rpm, int gear, double gas, double brake, double clutch, double steering,
            bool steeringInDegrees, LiveLapPosition position = default(LiveLapPosition), AxleSlip slip = default(AxleSlip))
        {
            Position = position;
            Slip = slip;
            Speed = Number(Math.Abs(speed), 0, 1000);
            Rpm = Number(rpm, 0, 50000);
            Gear = gear >= -1 && gear <= 14 ? gear : NoGear;
            Gas = Pedal(gas); Brake = Pedal(brake); Clutch = Pedal(clutch);
            Steering = steeringInDegrees ? Number(steering, -1500, 1500) : Number(steering, -1.02, 1.02);
        }

        private static double Number(double value, double low, double high)
        {
            return value >= low && value <= high ? value : double.NaN;
        }

        private static double Pedal(double value)
        {
            return value >= -.02 && value <= 1.02 ? Values.Clamp(value, 0, 1) : double.NaN;
        }

        internal string Packet(RunFormat game, bool includeSlip = false)
        {
            string slip = includeSlip && Slip.Supported ? "," + Number(Slip.Front) + "," + Number(Slip.Rear) : "";
            return "[" + ((int)game).ToString(CultureInfo.InvariantCulture) + "," + Number(Speed) + "," + Number(Rpm) + "," +
                (Gear == NoGear ? "null" : Gear.ToString(CultureInfo.InvariantCulture)) + "," + Number(Gas) + "," + Number(Brake) + "," +
                Number(Clutch) + "," + Number(Steering) + slip + "]\n";
        }

        internal static string Waiting(RunFormat game)
        {
            return "[" + ((int)game).ToString(CultureInfo.InvariantCulture) + ",null,null,null,null,null,null,null]\n";
        }

        private static string Number(double value)
        {
            return double.IsNaN(value) ? "null" : value.ToString("0.####", CultureInfo.InvariantCulture);
        }
    }

    internal struct AxleSlip
    {
        // The iRacing MX-5 wheelbase is 2311 mm. Use the nominal weight split of
        // its fixed setup and Mazda's production ND rack ratio as estimates.
        private const double Wheelbase = 2.311, FrontWeightShare = .528, SteeringRatio = 15.5;
        private const double Degrees = 180 / Math.PI;
        internal readonly bool Supported;
        internal readonly double Front, Rear;

        private AxleSlip(double front, double rear)
        {
            Supported = true;
            Front = front;
            Rear = rear;
        }

        internal static AxleSlip MazdaMx5(double forward, double lateral, double yawRate, double steeringWheel)
        {
            if (!(forward >= 3 && forward <= 100 && Math.Abs(lateral) <= 100 && Math.Abs(yawRate) <= 10))
                return new AxleSlip(double.NaN, double.NaN);

            // Bicycle model. The yaw term transports velocity to each axle's
            // center before comparing its direction with the wheel heading.
            double frontDirection = Math.Atan2(lateral + yawRate * Wheelbase * (1 - FrontWeightShare), forward);
            double rearDirection = Math.Atan2(lateral - yawRate * Wheelbase * FrontWeightShare, forward);
            double front = Math.Abs(steeringWheel) <= 16
                ? (steeringWheel / SteeringRatio - frontDirection) * Degrees : double.NaN;
            return new AxleSlip(front, -rearDirection * Degrees);
        }
    }

    internal interface ILiveSource : IDisposable
    {
        LiveFrame Read();
    }

    internal static class LiveSources
    {
        internal static string Name(RunFormat game)
        {
            switch (game)
            {
                case RunFormat.IRacing: return "iRacing";
                case RunFormat.Rbr: return "Richard Burns Rally / RSF";
                case RunFormat.AssettoCorsa: return "Assetto Corsa";
                case RunFormat.LiveForSpeed: return "Live for Speed";
                default: throw new ArgumentOutOfRangeException("game");
            }
        }

        internal static int DefaultPort(RunFormat game)
        {
            if (game == RunFormat.Rbr) return 6776;
            if (game == RunFormat.LiveForSpeed) return 30000;
            return 0;
        }

        internal static ILiveSource Open(RunFormat game, int port)
        {
            switch (game)
            {
                case RunFormat.IRacing: return new IRacingLive();
                case RunFormat.AssettoCorsa: return new AssettoLive();
                case RunFormat.Rbr:
                case RunFormat.LiveForSpeed: return new UdpTelemetry(game, port);
                default: throw new ArgumentOutOfRangeException("game");
            }
        }
    }

    internal abstract class SharedTelemetry : ILiveSource
    {
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly string name;
        private MemoryMappedViewAccessor view;
        private long retryAt, lastUpdate;
        private int? lastTick;

        protected SharedTelemetry(string name) { this.name = name; }

        protected static MemoryMappedViewAccessor OpenView(string name)
        {
            try
            {
                using (var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read))
                    return map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            }
            catch (FileNotFoundException) { return null; }
        }

        public LiveFrame Read()
        {
            long now = watch.ElapsedMilliseconds;
            if (view == null)
            {
                if (now < retryAt) return null;
                retryAt = now + 800;
                view = OpenView(name);
                if (view == null) return null;
                lastUpdate = now;
                ResetPage();
            }
            int tick;
            LiveFrame frame = ReadPage(view, out tick);
            if (frame != null && lastTick != tick)
            {
                bool ready = lastTick.HasValue;
                lastTick = tick;
                lastUpdate = now;
                return ready ? frame : null;
            }
            // A reader can hold the last page alive after the simulator exits.
            if (now - lastUpdate > 2000) Dispose();
            return null;
        }

        protected abstract LiveFrame ReadPage(MemoryMappedViewAccessor bytes, out int tick);
        protected virtual void ResetPage() { }

        public virtual void Dispose()
        {
            if (view != null) view.Dispose();
            view = null;
            lastTick = null;
        }
    }

    internal sealed class IRacingLive : SharedTelemetry
    {
        private readonly byte[] nameBytes = new byte[32];
        private int variableOffset, variableCount, stride;
        private int speed, rpm, gear, gas, brake, clutch, steer, inCar, progress, pit, session, velocityX, velocityY, yawRate;
        private int? sessionInfoVersion;
        private byte[] sessionInfo = new byte[0];
        private string layout;
        private double length;
        private bool mazdaMx5;

        internal IRacingLive() : base(@"Local\IRSDKMemMapFileName") { }

        protected override void ResetPage()
        {
            variableOffset = -1;
            sessionInfoVersion = null;
            layout = null;
            length = 0;
            mazdaMx5 = false;
        }

        protected override LiveFrame ReadPage(MemoryMappedViewAccessor bytes, out int tick)
        {
            tick = 0;
            if (bytes.Capacity < 112 || bytes.ReadInt32(0) < 2 || (bytes.ReadInt32(4) & 1) == 0) return null;
            int columns = bytes.ReadInt32(24), table = bytes.ReadInt32(28), buffers = bytes.ReadInt32(32), width = bytes.ReadInt32(36);
            if (columns < 1 || columns > 8192 || table < 112 || table + columns * 144L > bytes.Capacity ||
                buffers < 1 || buffers > 4 || width < 4 || width > bytes.Capacity) return null;
            if (table != variableOffset || columns != variableCount || width != stride)
                ReadColumns(bytes, table, columns, width);

            if (speed < 0 && rpm < 0) return null;
            int newest = 48;
            tick = bytes.ReadInt32(newest);
            for (int i = 1; i < buffers; i++)
            {
                int header = 48 + i * 16, candidate = bytes.ReadInt32(header);
                if (unchecked(candidate - tick) > 0) { newest = header; tick = candidate; }
            }
            int start = bytes.ReadInt32(newest + 4);
            if (start < 112 || start + (long)stride > bytes.Capacity) return null;
            bool driving = inCar >= 0 && bytes.ReadByte(start + inCar) != 0;
            if (inCar >= 0 && !driving) return null;
            ReadSessionInfo(bytes);
            var position = new LiveLapPosition(layout, session < 0 ? -1 : bytes.ReadInt32(start + session),
                Float(bytes, start, progress), length, driving && (pit < 0 || bytes.ReadByte(start + pit) == 0));
            double steering = Float(bytes, start, steer);
            AxleSlip slip = mazdaMx5
                ? AxleSlip.MazdaMx5(Float(bytes, start, velocityX), Float(bytes, start, velocityY), Float(bytes, start, yawRate), steering)
                : default(AxleSlip);
            var frame = new LiveFrame(Float(bytes, start, speed) * 3.6, Float(bytes, start, rpm),
                gear < 0 ? LiveFrame.NoGear : bytes.ReadInt32(start + gear), Float(bytes, start, gas), Float(bytes, start, brake),
                1 - Float(bytes, start, clutch), steering * 180 / Math.PI, true, position, slip);
            return bytes.ReadInt32(newest) == tick && bytes.ReadInt32(newest + 4) == start ? frame : null;
        }

        private void ReadSessionInfo(MemoryMappedViewAccessor bytes)
        {
            int version = bytes.ReadInt32(12);
            if (sessionInfoVersion == version) return;
            layout = null;
            length = 0;
            mazdaMx5 = false;
            int size = bytes.ReadInt32(16), offset = bytes.ReadInt32(20);
            if (offset < 112 || size <= 0 || size > 8 * 1024 * 1024 || offset + (long)size > bytes.Capacity) return;
            if (sessionInfo.Length < size) sessionInfo = new byte[size];
            bytes.ReadArray(offset, sessionInfo, 0, size);
            if (bytes.ReadInt32(12) != version) return;

            int end = Array.IndexOf(sessionInfo, (byte)0, 0, size);
            string yaml = Encoding.UTF8.GetString(sessionInfo, 0, end < 0 ? size : end);
            var info = IbtFile.ParseWeekendInfo(yaml);
            int id;
            int.TryParse(TrackElevation.Field(info, "TrackID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
            layout = OfficialTrackMaps.PathForId(id) ?? TrackElevation.TrackKey(TrackElevation.Field(info, "TrackName"));
            length = TrackElevation.NominalLength(info);
            mazdaMx5 = IsMazdaMx5(yaml);
            if (layout != null) sessionInfoVersion = version;
        }

        private static bool IsMazdaMx5(string yaml)
        {
            using (var rows = new StringReader(yaml))
            {
                string line;
                while ((line = rows.ReadLine()) != null && line.TrimEnd() != "DriverInfo:") { }
                int player = -1, car = -1;
                while ((line = rows.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (!char.IsWhiteSpace(line[0])) break;
                    string field = line.Trim();
                    if (field.StartsWith("DriverCarIdx:", StringComparison.Ordinal))
                    {
                        if (!int.TryParse(field.Substring(13), NumberStyles.Integer, CultureInfo.InvariantCulture, out player))
                            return false;
                    }
                    else if (field.StartsWith("- CarIdx:", StringComparison.Ordinal))
                    {
                        if (!int.TryParse(field.Substring(9), NumberStyles.Integer, CultureInfo.InvariantCulture, out car))
                            car = -1;
                    }
                    else if (player >= 0 && car == player && field.StartsWith("CarID:", StringComparison.Ordinal))
                        return field.Substring(6).Trim() == "67"; // Global Mazda MX-5 Cup (mx5/mx52016).
                }
            }
            return false;
        }

        private void ReadColumns(MemoryMappedViewAccessor bytes, int table, int count, int width)
        {
            speed = rpm = gear = gas = brake = clutch = steer = inCar = progress = pit = session = -1;
            velocityX = velocityY = yawRate = -1;
            int rawGas = -1, rawBrake = -1, rawClutch = -1;
            for (int i = 0; i < count; i++)
            {
                long position = table + i * 144L;
                int type = bytes.ReadInt32(position), offset = bytes.ReadInt32(position + 4);
                if (offset < 0 || offset > width - (type == 1 ? 1 : 4) || bytes.ReadInt32(position + 8) != 1) continue;
                bytes.ReadArray(position + 16, nameBytes, 0, nameBytes.Length);
                string name = Encoding.ASCII.GetString(nameBytes).TrimEnd('\0');
                if (type == 1 && name == "IsOnTrackCar") inCar = offset;
                else if (type == 1 && name == "OnPitRoad") pit = offset;
                else if (type == 2 && name == "Gear") gear = offset;
                else if (type == 2 && name == "SessionNum") session = offset;
                else if (type == 4)
                {
                    switch (name)
                    {
                        case "Speed": speed = offset; break;
                        case "RPM": rpm = offset; break;
                        case "Throttle": gas = offset; break;
                        case "Brake": brake = offset; break;
                        case "Clutch": clutch = offset; break;
                        case "ThrottleRaw": rawGas = offset; break;
                        case "BrakeRaw": rawBrake = offset; break;
                        case "ClutchRaw": rawClutch = offset; break;
                        case "SteeringWheelAngle": steer = offset; break;
                        case "VelocityX": velocityX = offset; break;
                        case "VelocityY": velocityY = offset; break;
                        case "YawRate": yawRate = offset; break;
                        case "LapDistPct": progress = offset; break;
                    }
                }
            }
            if (rawGas >= 0) gas = rawGas;
            if (rawBrake >= 0) brake = rawBrake;
            if (rawClutch >= 0) clutch = rawClutch;
            variableOffset = table; variableCount = count; stride = width;
        }

        private static double Float(MemoryMappedViewAccessor bytes, int row, int offset)
        {
            return offset < 0 ? double.NaN : bytes.ReadSingle(row + offset);
        }
    }

    internal sealed class AssettoLive : SharedTelemetry
    {
        private MemoryMappedViewAccessor graphics;
        internal AssettoLive() : base(@"Local\acpmf_physics") { }

        protected override LiveFrame ReadPage(MemoryMappedViewAccessor bytes, out int tick)
        {
            tick = 0;
            if (bytes.Capacity < 32) return null;
            if (graphics == null) graphics = OpenView(@"Local\acpmf_graphics");
            if (graphics == null || graphics.Capacity < 8) return null;
            int status = graphics.ReadInt32(4);
            if (status != 1 && status != 2) return null;
            tick = bytes.ReadInt32(0);
            const int clutch = 364;
            double clutchPedal = bytes.Capacity >= clutch + 4 ? 1 - bytes.ReadSingle(clutch) : double.NaN;
            var data = new LiveFrame(bytes.ReadSingle(28), bytes.ReadInt32(20), bytes.ReadInt32(16) - 1,
                bytes.ReadSingle(4), bytes.ReadSingle(8), clutchPedal, bytes.ReadSingle(24), false);
            return bytes.ReadInt32(0) == tick ? data : null;
        }

        public override void Dispose()
        {
            if (graphics != null) graphics.Dispose();
            graphics = null;
            base.Dispose();
        }
    }

    internal sealed class UdpTelemetry : ILiveSource
    {
        private readonly Socket socket;
        private readonly RunFormat game;
        private readonly byte[] buffer = new byte[2048];
        private EndPoint sender = new IPEndPoint(IPAddress.Loopback, 0);

        internal UdpTelemetry(RunFormat game, int port)
        {
            this.game = game;
            socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                socket.ExclusiveAddressUse = true;
                socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
                socket.Blocking = false;
            }
            catch { socket.Dispose(); throw; }
        }

        public LiveFrame Read()
        {
            LiveFrame latest = null;
            for (int i = 0; i < 128 && socket.Poll(0, SelectMode.SelectRead); i++)
            {
                int length;
                try { length = socket.ReceiveFrom(buffer, ref sender); }
                catch (SocketException error)
                {
                    if (error.SocketErrorCode == SocketError.WouldBlock) break;
                    if (error.SocketErrorCode == SocketError.MessageSize) continue;
                    throw;
                }
                LiveFrame sample = game == RunFormat.LiveForSpeed ? OutGauge(buffer, length) : Ngp(buffer, length);
                if (sample != null && !double.IsNaN(sample.Speed)) latest = sample;
            }
            return latest;
        }

        // OutGauge, documented in the LFS InSim.txt. The trailing ID is optional.
        internal static LiveFrame OutGauge(byte[] packet, int length)
        {
            if (length != 92 && length != 96) return null;
            return new LiveFrame(F(packet, 12) * 3.6, F(packet, 16), packet[10] - 1,
                F(packet, 48), F(packet, 52), F(packet, 56), double.NaN, false);
        }

        // Older 664-byte and newer 680-byte NGP packets share the same control and engine offsets.
        internal static LiveFrame Ngp(byte[] packet, int length)
        {
            if (length < 664) return null;
            return new LiveFrame(F(packet, 60), F(packet, 136), BitConverter.ToInt32(packet, 44) - 1,
                F(packet, 28), F(packet, 32), F(packet, 40), F(packet, 24), false);
        }

        private static float F(byte[] data, int offset) { return BitConverter.ToSingle(data, offset); }

        public void Dispose() { socket.Dispose(); }
    }
}
