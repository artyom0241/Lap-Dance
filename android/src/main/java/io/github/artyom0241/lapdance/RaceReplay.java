package io.github.artyom0241.lapdance;

import java.util.Arrays;

import static io.github.artyom0241.lapdance.LapData.*;

final class RaceReplay {
    static final double HISTORY_SECONDS=4;
    static final double STEERING_RANGE=180;
    private static final int MAX_HISTORY_SAMPLES=2048;

    static final class Car {
        final Lap lap;
        double[] historyTime=new double[256], gas=new double[256], brake=new double[256], wheel=new double[256], handbrake=new double[256];
        Sample position;
        int count;
        double speed, rpm, steering, gear;
        private Object lastTelemetry;

        Car(Lap lap) { this.lap=lap; }
        boolean hasWheel() { return lap.has(Signal.STEER); }
        boolean finished() { return position.time>=lap.duration; }

        void read(double elapsed) {
            double time=Math.min(elapsed,lap.duration);
            Object telemetry=lap.rally() ? lap.ngp : lap.ibt;
            if (position!=null && position.time==time && lastTelemetry==telemetry) return;
            lastTelemetry=telemetry;
            position=lap.atTime(time);
            speed=lap.signal(position,Signal.SPEED,Double.NaN);
            rpm=lap.signal(position,Signal.RPM,Double.NaN);
            steering=lap.signal(position,Signal.STEER,Double.NaN);
            gear=lap.signal(position,Signal.GEAR,Double.NaN);
            readHistory(Math.max(lap.samples[0].time,position.time-HISTORY_SECONDS),position.time);
        }

        private void readHistory(double start,double end) {
            NgpTelemetry log=lap.rally() ? lap.ngp : null;
            int first=boundary(start,log,true), stop=boundary(end,log,false);
            int stride=Math.max(1,(stop-first+MAX_HISTORY_SAMPLES-1)/MAX_HISTORY_SAMPLES);
            if (first%stride!=0) first+=stride-first%stride;
            int inside=first<stop ? (stop-first-1)/stride+1 : 0;
            int needed=inside+(start<end ? 2 : 1);
            if (needed>historyTime.length) {
                int capacity=Math.max(needed,historyTime.length*2);
                historyTime=Arrays.copyOf(historyTime,capacity);
                gas=Arrays.copyOf(gas,capacity);
                brake=Arrays.copyOf(brake,capacity);
                wheel=Arrays.copyOf(wheel,capacity);
                handbrake=Arrays.copyOf(handbrake,capacity);
            }
            count=0;
            boolean hasWheel=hasWheel(), hasHandbrake=lap.has(Signal.HANDBRAKE);
            double range=lap.rally() ? 1 : STEERING_RANGE;
            if (start<end) append(lap.atTime(start),start,log,hasWheel,hasHandbrake,range);
            for (int i=first;i<stop;i+=stride) {
                Sample frame=log==null ? lap.samples[i] : position;
                double stamp=log==null ? frame.time : log.timeAt(i);
                append(frame,stamp,log,hasWheel,hasHandbrake,range);
            }
            append(position,end,log,hasWheel,hasHandbrake,range);
        }

        private int boundary(double time,NgpTelemetry log,boolean strict) {
            int low=0, high=log==null ? lap.samples.length : log.frameCount();
            while (low<high) {
                int mid=low+(high-low)/2;
                double stamp=log==null ? lap.samples[mid].time : log.timeAt(mid);
                if (stamp<time || strict && stamp==time) low=mid+1;
                else high=mid;
            }
            return low;
        }

        private void append(Sample frame,double stamp,NgpTelemetry log,boolean hasWheel,boolean hasHandbrake,double range) {
            int i=count++;
            historyTime[i]=stamp;
            gas[i]=log==null ? lap.signal(frame,Signal.GAS,Double.NaN) : log.at(stamp,Signal.GAS);
            brake[i]=log==null ? lap.signal(frame,Signal.BRAKE,Double.NaN) : log.at(stamp,Signal.BRAKE);
            if (hasHandbrake) handbrake[i]=log==null ? lap.signal(frame,Signal.HANDBRAKE,Double.NaN) : log.at(stamp,Signal.HANDBRAKE);
            if (hasWheel) {
                double steer=log==null ? lap.signal(frame,Signal.STEER,Double.NaN) : log.at(stamp,Signal.STEER);
                wheel[i]=(clamp(steer/range,-1,1)+1)/2;
            }
        }
    }

    final Car a,b;
    final double duration;
    double elapsed;
    private double origin,rate=1;
    private long anchor;
    boolean playing;

    RaceReplay(Comparison data) {
        a=new Car(data.a); b=data.hasReference() ? new Car(data.b) : null;
        duration=hasReference() ? Math.max(a.lap.duration,b.lap.duration) : a.lap.duration;
        seek(0);
    }

    boolean hasReference() { return b!=null; }

    double gap() {
        if (!hasReference() || a.lap.hasWorld()) return Double.NaN;
        if (a.finished() && b.finished()) return a.lap.duration-b.lap.duration;
        double station=Math.min(a.position.distance,b.position.distance);
        return a.lap.at(station).time-b.lap.at(station).time;
    }

    void play() {
        if (playing) return;
        if (elapsed>=duration) seek(0);
        anchor=System.nanoTime();
        playing=true;
    }

    void pause() {
        advance();
        playing=false;
        origin=elapsed;
    }

    void seek(double seconds) {
        setFrame(seconds);
        origin=elapsed;
        anchor=System.nanoTime();
        if (elapsed>=duration) playing=false;
    }

    void rate(double multiplier) {
        boolean resume=playing;
        pause();
        rate=multiplier;
        if (resume && elapsed<duration) play();
    }

    double rate() { return rate; }

    void advance() {
        if (!playing) return;
        setFrame(origin+(System.nanoTime()-anchor)*1e-9*rate);
        if (elapsed>=duration) playing=false;
    }

    private void setFrame(double seconds) {
        elapsed=clamp(seconds,0,duration);
        refreshInputs();
    }

    void refreshInputs() {
        a.read(elapsed);
        if (hasReference()) b.read(elapsed);
    }
}
