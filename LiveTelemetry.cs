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
    internal sealed class LiveFrame
    {
        internal readonly double Speed, Rpm, Gas, Brake, Clutch, Steering;
        internal readonly int Gear;
        internal const int NoGear = int.MinValue;

        internal LiveFrame(double speed, double rpm, int gear, double gas, double brake, double clutch, double steering,
            bool steeringInDegrees)
        {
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

        internal string Packet(RunFormat game)
        {
            return "[" + ((int)game).ToString(CultureInfo.InvariantCulture) + "," + Number(Speed) + "," + Number(Rpm) + "," +
                (Gear == NoGear ? "null" : Gear.ToString(CultureInfo.InvariantCulture)) + "," + Number(Gas) + "," + Number(Brake) + "," +
                Number(Clutch) + "," + Number(Steering) + "]\n";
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
        private int speed, rpm, gear, gas, brake, clutch, steer, inCar;

        internal IRacingLive() : base(@"Local\IRSDKMemMapFileName") { }

        protected override void ResetPage() { variableOffset = -1; }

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
            if (start < 112 || start + (long)stride > bytes.Capacity || (inCar >= 0 && bytes.ReadByte(start + inCar) == 0))
                return null;
            var frame = new LiveFrame(Float(bytes, start, speed) * 3.6, Float(bytes, start, rpm),
                gear < 0 ? LiveFrame.NoGear : bytes.ReadInt32(start + gear), Float(bytes, start, gas), Float(bytes, start, brake),
                1 - Float(bytes, start, clutch), Float(bytes, start, steer) * 180 / Math.PI, true);
            return bytes.ReadInt32(newest) == tick && bytes.ReadInt32(newest + 4) == start ? frame : null;
        }

        private void ReadColumns(MemoryMappedViewAccessor bytes, int table, int count, int width)
        {
            speed = rpm = gear = gas = brake = clutch = steer = inCar = -1;
            int rawGas = -1, rawBrake = -1, rawClutch = -1;
            for (int i = 0; i < count; i++)
            {
                long position = table + i * 144L;
                int type = bytes.ReadInt32(position), offset = bytes.ReadInt32(position + 4);
                if (offset < 0 || offset > width - (type == 1 ? 1 : 4) || bytes.ReadInt32(position + 8) != 1) continue;
                bytes.ReadArray(position + 16, nameBytes, 0, nameBytes.Length);
                string name = Encoding.ASCII.GetString(nameBytes).TrimEnd('\0');
                if (type == 1 && name == "IsOnTrackCar") inCar = offset;
                else if (type == 2 && name == "Gear") gear = offset;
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
