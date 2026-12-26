package io.github.artyom0241.lapdance;

import java.io.IOException;
import java.nio.ByteBuffer;
import java.util.ArrayList;
import java.util.List;

import static io.github.artyom0241.lapdance.LapData.*;

final class RbrReplay {
    private static final int BLOCK_SIZE=1024, FRAME_SIZE=32, STRIDE=4;
    // RPL position records do not carry timestamps.
    private static final double FRAMES_PER_SECOND=144;

    static Lap read(ByteBuffer data,String name) throws IOException {
        int size=data.limit();
        if (size<64 || data.getInt(4)!=size || data.getInt(8)!=8) throw invalid();
        int map=data.getInt(28);
        if (map<0 || map>100000) throw invalid();

        List<Sample> points=null;
        for (int pos=36;pos<=size-12;pos+=4) {
            if (data.getInt(pos)!=5 || data.getInt(pos+8)!=BLOCK_SIZE) continue;
            int blocks=data.getInt(pos+4);
            if (blocks<1 || (blocks-1L)*(4+BLOCK_SIZE*FRAME_SIZE)+pos+12>=size) continue;
            points=frames(data,pos+8,blocks);
            if (points!=null) break;
        }
        if (points==null || points.size()<3 || points.get(points.size()-1).distance<1) throw invalid();

        int start=0;
        while (start<points.size()-2 && points.get(start).distance<.25) start++;
        start=Math.max(0,start-4);
        double origin=points.get(start).time, distance=points.get(start).distance;
        Sample[] result=new Sample[points.size()-start];
        for (int i=start;i<points.size();i++) {
            Sample point=points.get(i);
            Sample left=points.get(Math.max(start,i-5)), right=points.get(Math.min(points.size()-1,i+5));
            double span=right.time-left.time;
            double speed=span>0 ? (right.distance-left.distance)*3.6/span : 0;
            result[i-start]=new Sample(point.distance-distance,point.time-origin,0,point.x,point.y,point.z,speed,point.jump);
        }
        Sample last=result[result.length-1];
        return new Lap(name, text(data,12,16), "RBR · "+map, "RBR RSF", false,last.time,last.distance,
                new Sector[0],result,map,Format.RBR);
    }

    private static List<Sample> frames(ByteBuffer data,int offset,int blocks) {
        List<Sample> points=new ArrayList<>();
        Sample previous=null;
        double distance=0;
        int frame=0;
        for (int block=0;block<blocks;block++) {
            if (offset>data.limit()-4) return null;
            int count=data.getInt(offset);
            offset+=4;
            if (count<1 || count>BLOCK_SIZE || (block+1<blocks && count!=BLOCK_SIZE)
                    || count*FRAME_SIZE>data.limit()-offset) return null;
            for (int j=0;j<count;j++,frame++,offset+=FRAME_SIZE) {
                double x=data.getFloat(offset), y=-data.getFloat(offset+4), z=data.getFloat(offset+8);
                double norm=0;
                for (int k=16;k<FRAME_SIZE;k+=4) {
                    double q=data.getFloat(offset+k);
                    norm+=q*q;
                }
                if (!(norm>.95 && norm<1.05) || !(Math.abs(x)<200000 && Math.abs(y)<200000 && Math.abs(z)<200000))
                    return null;
                double move=previous==null ? 0 : Math.hypot(x-previous.x,y-previous.y);
                boolean jump=move>4;
                if (jump && points.get(points.size()-1).time<previous.time) points.add(previous);
                if (!jump) distance+=move;
                Sample point=new Sample(distance,frame/FRAMES_PER_SECOND,0,x,y,z,0,jump);
                if (frame%STRIDE==0 || jump || (block+1==blocks && j+1==count)) points.add(point);
                previous=point;
            }
        }
        return points;
    }

    private static Problem invalid() {
        return new Problem("Couldn't read the trajectory. RSF .rpl replays in version 8 are supported.",
                "Не удалось прочитать траекторию. Поддерживаются реплеи RSF .rpl версии 8.");
    }

    static final class Axis {
        final Lap reference;
        final boolean referenceIsA;
        final Sample[] projected;

        Axis(Lap first,Lap second) throws IOException {
            reference=second!=null && second.length>first.length ? second : first;
            referenceIsA=reference==first;
            Lap other=referenceIsA ? second : first;
            projected=other==null ? null : project(other,reference);
        }

        private static Sample[] project(Lap other,Lap reference) throws IOException {
            int cursor=0, steps=Math.max(2,(int)Math.ceil(reference.length/2));
            Sample[] line=new Sample[steps+1];
            for (int i=0;i<=steps;i++) line[i]=reference.at(i*reference.length/steps);
            List<Sample> aligned=new ArrayList<>();
            double last=-1,reach=0;
            Sample previous=other.samples[0];
            boolean interrupted=false;
            for (Sample sample:other.samples) {
                double movement=Math.hypot(sample.x-previous.x,sample.y-previous.y);
                previous=sample;
                if (sample.jump) { reach=Math.min(2000,reach+movement*1.5); interrupted=true; }
                int end=Math.min(steps-1,cursor+12+(int)Math.ceil(reach/2));
                double best=Double.POSITIVE_INFINITY,station=0,lateral=0;
                int selected=cursor;
                for (int i=Math.max(0,cursor-3);i<=end;i++) {
                    Sample a=line[i], b=line[i+1];
                    double dx=b.x-a.x, dy=b.y-a.y, size=dx*dx+dy*dy;
                    if (size<.0001 || size>64) continue;
                    double x=sample.x-a.x,y=sample.y-a.y;
                    double t=clamp((x*dx+y*dy)/size,0,1);
                    double ex=x-t*dx,ey=y-t*dy,error=ex*ex+ey*ey;
                    if (error>=best) continue;
                    best=error;
                    selected=i;
                    station=lerp(a.distance,b.distance,t);
                    lateral=(dy*x-dx*y)/Math.sqrt(size);
                }
                if (best>=400) { reach=Math.min(2000,reach+movement); interrupted=true; continue; }
                if (station<=last+.01) continue;
                cursor=selected;
                reach=0;
                aligned.add(sample.atStation(station,sample.time,lateral,interrupted));
                interrupted=false;
                last=station;
            }
            if (aligned.size()<2) throw new Problem("Couldn't align the trajectories. Check the stage configuration.",
                    "Траектории не удалось совместить. Проверь конфигурацию допа.");
            return aligned.toArray(new Sample[0]);
        }

        Pair at(double distance) {
            Sample base=reference.at(distance), other=null;
            if (projected!=null) {
                other=Lap.interpolate(projected,distance,false);
                if (distance<projected[0].distance || distance>projected[projected.length-1].distance)
                    other=other.atStation(other.distance,Double.NaN,other.lateral,false);
            }
            Sample a=referenceIsA ? base : other, b=referenceIsA ? other : base;
            return new Pair(distance,a,b,a.speed,b==null ? Double.NaN : b.speed);
        }
    }
}
