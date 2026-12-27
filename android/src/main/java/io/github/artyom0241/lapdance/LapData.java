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

    enum Format { IRACING, RBR, ASSETTO, LFS }

    enum Signal { SPEED, GAS, BRAKE, GEAR, RPM, STEER, HANDBRAKE }

    static final class Sample {
        final double distance, time, lateral, yaw, gas, brake;
        final int gear;
        final double x,y,z,speed,rpm,steering,handbrake;
        final boolean world,jump;
        Sample(double distance, double time, double lateral, double yaw, double gas, double brake, int gear) {
            this.distance = distance; this.time = time; this.lateral = lateral;
            this.yaw = yaw; this.gas = gas; this.brake = brake; this.gear = gear;
            x=y=z=speed=rpm=steering=handbrake=0; world=jump=false;
        }
        Sample(double distance,double time,double lateral,double x,double y,double z,double speed,boolean jump) {
            this(distance,time,lateral,x,y,z,speed,jump,Double.NaN,Double.NaN,Integer.MIN_VALUE,
                    Double.NaN,Double.NaN,Double.NaN);
        }
        Sample(double distance,double time,double lateral,double x,double y,double z,double speed,boolean jump,
                double gas,double brake,int gear,double rpm,double steering,double handbrake) {
            this.distance=distance; this.time=time; this.lateral=lateral;
            this.x=x; this.y=y; this.z=z; this.speed=speed; this.jump=jump; world=true;
            yaw=0; this.gas=gas; this.brake=brake; this.gear=gear;
            this.rpm=rpm; this.steering=steering; this.handbrake=handbrake;
        }
        Sample atStation(double station,double time,double offset,boolean breakInPath) {
            return new Sample(station,time,offset,x,y,z,speed,breakInPath,gas,brake,gear,rpm,steering,handbrake);
        }
    }

    static final class Lap {
        final String filename, driver, track, car;
        final boolean optimal;
        final double duration, length;
        final Sector[] sectors;
        final Sample[] samples;
        final int rallyMap;
        final Format format;
        IbtLap ibt;
        NgpTelemetry ngp;

        boolean rally() { return format==Format.RBR; }
        boolean hasWorld() { return format!=Format.IRACING; }
        boolean hasAuxiliaryTelemetry() { return !hasWorld() || rally(); }
        String formatLabel() { return filename.substring(filename.lastIndexOf('.')+1).toUpperCase(java.util.Locale.ROOT); }
        boolean hasTelemetry() { return rally() ? ngp!=null : ibt!=null; }

        Lap(String filename, String driver, String track, String car, boolean optimal,
            double duration, double length, Sector[] sectors, Sample[] samples) {
            this(filename,driver,track,car,optimal,duration,length,sectors,samples,-1,Format.IRACING);
        }

        Lap(String filename,String driver,String track,String car,boolean optimal,double duration,double length,
                Sector[] sectors,Sample[] samples,int rallyMap,Format format) {
            this.rallyMap=rallyMap; this.format=format;
            this.filename = filename; this.driver = driver; this.track = track; this.car = car;
            this.optimal = optimal; this.duration = duration; this.length = length;
            this.sectors = sectors; this.samples = samples;
        }

        static Lap read(InputStream input, String name) throws IOException {
            final int table = 0x5b0, records = 0x5c0, sectorSize = 32, sampleSize = 28;
            String lower=name.toLowerCase(java.util.Locale.ROOT);
            if (lower.endsWith(".rpl")) return RbrReplay.read(buffer(input,128*1024*1024),name);
            if (lower.endsWith(".acreplay")) return CircuitReplay.assetto(input,name);
            if (lower.endsWith(".raf")) return CircuitReplay.liveForSpeed(input,name);
            if (lower.endsWith(".spr") || lower.endsWith(".mpr"))
                throw new Problem("For Live for Speed, open a .raf export from the replay.", "Для Live for Speed выбери экспорт .raf из повтора.");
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
                    // The lapfile byte uses 0=reverse, 1=neutral, 2=first.
                    int gear = (controls >>> 24) - 1;
                    samples.add(new Sample(station, lapTime, lateral, yaw, (controls & 255) / 255., (controls >>> 8 & 255) / 255., gear));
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
            return interpolate(samples,d,false);
        }

        Sample atTime(double time) {
            return interpolate(samples,time,true);
        }

        private static int sampleBefore(Sample[] samples,double value,boolean byTime) {
            int low = 0, high = samples.length - 1;
            while (high - low > 1) {
                int mid = (low + high) / 2;
                double key = byTime ? samples[mid].time : samples[mid].distance;
                if (key <= value) low = mid;
                else high = mid;
            }
            return low;
        }

        static Sample interpolate(Sample[] samples,double value,boolean byTime) {
            Sample first=samples[0],last=samples[samples.length-1];
            if (value<=(byTime ? first.time : first.distance)) return first;
            if (value>=(byTime ? last.time : last.distance)) return last;
            int low=sampleBefore(samples,value,byTime),high=low+1;
            Sample a = samples[low], b = samples[high];
            double t = byTime ? (value - a.time) / (b.time - a.time) : (value - a.distance) / (b.distance - a.distance);
            double station=byTime ? lerp(a.distance,b.distance,t) : value, clock=byTime ? value : lerp(a.time,b.time,t);
            if (a.world) {
                double xyz=b.jump && t<1 ? 0 : t;
                if (b.jump && !byTime && t>0) clock=Double.NaN;
                return new Sample(station,clock,lerp(a.lateral,b.lateral,t),lerp(a.x,b.x,xyz),lerp(a.y,b.y,xyz),
                        lerp(a.z,b.z,xyz),lerp(a.speed,b.speed,xyz),false,lerp(a.gas,b.gas,t),lerp(a.brake,b.brake,t),
                        t<1 ? a.gear : b.gear,lerp(a.rpm,b.rpm,t),lerp(a.steering,b.steering,t),lerp(a.handbrake,b.handbrake,t));
            }
            return new Sample(station,clock,
                    lerp(a.lateral,b.lateral,t), a.yaw + angle(b.yaw-a.yaw)*t,
                    lerp(a.gas,b.gas,t), lerp(a.brake,b.brake,t), t < .5 ? a.gear : b.gear);
        }

        boolean has(Signal signal) {
            if (signal==Signal.SPEED) return true;
            if (rally()) return ngp!=null && ngp.has(signal);
            if (hasWorld()) return signal!=Signal.HANDBRAKE || format==Format.LFS;
            if (signal==Signal.RPM) return ibt!=null && ibt.hasRpm;
            if (signal==Signal.STEER) return ibt!=null && ibt.hasSteering;
            return signal!=Signal.HANDBRAKE;
        }

        double signal(Sample sample,Signal channel,double estimate) {
            if (!Double.isFinite(sample.time)) return Double.NaN;
            if (rally()) {
                double actual=ngp==null ? Double.NaN : ngp.at(sample.time,channel);
                return channel==Signal.SPEED && Double.isNaN(actual) ? sample.speed : actual;
            }
            switch (channel) {
                case SPEED: return hasWorld() ? sample.speed : Double.isNaN(estimate) ? speed(sample.distance) : estimate;
                case GAS: return sample.gas;
                case BRAKE: return sample.brake;
                case GEAR: return sample.gear==Integer.MIN_VALUE ? Double.NaN : sample.gear;
                case RPM: return hasWorld() ? sample.rpm : ibt==null ? Double.NaN : ibt.at(sample.time,true);
                case STEER: return hasWorld() ? sample.steering : ibt==null ? Double.NaN : ibt.at(sample.time,false);
                case HANDBRAKE: return hasWorld() ? sample.handbrake : Double.NaN;
                default: return Double.NaN;
            }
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
        double offset() { return Double.isNaN(gap()) ? Double.NaN : a.lateral-b.lateral; }
    }

    static final class Comparison {
        final Lap a,b;
        final double length, step, peakOffset;
        final Pair[] points;
        final TrackData.Maps maps;
        final RbrReplay.Axis axis;

        Comparison(Lap a, Lap b, TrackData.Navarra navarra) throws IOException {
            this(a,b,navarra,null);
        }

        Comparison(Lap a, Lap b, TrackData.Navarra navarra, TrackData.Source catalog) throws IOException {
            if (b!=null) {
                if (a.format!=b.format || (a.rally() ? a.rallyMap!=b.rallyMap : !a.track.equalsIgnoreCase(b.track)) ||
                    (a.hasWorld() && Math.hypot(a.samples[0].x-b.samples[0].x,a.samples[0].y-b.samples[0].y)>100))
                    throw new Problem("Choose two laps from the same track configuration.", "Нужны два круга одной конфигурации трассы.");
                if (!a.hasWorld() && (Math.abs(a.length-b.length)>1 || a.sectors.length!=b.sectors.length)) throw differentGrid();
                for (int i = 0; i < a.sectors.length; i++)
                    if (Math.abs(a.sectors[i].end - b.sectors[i].end) > 1) throw differentGrid();
            }
            this.a = a; this.b = b;
            axis=a.hasWorld() ? new RbrReplay.Axis(a,b) : null;
            length=axis!=null ? axis.reference.length : hasReference() ? Math.min(a.length,b.length) : a.length;
            int intervals = Math.max(2, Math.min(10000, (int)Math.ceil(length / 2)));
            step = length / intervals;
            points = new Pair[intervals + 1];
            int peak = 0;
            double largest=0;
            for (int i = 0; i < points.length; i++) {
                points[i] = at(i * step);
                if (hasReference() && Math.abs(points[i].offset())>largest) { peak=i; largest=Math.abs(points[i].offset()); }
            }
            peakOffset = points[peak].distance;
            maps = TrackData.build(this, navarra, catalog);
        }

        boolean hasReference() { return b!=null; }

        private static Problem differentGrid() {
            return new Problem("Choose laps with matching sector boundaries.", "Нужны два круга с одинаковой разметкой секторов.");
        }

        Pair at(double d) {
            d = clamp(d, 0, length);
            if (axis!=null) return axis.at(d);
            double da = d >= length ? a.length : d;
            if (!hasReference()) return new Pair(d,a.at(da),null,a.speed(da),Double.NaN);
            double db = d >= length ? b.length : d;
            return new Pair(d, a.at(da), b.at(db), a.speed(da), b.speed(db));
        }
    }
}
