using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace LapDance
{
    internal static class IbtRecording
    {
        private const double MetersPerDegree = 111319.49;

        internal static Lap Read(string path)
        {
            using (var file = new IbtFile(path))
            {
                var info = file.WeekendInfo();
                int id;
                int.TryParse(TrackElevation.Field(info, "TrackID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
                string track = OfficialTrackMaps.PathForId(id) ?? TrackElevation.TrackKey(TrackElevation.Field(info, "TrackName"));
                double length = TrackElevation.NominalLength(info);
                double latitude = Coordinate(info, "TrackLatitude", 90), longitude = Coordinate(info, "TrackLongitude", 180);
                var channels = new Channels(file);
                if (track == null || !(length >= 100 && length <= 50000) || channels.Time < 0 || channels.Progress < 0 ||
                    channels.Latitude < 0 || channels.Longitude < 0)
                    throw new InvalidDataException(Ui.T("Для открытия IBT как круга нужны конфигурация трассы, координаты Lat/Lon, дистанция и время.",
                        "Opening an IBT as a lap requires the track layout, Lat/Lon coordinates, lap distance and time."));

                bool closed = OfficialTrackMaps.IsClosed(track);
                var current = new List<Sample>();
                Sample previous = default(Sample);
                bool havePrevious = false;
                Sample[] best = null;
                foreach (IbtFile.Row row in file.ReadRows())
                {
                    double lat = row.Double(channels.Latitude), lon = row.Double(channels.Longitude);
                    double time = row.Double(channels.Time), progress = row.Float(channels.Progress);
                    if (!(Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180 && (lat != 0 || lon != 0) &&
                        time >= 0 && time < double.MaxValue && progress >= -.01 && progress <= 1.01) ||
                        (channels.Pit >= 0 && row.Bool(channels.Pit)) || (channels.Driving >= 0 && !row.Bool(channels.Driving)))
                    {
                        current.Clear();
                        havePrevious = false;
                        continue;
                    }
                    if (double.IsNaN(latitude)) latitude = Math.Round(lat);
                    if (double.IsNaN(longitude)) longitude = Math.Round(lon);
                    var point = new Sample {
                        Time = time, Distance = Values.Clamp(progress, 0, 1),
                        X = Math.IEEERemainder(lon - longitude, 360) * MetersPerDegree * Math.Cos(latitude * Math.PI / 180),
                        Y = (latitude - lat) * MetersPerDegree,
                        Z = Read(row, channels.Altitude, -16000, 16000),
                        Speed = Read(row, channels.Speed, 0, 300) * 3.6,
                        Gas = Pedal(row, channels.Gas), Brake = Pedal(row, channels.Brake),
                        Rpm = Read(row, channels.Rpm, 0, 50000),
                        Steering = Read(row, channels.Steering, -30, 30) * 180 / Math.PI,
                        Gear = channels.Gear < 0 ? Lap.UnknownGear : row.Int(channels.Gear),
                        Yaw = Read(row, channels.Yaw, -10, 10), Pitch = Read(row, channels.Pitch, -10, 10),
                        Roll = Read(row, channels.Roll, -10, 10)
                    };
                    if (havePrevious && time == previous.Time) continue;
                    double advance = point.Distance - previous.Distance;
                    bool continuous = havePrevious && time > previous.Time && time - previous.Time <= .5 &&
                        RbrReplay.Planar(previous, point) < 85;
                    bool wrap = continuous && closed && previous.Distance >= .97 && point.Distance <= .03 && 1 + advance <= .018;
                    if (wrap)
                    {
                        Sample finish = Crossing(previous, point);
                        if (current.Count > 0)
                        {
                            if (finish.Time > current[current.Count - 1].Time) current.Add(finish);
                            else current[current.Count - 1] = finish;
                            TakeBest(current, ref best);
                        }
                        current.Clear();
                        finish.Distance = 0;
                        current.Add(finish);
                    }
                    else if (!continuous || advance < -.004 || advance > .025) current.Clear();

                    // Logging can begin at the timing line. A partial out-lap is never treated as a full lap.
                    if (current.Count == 0 && point.Distance <= .0015)
                    {
                        Sample start = point;
                        start.Distance = 0;
                        current.Add(start);
                    }
                    if (current.Count != 0 && point.Time > current[current.Count - 1].Time)
                    {
                        point.Distance = Math.Max(point.Distance, current[current.Count - 1].Distance);
                        current.Add(point);
                    }
                    if (!closed && current.Count > 0 && point.Distance >= .999)
                    {
                        TakeBest(current, ref best);
                        current.Clear();
                    }
                    previous = point;
                    havePrevious = true;
                }

                if (best == null)
                    throw new InvalidDataException(Ui.T("В IBT нет полного круга от старта до финиша. Откройте запись с целым кругом.",
                        "This IBT has no complete lap from start to finish. Choose a recording with a full lap."));
                double origin = best[0].Time, duration = best[best.Length - 1].Time - origin;
                for (int i = 0; i < best.Length; i++)
                {
                    best[i].Time -= origin;
                    best[i].Distance *= length;
                }
                // Preserve telemetry while the car is stopped and keep the distance index strictly increasing.
                best[best.Length - 1].Distance = length;
                for (int i = 1; i < best.Length - 1; i++)
                    best[i].Distance = Math.Max(best[i - 1].Distance + .00001, Math.Min(best[i].Distance, length - (best.Length - 1 - i) * .00002));

                string title = TrackElevation.Field(info, "TrackDisplayName"), config = TrackElevation.Field(info, "TrackConfigName");
                if (title.Length > 0 && config.Length > 0) title += " · " + config;
                return new Lap {
                    FileName = Path.GetFileName(path), Track = track, TrackTitle = title, Car = "iRacing", FromIbt = true,
                    Format = RunFormat.IRacing, Duration = duration, Length = length, Samples = best,
                    RecordedRpm = Array.Exists(best, point => !double.IsNaN(point.Rpm)),
                    RecordedSteering = Array.Exists(best, point => !double.IsNaN(point.Steering)),
                    Sectors = new[] { new Sector { End = length, Seconds = duration, Bins = best.Length } }
                };
            }
        }

        private static void TakeBest(List<Sample> lap, ref Sample[] best)
        {
            if (lap.Count < 40) return;
            double duration = lap[lap.Count - 1].Time - lap[0].Time;
            if (duration < 5 || (best != null && duration >= best[best.Length - 1].Time - best[0].Time)) return;
            double traveled = 0;
            for (int i = 1; i < lap.Count; i++) traveled += RbrReplay.Planar(lap[i - 1], lap[i]);
            if (traveled < 100) return;
            best = lap.ToArray();
        }

        private static Sample Crossing(Sample previous, Sample next)
        {
            double arc = 1 - previous.Distance + next.Distance;
            if (arc <= 1e-9) { previous.Distance = 1; return previous; }
            double ratio = (1 - previous.Distance) / arc;
            next.Distance += 1;
            var result = Lap.Interpolate(new[] { previous, next }, previous.Time + (next.Time - previous.Time) * ratio, true);
            result.Distance = 1;
            return result;
        }

        private static double Coordinate(Dictionary<string, string> info, string key, double limit)
        {
            string raw = TrackElevation.Field(info, key);
            double value;
            int space = raw.IndexOf(' ');
            return double.TryParse(space < 0 ? raw : raw.Substring(0, space), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                Math.Abs(value) <= limit ? value : double.NaN;
        }

        private static double Read(IbtFile.Row row, int offset, double min, double max)
        {
            double value = offset < 0 ? double.NaN : row.Float(offset);
            return value >= min && value <= max ? value : double.NaN;
        }

        private static double Pedal(IbtFile.Row row, int offset)
        {
            // Single-precision telemetry can overshoot either end by a few ulps.
            return Values.Clamp(Read(row, offset, -.0001, 1.0001), 0, 1);
        }

        private sealed class Channels
        {
            internal readonly int Time, Progress, Latitude, Longitude, Altitude, Speed, Gas, Brake, Gear, Rpm, Steering, Yaw, Pitch, Roll, Pit, Driving;

            internal Channels(IbtFile file)
            {
                Time = file.Column("SessionTime", IbtFile.Double); Progress = file.Column("LapDistPct", IbtFile.Float);
                Latitude = file.Column("Lat", IbtFile.Double); Longitude = file.Column("Lon", IbtFile.Double);
                Altitude = file.Column("Alt", IbtFile.Float); Speed = file.Column("Speed", IbtFile.Float);
                Gas = file.Column("Throttle", IbtFile.Float); Brake = file.Column("Brake", IbtFile.Float);
                Gear = file.Column("Gear", IbtFile.Integer); Rpm = file.Column("RPM", IbtFile.Float);
                Steering = file.Column("SteeringWheelAngle", IbtFile.Float); Yaw = file.Column("Yaw", IbtFile.Float);
                Pitch = file.Column("Pitch", IbtFile.Float); Roll = file.Column("Roll", IbtFile.Float);
                Pit = file.Column("OnPitRoad", IbtFile.Boolean); Driving = file.Column("IsOnTrackCar", IbtFile.Boolean);
            }
        }
    }
}
