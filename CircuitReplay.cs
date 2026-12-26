using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LapDance
{
    internal enum RunFormat { IRacing, Rbr, AssettoCorsa, LiveForSpeed }

    internal static class CircuitReplay
    {
        private const int AcCarBytes = 256, MaxFrames = 500000;

        internal static Lap ReadAssetto(string filename)
        {
            using (BinaryReader reader = new BinaryReader(File.OpenRead(filename)))
            {
                if (reader.BaseStream.Length < 64 || reader.ReadInt32() != 16)
                    throw new InvalidDataException(Ui.T("Нужен классический реплей Assetto Corsa .acreplay версии 16.",
                        "Choose a classic Assetto Corsa .acreplay replay in version 16."));
                double interval = reader.ReadDouble() / 1000;
                Text(reader);
                string track = Text(reader), config = Text(reader);
                int cars = reader.ReadInt32();
                reader.ReadInt32();
                int frames = reader.ReadInt32(), objects = reader.ReadInt32();
                if (!(interval >= .001 && interval <= 2) || track.Length == 0 || cars < 1 || frames < 2 || objects < 0)
                    throw Invalid();
                long trackFrame = 4L + objects * 12L;
                if (trackFrame > (reader.BaseStream.Length - reader.BaseStream.Position) / frames) throw Invalid();
                Skip(reader, trackFrame * frames);
                string car = Text(reader), driver = Text(reader);
                Text(reader); Text(reader); Text(reader);
                int count = reader.ReadInt32(), wings = reader.ReadInt32();
                if (count < 2 || count > MaxFrames || wings < 0 || wings > 256) throw Invalid();
                long stride = AcCarBytes + 20 + wings * 4;
                Skip(reader, 20);
                if ((count - 1L) * stride + AcCarBytes > reader.BaseStream.Length - reader.BaseStream.Position) throw Invalid();

                List<Sample> points = new List<Sample>(count);
                int first = 0, bestStart = 0, bestEnd = -1, lapNumber = -1;
                double bestSeconds = double.PositiveInfinity;
                int lastClock = 0;
                byte[] bytes = new byte[AcCarBytes];
                // The original replay stores the track frames, then one block per car.
                // Use the first car's best complete lap when lap boundaries are in the recording.
                for (int i = 0; i < count; i++)
                {
                    Fill(reader, bytes);
                    int clock = BitConverter.ToInt32(bytes, 220), lap = bytes[246];
                    if (i == 0 && clock > 1000 * interval * 3) first = -1;
                    if (i > 0 && (lap != lapNumber || clock < lastClock - 1000))
                    {
                        double lapSeconds = BitConverter.ToUInt32(bytes, 224) / 1000.0;
                        double recorded = (i - first) * interval;
                        if (first >= 0 && lapSeconds >= 3 && Math.Abs(recorded - lapSeconds) < Math.Max(.2, lapSeconds * .004) &&
                            lapSeconds < bestSeconds)
                        {
                            bestStart = first;
                            bestEnd = i;
                            bestSeconds = lapSeconds;
                        }
                        first = i;
                    }
                    lapNumber = lap;
                    lastClock = clock;
                    double vx = Half(bytes, 164), vy = Half(bytes, 166), vz = Half(bytes, 168);
                    points.Add(new Sample {
                        X = Float(bytes, 0), Y = Float(bytes, 8), Z = Float(bytes, 4), Time = i * interval,
                        Gas = bytes[244] / 255.0, Brake = bytes[245] / 255.0, Gear = bytes[234] - 1,
                        Speed = Math.Sqrt(vx * vx + vy * vy + vz * vz) * 3.6, Rpm = Half(bytes, 170),
                        Steering = Half(bytes, 212), Handbrake = double.NaN
                    });
                    if (i + 1 < count) Skip(reader, stride - AcCarBytes);
                }
                string layout = config.Length == 0 ? track : track + "\\" + config;
                return MakeLap(filename, driver, layout, car, RunFormat.AssettoCorsa, points,
                    bestEnd < 0 ? 0 : bestStart, bestEnd < 0 ? count - 1 : bestEnd,
                    bestEnd < 0 ? 0 : bestSeconds);
            }
        }

        internal static Lap ReadLfs(string filename)
        {
            // Live for Speed's published Replay Analyser File v2 layout.
            using (BinaryReader reader = new BinaryReader(File.OpenRead(filename)))
            {
                byte[] header = reader.ReadBytes(188);
                if (header.Length != 188 || Encoding.ASCII.GetString(header, 0, 6) != "LFSRAF" || header[8] != 2)
                    throw Invalid();
                int offset = BitConverter.ToUInt16(header, 12), stride = BitConverter.ToUInt16(header, 14);
                int count = BitConverter.ToInt32(header, 20);
                if (offset < header.Length || stride < 64 || count < 2 || count > MaxFrames ||
                    offset + (long)count * stride > reader.BaseStream.Length) throw Invalid();
                string track = Lap.ReadText(header, 24, 4);
                if (track.Length == 0) track = Lap.ReadText(header, 96, 32) + "\\" + Lap.ReadText(header, 128, 16);
                string driver = StripLfsColors(Lap.ReadText(header, 32, 32));
                string car = Lap.ReadText(header, 64, 32);
                double interval = header[9] == 0 ? .01 : header[9] / 1000.0;
                int splits = header[171];
                double finish = splits >= 1 && splits <= 4 ? BitConverter.ToInt32(header, 168 + splits * 4) / 1000.0 : 0;
                if (!(finish > 0 && Math.Abs(finish - (count - 1) * interval) < Math.Max(.25, interval * 2))) finish = 0;
                reader.BaseStream.Position = offset;
                byte[] bytes = new byte[64];
                List<Sample> points = new List<Sample>(count);
                for (int i = 0; i < count; i++)
                {
                    Fill(reader, bytes);
                    points.Add(new Sample {
                        X = BitConverter.ToInt32(bytes, 32) / 65536.0, Y = -(BitConverter.ToInt32(bytes, 36) / 65536.0),
                        Z = BitConverter.ToInt32(bytes, 40) / 65536.0, Time = i * interval,
                        Gas = Float(bytes, 0), Brake = Float(bytes, 4), Gear = bytes[20] - 1,
                        Speed = Float(bytes, 24) * 3.6, Rpm = Float(bytes, 44) * 30 / Math.PI,
                        Steering = Float(bytes, 8) * 180 / Math.PI, Handbrake = Float(bytes, 16)
                    });
                    Skip(reader, stride - bytes.Length);
                }
                return MakeLap(filename, driver, track, car, RunFormat.LiveForSpeed, points, 0, count - 1, finish);
            }
        }

        private static Lap MakeLap(string file, string driver, string track, string car, RunFormat format,
            List<Sample> points, int first, int last, double finish)
        {
            double origin = points[first].Time, span = points[last].Time - origin;
            double factor = finish > 0 ? finish / span : 1;
            double distance = 0;
            Sample[] samples = new Sample[last - first + 1];
            for (int i = first; i <= last; i++)
            {
                Sample point = points[i];
                double move = i == first ? 0 : RbrReplay.Planar(point, points[i - 1]);
                double elapsed = i == first ? 0 : point.Time - points[i - 1].Time;
                point.Jump = move > Math.Max(8, 150 * elapsed);
                if (!point.Jump) distance += move;
                point.Distance = distance;
                point.Time = (point.Time - origin) * factor;
                if (double.IsNaN(point.Speed)) point.Speed = !point.Jump && elapsed > 0 ? move * 3.6 / elapsed : 0;
                samples[i - first] = point;
            }
            if (distance < 1) throw Invalid();
            return new Lap {
                FileName = Path.GetFileName(file), Driver = driver, Track = track, Car = car, Format = format,
                Duration = samples[samples.Length - 1].Time, Length = distance, OfficialTime = finish,
                Sectors = new Sector[0], Samples = samples
            };
        }

        private static string Text(BinaryReader reader)
        {
            int length = reader.ReadInt32();
            if (length < 0 || length > 16384 || length > reader.BaseStream.Length - reader.BaseStream.Position) throw Invalid();
            byte[] bytes = reader.ReadBytes(length);
            return Lap.ReadText(bytes, 0, bytes.Length);
        }

        private static string StripLfsColors(string name)
        {
            return System.Text.RegularExpressions.Regex.Replace(name, @"\^[0-9]", "");
        }

        private static void Fill(BinaryReader reader, byte[] bytes)
        {
            int at = 0;
            while (at != bytes.Length)
            {
                int read = reader.Read(bytes, at, bytes.Length - at);
                if (read == 0) throw Invalid();
                at += read;
            }
        }

        private static void Skip(BinaryReader reader, long count)
        {
            if (count < 0 || count > reader.BaseStream.Length - reader.BaseStream.Position) throw Invalid();
            reader.BaseStream.Position += count;
        }

        private static double Float(byte[] bytes, int offset)
        {
            double value = BitConverter.ToSingle(bytes, offset);
            if (!(Math.Abs(value) < 1000000)) throw Invalid();
            return value;
        }

        private static double Half(byte[] bytes, int offset)
        {
            int bits = BitConverter.ToUInt16(bytes, offset);
            int exponent = (bits >> 10) & 31, mantissa = bits & 1023;
            double magnitude = exponent == 31 ? double.NaN : exponent == 0 ? mantissa / 16777216.0 :
                Math.Pow(2, exponent - 15) * (1 + mantissa / 1024.0);
            return bits < 32768 ? magnitude : -magnitude;
        }

        private static InvalidDataException Invalid()
        {
            return new InvalidDataException(Ui.T("Запись повреждена или в ней нет пригодных данных заезда.",
                "This recording is invalid or does not contain usable driving data."));
        }
    }
}
