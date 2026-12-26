package io.github.artyom0241.lapdance;

import java.io.DataInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

import static io.github.artyom0241.lapdance.LapData.*;

final class CircuitReplay {
    private static final int AC_CAR_BYTES=256, MAX_FRAMES=500000;

    static Lap assetto(InputStream input,String name) throws IOException {
        DataInputStream in=new DataInputStream(input);
        if (integer(in)!=16) throw new Problem("Choose a classic Assetto Corsa .acreplay replay in version 16.",
                "Нужен классический реплей Assetto Corsa .acreplay версии 16.");
        double interval=Double.longBitsToDouble(Long.reverseBytes(in.readLong()))/1000;
        text(in);
        String track=text(in),config=text(in);
        int cars=integer(in);
        integer(in);
        int frames=integer(in),objects=integer(in);
        if (!(interval>=.001 && interval<=2) || track.isEmpty() || cars<1 || frames<2 || objects<0) throw invalid();
        long block=4L+objects*12L;
        if (block>Long.MAX_VALUE/frames) throw invalid();
        skip(in,block*frames);
        String car=text(in),driver=text(in);
        text(in); text(in); text(in);
        int count=integer(in),wings=integer(in);
        if (count<2 || count>MAX_FRAMES || wings<0 || wings>256) throw invalid();
        skip(in,20);
        List<Sample> points=new ArrayList<>(count);
        int first=0,bestStart=0,bestEnd=-1,lapNumber=-1,lastClock=0;
        double bestSeconds=Double.POSITIVE_INFINITY;
        byte[] bytes=new byte[AC_CAR_BYTES];
        ByteBuffer frame=ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN);
        // The first car is the default driver. Use its fastest complete lap if recorded.
        for (int i=0;i<count;i++) {
            in.readFully(bytes);
            int clock=frame.getInt(220),lap=bytes[246]&255;
            if (i==0 && clock>3000*interval) first=-1;
            if (i>0 && (lap!=lapNumber || clock<lastClock-1000)) {
                double lapSeconds=Integer.toUnsignedLong(frame.getInt(224))/1000.0, recorded=(i-first)*interval;
                if (first>=0 && lapSeconds>=3 && Math.abs(recorded-lapSeconds)<Math.max(.2,lapSeconds*.004) &&
                        lapSeconds<bestSeconds) {
                    bestStart=first;
                    bestEnd=i;
                    bestSeconds=lapSeconds;
                }
                first=i;
            }
            lapNumber=lap;
            lastClock=clock;
            double vx=half(frame,164),vy=half(frame,166),vz=half(frame,168);
            points.add(new Sample(0,i*interval,0,number(frame,0),number(frame,8),number(frame,4),
                    Math.sqrt(vx*vx+vy*vy+vz*vz)*3.6,false,(bytes[244]&255)/255.0,(bytes[245]&255)/255.0,
                    (bytes[234]&255)-1,half(frame,170),half(frame,212),Double.NaN));
            if (i+1<count) skip(in,20+wings*4);
        }
        String key=config.isEmpty() ? track : track+"/"+config;
        return lap(name,driver,key,car,Format.ASSETTO,points,bestEnd<0 ? 0 : bestStart,
                bestEnd<0 ? count-1 : bestEnd,bestEnd<0 ? 0 : bestSeconds);
    }

    static Lap liveForSpeed(InputStream input,String name) throws IOException {
        DataInputStream in=new DataInputStream(input);
        byte[] bytes=new byte[188];
        in.readFully(bytes);
        ByteBuffer header=ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN);
        if (!LapData.text(header,0,6).equals("LFSRAF") || bytes[8]!=2) throw invalid();
        int offset=header.getShort(12)&65535,stride=header.getShort(14)&65535,count=header.getInt(20);
        if (offset<bytes.length || stride<64 || count<2 || count>MAX_FRAMES) throw invalid();
        String track=LapData.text(header,24,4);
        if (track.isEmpty()) track=LapData.text(header,96,32)+"/"+LapData.text(header,128,16);
        String driver=LapData.text(header,32,32).replaceAll("\\^[0-9]",""),car=LapData.text(header,64,32);
        double interval=bytes[9]==0 ? .01 : (bytes[9]&255)/1000.0;
        int splits=bytes[171]&255;
        double finish=splits>=1 && splits<=4 ? header.getInt(168+splits*4)/1000.0 : 0;
        if (!(finish>0 && Math.abs(finish-(count-1)*interval)<Math.max(.25,interval*2))) finish=0;
        skip(in,offset-bytes.length);
        byte[] row=new byte[64];
        ByteBuffer frame=ByteBuffer.wrap(row).order(ByteOrder.LITTLE_ENDIAN);
        List<Sample> points=new ArrayList<>(count);
        for (int i=0;i<count;i++) {
            in.readFully(row);
            points.add(new Sample(0,i*interval,0,frame.getInt(32)/65536.0,-(frame.getInt(36)/65536.0),
                    frame.getInt(40)/65536.0,number(frame,24)*3.6,false,number(frame,0),number(frame,4),
                    (row[20]&255)-1,number(frame,44)*30/Math.PI,number(frame,8)*180/Math.PI,number(frame,16)));
            skip(in,stride-row.length);
        }
        return lap(name,driver,track,car,Format.LFS,points,0,count-1,finish);
    }

    private static Lap lap(String file,String driver,String track,String car,Format format,List<Sample> points,
            int first,int last,double finish) throws IOException {
        double origin=points.get(first).time,span=points.get(last).time-origin;
        double factor=finish>0 ? finish/span : 1,distance=0;
        Sample[] samples=new Sample[last-first+1];
        for (int i=first;i<=last;i++) {
            Sample p=points.get(i),prev=i==first ? p : points.get(i-1);
            double move=Math.hypot(p.x-prev.x,p.y-prev.y),elapsed=p.time-prev.time;
            boolean jump=move>Math.max(8,150*elapsed);
            if (!jump) distance+=move;
            double speed=Double.isNaN(p.speed) ? (!jump && elapsed>0 ? move*3.6/elapsed : 0) : p.speed;
            samples[i-first]=new Sample(distance,(p.time-origin)*factor,0,p.x,p.y,p.z,speed,jump,
                    p.gas,p.brake,p.gear,p.rpm,p.steering,p.handbrake);
        }
        if (distance<1) throw invalid();
        return new Lap(file,driver,track,car,false,samples[samples.length-1].time,distance,new Sector[0],samples,-1,format);
    }

    private static int integer(DataInputStream input) throws IOException { return Integer.reverseBytes(input.readInt()); }

    private static String text(DataInputStream input) throws IOException {
        int length=integer(input);
        if (length<0 || length>16384) throw invalid();
        byte[] value=new byte[length];
        input.readFully(value);
        return new String(value,StandardCharsets.UTF_8).trim();
    }

    private static void skip(DataInputStream input,long remaining) throws IOException {
        while (remaining>0) {
            long skipped=input.skip(remaining);
            if (skipped==0) {
                if (input.read()==-1) throw invalid();
                skipped=1;
            }
            remaining-=skipped;
        }
    }

    private static double number(ByteBuffer bytes,int offset) throws IOException {
        double value=bytes.getFloat(offset);
        if (!(Math.abs(value)<1000000)) throw invalid();
        return value;
    }

    private static double half(ByteBuffer bytes,int offset) {
        int bits=bytes.getShort(offset)&65535, exponent=(bits>>10)&31, mantissa=bits&1023;
        double magnitude=exponent==31 ? Double.NaN : exponent==0 ? mantissa/16777216.0 :
                Math.scalb(1+mantissa/1024.0,exponent-15);
        return bits<32768 ? magnitude : -magnitude;
    }

    private static Problem invalid() {
        return new Problem("This recording is invalid or does not contain usable driving data.",
                "Запись повреждена или в ней нет пригодных данных заезда.");
    }
}
