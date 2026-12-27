package io.github.artyom0241.lapdance;

import java.io.BufferedReader;
import java.io.IOException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

import static io.github.artyom0241.lapdance.LapData.*;

final class NgpTelemetry {
    private static final String[] NAMES={"speed","throttle","brake","gear","engineRotation","steering","handbrake"};
    final String filename;
    private final double[] times;
    private final double[][] values;
    private final boolean[] channels;

    private NgpTelemetry(String filename,double[] times,double[][] values,boolean[] channels) {
        this.filename=filename; this.times=times; this.values=values; this.channels=channels;
    }

    boolean has(Signal signal) { return channels[signal.ordinal()]; }
    int frameCount() { return times.length; }
    double timeAt(int index) { return times[index]; }

    double at(double time,Signal signal) {
        if (!has(signal) || !(time>=times[0] && time<=times[times.length-1])) return Double.NaN;
        int low=0,high=times.length-1;
        while (high-low>1) {
            int mid=(low+high)/2;
            if (times[mid]<=time) low=mid; else high=mid;
        }
        int column=signal.ordinal();
        double a=values[low][column],b=values[high][column];
        double mix=(time-times[low])/(times[high]-times[low]);
        if (mix>=1) return b;
        if (mix<=0 || signal==Signal.GEAR) return a;
        return lerp(a,b,mix);
    }

    static NgpTelemetry read(BufferedReader reader,String filename,Lap target) throws IOException {
        String[] names=null;
        String delimiter=null;
        int timeColumn=-1;
        for (int i=0;i<40;i++) {
            String line=reader.readLine();
            if (line==null) break;
            delimiter=line.indexOf('\t')>=0 ? "\t" : line.indexOf(';')>=0 ? ";" : line.indexOf(',')>=0 ? "," : "\\s+";
            names=line.replaceFirst("^[\ufeff# ]+","").split(delimiter,-1);
            timeColumn=column(names,"raceTime","time","time (s)");
            if (timeColumn>=0) break;
        }
        if (timeColumn<0) throw invalid();
        int totalSteps=column(names,"totalSteps"),stage=column(names,"stage","mapId");
        int x=column(names,"position.x"),y=column(names,"position.y"),z=column(names,"position.z");
        int[] columns=new int[NAMES.length];
        for (int i=0;i<columns.length;i++) columns[i]=column(names,NAMES[i]);
        if (columns[Signal.RPM.ordinal()]<0) columns[Signal.RPM.ordinal()]=column(names,"rpm");
        boolean[] has=new boolean[columns.length];
        List<Double> times=new ArrayList<>();
        List<double[]> values=new ArrayList<>(), positions=new ArrayList<>();
        int stageRows=0,matchingStage=0;
        double firstTick=Double.NaN,prior=Double.NaN,time=0,firstRaceTime=0;
        String line;
        long length=0;
        while ((line=reader.readLine())!=null) {
            length+=line.length()+1;
            if (length>512L*1024*1024) throw invalid();
            String[] fields=line.split(delimiter,-1);
            double clock=get(fields,timeColumn);
            if (!(clock>=0 && clock<86400)) continue;
            double tick=get(fields,totalSteps);
            if (values.isEmpty()) { firstRaceTime=clock; firstTick=tick; prior=clock; }
            else if (Double.isFinite(tick) && Double.isFinite(firstTick)) time=(tick-firstTick)/720;
            else {
                double elapsed=clock-prior;
                if (elapsed<=0) continue;
                time+=elapsed>1 ? .02 : elapsed;
            }
            prior=clock;
            time=Math.max(0,time);
            if (!times.isEmpty() && time<=times.get(times.size()-1)) continue;
            if (times.size()>=1000000) throw invalid();

            double stageId=get(fields,stage);
            if (stageId>0 && stageId==Math.floor(stageId)) {
                stageRows++;
                if (stageId==target.rallyMap) matchingStage++;
            }
            double[] row=new double[columns.length];
            for (int i=0;i<row.length;i++) {
                row[i]=get(fields,columns[i]);
                if (Double.isFinite(row[i])) has[i]=true;
            }
            positions.add(new double[]{get(fields,x),-get(fields,y),get(fields,z)});
            times.add(time);
            values.add(row);
        }
        boolean any=false;
        for (boolean present:has) any|=present;
        if (times.size()<2 || !any) throw invalid();
        if (stageRows>0 && 2*matchingStage<stageRows) throw wrongRun();

        double offset=firstRaceTime,scale=1,duration=times.get(times.size()-1);
        int anchors=0;
        List<double[]> matches=new ArrayList<>();
        for (int n=1;n<=9;n++) {
            int index=n*(times.size()-1)/10;
            double[] logged=positions.get(index);
            if (!Double.isFinite(logged[0]) || !Double.isFinite(logged[1])) continue;
            anchors++;
            double estimate=times.get(index)+firstRaceTime,window=Math.max(35,estimate*.18);
            double best=Double.POSITIVE_INFINITY,matchedTime=0;
            for (Sample sample:target.samples) {
                double difference=sample.time-estimate;
                if (difference>window) break;
                if (difference< -window) continue;
                double vertical=Double.isNaN(logged[2]) ? 0 : sample.z-logged[2];
                double error=Math.hypot(sample.x-logged[0],sample.y-logged[1])+Math.abs(vertical)+Math.abs(difference)*.03;
                if (error<best) { best=error; matchedTime=sample.time; }
            }
            if (best<8) matches.add(new double[]{times.get(index),matchedTime});
        }
        if (anchors>=3) {
            if (matches.size()<Math.max(3,anchors/2)) throw wrongRun();
            List<Double> slopes=new ArrayList<>(), offsets=new ArrayList<>();
            for (int i=0;i<matches.size();i++) for (int j=i+1;j<matches.size();j++) {
                double[] a=matches.get(i), b=matches.get(j);
                if (b[0]-a[0]>duration*.2) slopes.add((b[1]-a[1])/(b[0]-a[0]));
            }
            if (!slopes.isEmpty()) scale=clamp(median(slopes),.8,1.2);
            for (double[] match:matches) offsets.add(match[1]-match[0]*scale);
            offset=median(offsets);
        } else if (duration+firstRaceTime>target.duration*1.25+10 ||
                   (firstRaceTime<1 && duration+15<target.duration*.65)) throw wrongRun();
        double[] clock=new double[times.size()];
        for (int i=0;i<clock.length;i++) clock[i]=times.get(i)*scale+offset;
        return new NgpTelemetry(filename,clock,values.toArray(new double[0][]),has);
    }

    private static double median(List<Double> values) {
        Collections.sort(values);
        return values.get(values.size()/2);
    }

    private static int column(String[] columns,String... names) {
        for (int i=0;i<columns.length;i++)
            for (String name:names)
                if (clean(columns[i]).equalsIgnoreCase(name)) return i;
        return -1;
    }

    private static String clean(String s) {
        s=s.trim();
        return s.length()>1 && s.startsWith("\"") && s.endsWith("\"") ? s.substring(1,s.length()-1) : s;
    }

    private static double get(String[] fields,int index) {
        if (index<0 || index>=fields.length) return Double.NaN;
        try {
            double value=Double.parseDouble(clean(fields[index]));
            return Double.isFinite(value) ? value : Double.NaN;
        } catch (NumberFormatException ignored) { return Double.NaN; }
    }

    private static Problem invalid() {
        return new Problem("Choose a text NGP log with a raceTime column and at least one telemetry channel.",
                "Нужен текстовый лог NGP с колонкой raceTime и хотя бы одним каналом телеметрии.");
    }

    private static Problem wrongRun() {
        return new Problem("The log doesn't match the selected replay. Choose a recording of the same run.",
                "Лог не совпадает с выбранным реплеем. Выбери запись того же заезда.");
    }
}
