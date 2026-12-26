package io.github.artyom0241.lapdance;

import static io.github.artyom0241.lapdance.LapData.*;

final class RaceReplay {
    static final double HISTORY_SECONDS=4;
    static final double STEERING_RANGE=180;
    private static final int HISTORY_STEPS=120;

    static final class Car {
        final Lap lap;
        final double[] gas=new double[HISTORY_STEPS+1], brake=new double[HISTORY_STEPS+1], wheel=new double[HISTORY_STEPS+1];
        Sample position;
        int count;
        double speed, rpm, steering, historyWidth;
        private IbtLap lastTelemetry;

        Car(Lap lap) { this.lap=lap; }
        boolean hasWheel() { return lap.ibt!=null && lap.ibt.hasSteering; }
        boolean finished() { return position.time>=lap.duration; }

        void read(double elapsed) {
            double time=Math.min(elapsed,lap.duration);
            IbtLap ibt=lap.ibt;
            if (position!=null && position.time==time && lastTelemetry==ibt) return;
            lastTelemetry=ibt;
            position=lap.atTime(time);
            speed=lap.speed(position.distance);
            boolean hasSteering=hasWheel();
            rpm=ibt==null ? Double.NaN : ibt.at(time,true);
            steering=ibt==null ? Double.NaN : ibt.at(time,false);
            double start=Math.max(0,time-HISTORY_SECONDS);
            historyWidth=(time-start)/HISTORY_SECONDS;
            int intervals=(int)Math.ceil(historyWidth*HISTORY_STEPS);
            count=intervals+1;
            int sample=lap.sampleBeforeTime(start);
            for (int i=0; i<count; i++) {
                double t=intervals==0 ? time : start+(time-start)*i/intervals;
                while (sample<lap.samples.length-2 && lap.samples[sample+1].time<t) sample++;
                Sample a=lap.samples[sample], b=lap.samples[sample+1];
                double mix=(t-a.time)/(b.time-a.time);
                gas[i]=lerp(a.gas,b.gas,mix);
                brake[i]=lerp(a.brake,b.brake,mix);
                if (hasSteering) wheel[i]=(clamp(ibt.at(t,false)/STEERING_RANGE,-1,1)+1)/2;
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
        if (!hasReference()) return Double.NaN;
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
