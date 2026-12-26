package io.github.artyom0241.lapdance;

import static io.github.artyom0241.lapdance.LapData.*;

final class RaceReplay {
    static final double HISTORY_SECONDS=4;
    static final double STEERING_RANGE=180;
    private static final int HISTORY_STEPS=120;

    static final class Car {
        final Lap lap;
        final double[] gas=new double[HISTORY_STEPS+1], brake=new double[HISTORY_STEPS+1], wheel=new double[HISTORY_STEPS+1], handbrake=new double[HISTORY_STEPS+1];
        Sample position;
        int count;
        double speed, rpm, steering, gear, historyWidth;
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
            double range=lap.rally() ? 1 : STEERING_RANGE;
            double start=Math.max(0,time-HISTORY_SECONDS);
            historyWidth=(time-start)/HISTORY_SECONDS;
            int intervals=(int)Math.ceil(historyWidth*HISTORY_STEPS);
            count=intervals+1;
            for (int i=0; i<count; i++) {
                double t=intervals==0 ? time : start+(time-start)*i/intervals;
                Sample frame=lap.atTime(t);
                gas[i]=lap.signal(frame,Signal.GAS,Double.NaN);
                brake[i]=lap.signal(frame,Signal.BRAKE,Double.NaN);
                if (lap.has(Signal.HANDBRAKE)) handbrake[i]=lap.signal(frame,Signal.HANDBRAKE,Double.NaN);
                if (hasWheel()) wheel[i]=(clamp(lap.signal(frame,Signal.STEER,Double.NaN)/range,-1,1)+1)/2;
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
