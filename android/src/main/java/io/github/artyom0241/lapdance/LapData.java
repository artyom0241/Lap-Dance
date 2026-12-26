package io.github.artyom0241.lapdance;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.CharacterCodingException;
import java.nio.charset.Charset;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

final class LapData {
    static final class Problem extends IOException {
        final String english;
        final String russian;
        Problem(String english, String russian) {
            super(english);
            this.english = english;
            this.russian = russian;
        }
    }

    static double clamp(double value, double min, double max) {
        return Math.max(min, Math.min(max, value));
    }

    static double angle(double radians) {
        return Math.atan2(Math.sin(radians), Math.cos(radians));
    }

    static double lerp(double a, double b, double fraction) {
        return a + (b - a) * fraction;
    }

    static ByteBuffer buffer(InputStream input, int limit) throws IOException {
        ByteArrayOutputStream output = new ByteArrayOutputStream();
        byte[] block = new byte[16384];
        int count;
        while ((count = input.read(block)) != -1) {
            if (output.size() > limit - count)
                throw new Problem("File is too large for this format.", "Файл слишком большой для этого формата.");
            output.write(block, 0, count);
        }
        return ByteBuffer.wrap(output.toByteArray()).order(ByteOrder.LITTLE_ENDIAN);
    }

    static String text(ByteBuffer bytes, int at, int capacity) {
        int length = 0;
        while (length < capacity && bytes.get(at + length) != 0) length++;
        ByteBuffer value = bytes.duplicate();
        value.position(at);
        value.limit(at + length);
        try { return StandardCharsets.UTF_8.newDecoder().decode(value).toString().trim(); }
        catch (CharacterCodingException ignored) {
            return Charset.forName("windows-1252").decode(value).toString().trim();
        }
    }

    static float number(ByteBuffer bytes) throws IOException {
        float value = bytes.getFloat();
        if (!Float.isFinite(value)) throw badLap();
        return value;
    }

    private static Problem badLap() {
        return new Problem("The lap contains an invalid distance grid or incomplete data.",
                "В записи круга повреждена сетка дистанции или отсутствуют данные.");
    }

    static final class Sector {
        final double start, end, seconds;
        final int bins;
        Sector(double start, double end, double seconds, int bins) {
            this.start = start; this.end = end; this.seconds = seconds; this.bins = bins;
        }
    }

    static final class Sample {
        final double distance, time, lateral, yaw, gas, brake;
        final int gear;
        Sample(double distance, double time, double lateral, double yaw, double gas, double brake, int gear) {
            this.distance = distance; this.time = time; this.lateral = lateral;
            this.yaw = yaw; this.gas = gas; this.brake = brake; this.gear = gear;
        }
    }

    static final class Lap {
        final String filename, driver, track, car;
        final boolean optimal;
        final double duration, length;
        final Sector[] sectors;
        final Sample[] samples;
        IbtLap ibt;

        Lap(String filename, String driver, String track, String car, boolean optimal,
            double duration, double length, Sector[] sectors, Sample[] samples) {
            this.filename = filename; this.driver = driver; this.track = track; this.car = car;
            this.optimal = optimal; this.duration = duration; this.length = length;
            this.sectors = sectors; this.samples = samples;
        }

        static Lap read(InputStream input, String name) throws IOException {
            final int table = 0x5b0, records = 0x5c0, sectorSize = 32, sampleSize = 28;
            ByteBuffer file = buffer(input, 32 * 1024 * 1024);
            if (file.limit() < records) throw badLap();
            String magic = text(file, 0, 4);
            if ((!magic.equals("BLAP") && !magic.equals("OLAP")) || file.getInt(4) != 3)
                throw new Problem("Choose an iRacing BLAP or OLAP version 3 file.", "Выбери файл iRacing BLAP или OLAP версии 3.");
            String driver = text(file, 0x10, 64), car = text(file, 0x90, 64), track = text(file, 0x53e, 64);
            if (track.isEmpty()) throw badLap();
            file.position(table + 4);
            double duration = number(file);
            file.getInt();
            int count = file.getInt();
            if (count < 1 || count > 128 || duration <= 0 || records + count * sectorSize > file.limit()) throw badLap();

            Sector[] sectors = new Sector[count];
            double expected = 0, total = 0;
            long bins = 0;
            for (int i = 0; i < count; i++) {
                double start = number(file), end = number(file);
                int numberOfBins = file.getInt();
                double spacing = number(file);
                file.position(file.position() + 8);
                double seconds = number(file);
                file.getInt();
                if (numberOfBins < 2 || seconds <= 0 || end <= start || spacing <= 0 || Math.abs(start - expected) > .05 ||
                        Math.abs((numberOfBins - 1L) * spacing - (end - start)) > .12) throw badLap();
                sectors[i] = new Sector(start, end, seconds, numberOfBins);
                bins += numberOfBins;
                expected = end;
                total += seconds;
            }
            if (file.position() + bins * sampleSize != file.limit() || Math.abs(total - duration) > .06) throw badLap();
            List<Sample> samples = new ArrayList<>((int)bins - count + 1);
            double elapsed = 0;
            for (Sector sector : sectors) {
                for (int i = 0; i < sector.bins; i++) {
                    double time = number(file), lateral = number(file), yaw = number(file);
                    file.position(file.position() + 12);
                    int controls = file.getInt();
                    if (Math.abs(lateral) > 1000 || time < -.02 || time > sector.seconds + .02) throw badLap();
                    if (i == 0 && !samples.isEmpty()) continue;
                    double station = sector.start + (sector.end - sector.start) * i / (sector.bins - 1);
                    double lapTime = elapsed + time;
                    if (!samples.isEmpty()) {
                        Sample previous = samples.get(samples.size() - 1);
                        if (previous.distance >= station || previous.time >= lapTime) throw badLap();
                    }
                    samples.add(new Sample(station, lapTime, lateral, yaw, (controls & 255) / 255., (controls >>> 8 & 255) / 255., controls >>> 24));
                }
                elapsed += sector.seconds;
            }
            Sample[] points = samples.toArray(new Sample[0]);
            if (Math.abs(points[0].time) > .06 || Math.abs(points[points.length - 1].time - duration) > .06)
                throw badLap();
            points[0] = atTime(points[0], 0);
            points[points.length - 1] = atTime(points[points.length - 1], duration);
            return new Lap(name, driver, track, car, magic.equals("OLAP"), duration, expected, sectors, points);
        }

        private static Sample atTime(Sample s, double time) {
            return new Sample(s.distance, time, s.lateral, s.yaw, s.gas, s.brake, s.gear);
        }

        Sample at(double d) {
            return interpolate(d, false);
        }

        Sample atTime(double time) {
            return interpolate(time, true);
        }

        int sampleBeforeTime(double time) {
            return sampleBefore(time, true);
        }

        private int sampleBefore(double value, boolean byTime) {
            int low = 0, high = samples.length - 1;
            while (high - low > 1) {
                int mid = (low + high) / 2;
                double key = byTime ? samples[mid].time : samples[mid].distance;
                if (key <= value) low = mid;
                else high = mid;
            }
            return low;
        }

        private Sample interpolate(double value, boolean byTime) {
            if (value <= 0) return samples[0];
            if (value >= (byTime ? duration : length)) return samples[samples.length - 1];
            int low = sampleBefore(value, byTime), high = low + 1;
            Sample a = samples[low], b = samples[high];
            double t = byTime ? (value - a.time) / (b.time - a.time) : (value - a.distance) / (b.distance - a.distance);
            return new Sample(byTime ? lerp(a.distance,b.distance,t) : value, byTime ? value : lerp(a.time,b.time,t),
                    lerp(a.lateral,b.lateral,t), a.yaw + angle(b.yaw-a.yaw)*t,
                    lerp(a.gas,b.gas,t), lerp(a.brake,b.brake,t), t < .5 ? a.gear : b.gear);
        }

        double speed(double d) {
            double left = Math.max(0, d - 6), right = Math.min(length, d + 6);
            double elapsed = at(right).time - at(left).time;
            return elapsed > 0 ? (right - left) / elapsed * 3.6 : 0;
        }
    }

    static final class Pair {
        final Sample a,b;
        final double distance, speedA, speedB;
        Pair(double distance, Sample a, Sample b, double speedA, double speedB) {
            this.distance = distance; this.a = a; this.b = b; this.speedA = speedA; this.speedB = speedB;
        }
        double gap() { return a.time - b.time; }
        double offset() { return a.lateral - b.lateral; }
    }

    static final class Comparison {
        final Lap a,b;
        final double length, step, peakOffset;
        final Pair[] points;
        final TrackData.Maps maps;

        Comparison(Lap a, Lap b, TrackData.Navarra navarra) throws IOException {
            if (b!=null) {
                if (!a.track.equalsIgnoreCase(b.track))
                    throw new Problem("Choose two laps from the same track configuration.", "Нужны два круга одной конфигурации трассы.");
                if (Math.abs(a.length - b.length) > 1 || a.sectors.length != b.sectors.length) throw differentGrid();
                for (int i = 0; i < a.sectors.length; i++)
                    if (Math.abs(a.sectors[i].end - b.sectors[i].end) > 1) throw differentGrid();
            }
            this.a = a; this.b = b;
            length = hasReference() ? Math.min(a.length, b.length) : a.length;
            int intervals = Math.max(2, Math.min(10000, (int)Math.ceil(length / 2)));
            step = length / intervals;
            points = new Pair[intervals + 1];
            int peak = 0;
            for (int i = 0; i < points.length; i++) {
                points[i] = at(i * step);
                if (hasReference() && Math.abs(points[i].offset()) > Math.abs(points[peak].offset())) peak = i;
            }
            peakOffset = points[peak].distance;
            maps = TrackData.build(this, navarra);
        }

        boolean hasReference() { return b!=null; }

        private static Problem differentGrid() {
            return new Problem("Choose laps with matching sector boundaries.", "Нужны два круга с одинаковой разметкой секторов.");
        }

        Pair at(double d) {
            d = clamp(d, 0, length);
            double da = d >= length ? a.length : d;
            if (!hasReference()) return new Pair(d,a.at(da),null,a.speed(da),Double.NaN);
            double db = d >= length ? b.length : d;
            return new Pair(d, a.at(da), b.at(db), a.speed(da), b.speed(db));
        }
    }
}
