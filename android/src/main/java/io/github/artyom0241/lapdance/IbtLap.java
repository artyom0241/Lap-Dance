package io.github.artyom0241.lapdance;

import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.util.ArrayList;
import java.util.List;

import static io.github.artyom0241.lapdance.LapData.*;

final class IbtLap {
    private static final class Frame {
        final double time, progress;
        final float rpm, steering;
        Frame(double time, double progress, float rpm, float steering) {
            this.time = time; this.progress = progress; this.rpm = rpm; this.steering = steering;
        }
        Frame atProgress(double p) { return new Frame(time,p,rpm,steering); }
    }

    final String filename;
    final boolean hasRpm, hasSteering;
    private final Frame[] frames;

    private IbtLap(String filename, Frame[] frames, boolean hasRpm, boolean hasSteering) {
        this.filename = filename; this.frames = frames; this.hasRpm = hasRpm; this.hasSteering = hasSteering;
    }

    double at(double time, boolean rpm) {
        if (rpm ? !hasRpm : !hasSteering) return Double.NaN;
        time += frames[0].time;
        int lo = 0, hi = frames.length - 1;
        while (hi - lo > 1) {
            int i = (lo + hi) / 2;
            if (frames[i].time < time) lo = i; else hi = i;
        }
        Frame a = frames[lo], b = frames[hi];
        double t = clamp((time - a.time) / (b.time - a.time),0,1);
        return rpm ? lerp(a.rpm,b.rpm,t) : Math.toDegrees(lerp(a.steering,b.steering,t));
    }

    static IbtLap read(File file, String name, Lap target) throws IOException {
        if (target.optimal)
            throw new Problem("An optimal OLAP can combine several laps. Attach an IBT to a BLAP.", "Оптимальный OLAP может состоять из разных кругов. Выбери BLAP для подключения IBT.");
        final int headerSize = 144, descriptorSize = 144;
        try (RandomAccessFile input = new RandomAccessFile(file, "r")) {
            if (input.length() < headerSize) throw invalid();
            byte[] bytes = new byte[headerSize];
            input.readFully(bytes);
            ByteBuffer head = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN);
            int variables = head.getInt(24), table = head.getInt(28), buffers = head.getInt(32);
            int stride = head.getInt(36), data = head.getInt(52), rows = head.getInt(140);
            if (head.getInt(0) != 2 || head.getInt(8) <= 0 || variables < 1 || variables > 8192 ||
                table < headerSize || buffers < 1 || buffers > 4 || stride < 12 || stride > 1048576 ||
                data < table + (long)variables * descriptorSize || rows <= 1 || data + (long)rows * stride > input.length())
                throw invalid();

            int time = -1, progress = -1, rpm = -1, steering = -1;
            input.seek(table);
            for (int i = 0; i < variables; i++) {
                input.readFully(bytes);
                int type = head.getInt(0), offset = head.getInt(4), count = head.getInt(8);
                String channel = text(head,16,32);
                if (count != 1 || offset < 0) continue;
                if (channel.equals("SessionTime") && type == 5 && offset <= stride - 8) time = offset;
                if (type != 4 || offset > stride - 4) continue;
                if (channel.equals("LapDistPct")) progress = offset;
                else if (channel.equals("RPM")) rpm = offset;
                else if (channel.equals("SteeringWheelAngle")) steering = offset;
            }
            if (time < 0 || progress < 0 || (rpm < 0 && steering < 0)) throw invalid();
            input.seek(data);
            Frame[] matched = search(input, rows, stride, time, progress, rpm, steering, target);
            if (matched == null)
                throw new Problem("No complete IBT lap matched the BLAP time and distance profile.",
                    "В IBT нет полного круга, совпадающего с BLAP по времени и профилю прохождения.");
            return new IbtLap(name, matched, rpm >= 0, steering >= 0);
        }
    }

    private static Problem invalid() {
        return new Problem("This IBT is incomplete, damaged, or missing telemetry channels.",
                "Файл IBT неполный, повреждён или не содержит нужных каналов.");
    }

    private static Frame[] search(RandomAccessFile file, int rows, int stride, int time, int progress,
                                  int rpm, int steering, Lap target) throws IOException {
        int blockRows = Math.max(1, 524288 / stride);
        byte[] bytes = new byte[blockRows * stride];
        ByteBuffer buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN);
        List<Frame> lap = new ArrayList<>();
        Frame previous = null;
        Frame[] best = null;
        double bestError = Double.POSITIVE_INFINITY;
        for (int row = 0; row < rows;) {
            int count = Math.min(blockRows, rows - row);
            file.readFully(bytes, 0, count * stride);
            for (int at = 0; at < count*stride; at += stride) {
                double t = buffer.getDouble(at+time), p = buffer.getFloat(at+progress);
                float r = rpm < 0 ? 0 : buffer.getFloat(at+rpm), s = steering < 0 ? 0 : buffer.getFloat(at+steering);
                if (!Double.isFinite(t) || !(p >= -.005 && p <= 1.005 && Math.abs(r) < 100000 && Math.abs(s) < 100)) {
                    lap.clear(); previous = null; continue;
                }
                Frame current = new Frame(t,clamp(p,0,1),r,s);
                if (previous != null && t > previous.time && t - previous.time < .3) {
                    if (previous.progress > .97 && current.progress < .03) {
                        double span = 1 - previous.progress + current.progress;
                        double part = span < 1e-9 ? .5 : (1 - previous.progress)/span;
                        Frame crossing = new Frame(lerp(previous.time,current.time,part),1,
                                (float)lerp(previous.rpm,current.rpm,part),(float)lerp(previous.steering,current.steering,part));
                        if (lap.size() > 8) {
                            if (crossing.time > lap.get(lap.size()-1).time) lap.add(crossing);
                            else lap.set(lap.size()-1,crossing);
                            double error = profileError(lap,target);
                            if (error < bestError) { best = lap.toArray(new Frame[0]); bestError = error; }
                        }
                        lap.clear();
                        if (crossing.time >= t) {
                            previous = current.atProgress(0);
                            lap.add(previous);
                            continue;
                        }
                        previous = crossing.atProgress(0);
                        lap.add(previous);
                    }
                    if (!lap.isEmpty()) {
                        if (t - lap.get(0).time > target.duration + 1 || current.progress + .003 < previous.progress)
                            lap.clear();
                        else {
                            current = current.atProgress(Math.max(lap.get(lap.size()-1).progress,current.progress));
                            lap.add(current);
                        }
                    }
                } else lap.clear();
                previous = current;
            }
            row += count;
        }
        return best;
    }

    private static double profileError(List<Frame> frames, Lap lap) {
        double start = frames.get(0).time;
        double durationError = Math.abs(frames.get(frames.size()-1).time - start - lap.duration);
        if (durationError > .20) return Double.POSITIVE_INFINITY;
        double squares = 0;
        int right = 1;
        for (int i = 1; i < 24; i++) {
            double progress = i / 24.0;
            while (frames.get(right).progress < progress) right++;
            Frame a = frames.get(right-1), b = frames.get(right);
            double fraction = (progress-a.progress)/(b.progress-a.progress);
            double error = lerp(a.time,b.time,fraction) - start - lap.at(progress*lap.length).time;
            if (Math.abs(error) > .65) return Double.POSITIVE_INFINITY;
            squares += error*error;
        }
        double rms = Math.sqrt(squares/23);
        return rms > .30 ? Double.POSITIVE_INFINITY : rms + durationError;
    }
}
