package io.github.artyom0241.lapdance;

import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

import static io.github.artyom0241.lapdance.LapData.*;
import static io.github.artyom0241.lapdance.TrackData.*;

final class OfficialTrackMaps {
    private static final int HEADING_SAMPLES = 96;

    static Maps build(Comparison data, Source catalog) throws IOException {
        String key = data.a.track.replace('\\','/').toLowerCase(Locale.ROOT)+".map";
        try (InputStream raw = catalog.open(); ZipInputStream zip = new ZipInputStream(raw)) {
            for (ZipEntry entry; (entry = zip.getNextEntry()) != null; ) {
                if (entry.getName().equals(key)) return read(data, buffer(zip, 128*1024));
            }
        }
        return null;
    }

    private static Maps read(Comparison data, ByteBuffer file) {
        if (file.remaining()<28 || file.getInt()!=0x314d5249) return null;
        int count=file.getInt(), labelCount=file.getInt(), flags=file.getInt();
        double length=file.getFloat(), phase=file.getFloat();
        int titleBytes=file.getInt();
        if (count<3 || count>8000 || labelCount<0 || labelCount>200 || (flags & ~1)!=0 ||
                !(length==0 || length>0 && Math.abs(data.a.length/length-1)<=.14) || !(phase>=-1 && phase<1) ||
                titleBytes<0 || titleBytes>512 || file.remaining()!=titleBytes+count*12+labelCount*8)
            return null;
        byte[] title=new byte[titleBytes]; file.get(title);
        Vec[] route=new Vec[count], labels=new Vec[labelCount];
        float[] radii=new float[count];
        for (int i=0;i<count;i++) {
            route[i]=new Vec(file.getFloat(),file.getFloat());
            radii[i]=file.getFloat();
            if (!(Math.abs(route[i].x)<=10000 && Math.abs(route[i].y)<=10000 && radii[i]>0 && radii[i]<300))
                return null;
        }

        boolean closed=(flags & 1)!=0;
        double span=closed ? distance(route[0], route[count-1]) : 0;
        for (int i=1;i<count;i++) span+=distance(route[i-1],route[i]);
        if (span<=0) return null;
        double scale=data.a.length/span;
        for (int i=0;i<labelCount;i++) labels[i]=new Vec(file.getFloat()*scale,file.getFloat()*scale);
        Match match=match(data.a,route,phase,closed);
        if (match==null) return null;

        int size=data.points.length;
        Vec[] center=new Vec[size], a=new Vec[size], left=new Vec[size], right=new Vec[size];
        Vec[] b=data.hasReference() ? new Vec[size] : null;
        double halfWindow=Math.max(.75/count,2.5/data.a.length);
        for (int i=0;i<size;i++) {
            double progress=match.start+match.direction*data.points[i].distance/data.a.length;
            Vec point=point(route,closed,progress);
            Vec before=point(route,closed,progress-match.direction*halfWindow);
            Vec after=point(route,closed,progress+match.direction*halfWindow);
            double norm=distance(before,after);
            if (norm<.001) return null;
            Vec side=new Vec((after.y-before.y)/norm,(before.x-after.x)/norm);
            center[i]=new Vec(point.x*scale,point.y*scale);
            a[i]=center[i].plus(side,data.points[i].a.lateral);
            if (b!=null) b[i]=center[i].plus(side,data.points[i].b.lateral);
            double index=index(count,closed,progress);
            int first=(int)index, next=next(first,count,closed);
            double radius=lerp(radii[first],radii[next],index-first)*scale;
            left[i]=center[i].plus(side,radius);
            right[i]=center[i].plus(side,-radius);
        }
        return new Maps(new Scene(center,a,b,left,right,labels),0,new String(title,StandardCharsets.UTF_8));
    }

    private static Match match(Lap lap, Vec[] route, double officialStart, boolean closed) {
        double[] measured=new double[HEADING_SAMPLES];
        for (int i=0;i<measured.length;i++) {
            double station=lap.length*(i+.5)/measured.length;
            double from=Math.max(0,station-6), to=Math.min(lap.length,station+6);
            double slope=(lap.at(to).lateral-lap.at(from).lateral)/(to-from);
            measured[i]=-lap.at(station).yaw+Math.atan(slope);
        }
        Match best=null;
        int phases=officialStart<0 && closed ? HEADING_SAMPLES : 1;
        for (int direction=-1;direction<=1;direction+=2)
            for (int i=0;i<phases;i++) {
                double start=closed ? officialStart<0 ? (double)i/phases : officialStart : direction<0 ? 1 : 0;
                double window=1.25/route.length, x=0, y=0;
                for (int k=0;k<measured.length;k++) {
                    double station=start+direction*(k+.5)/measured.length;
                    Vec before=point(route,closed,station-direction*window);
                    Vec after=point(route,closed,station+direction*window);
                    double error=Math.atan2(after.y-before.y,after.x-before.x)-measured[k];
                    x+=Math.cos(error); y+=Math.sin(error);
                }
                double score=(x*x+y*y)/(measured.length*measured.length);
                if (best==null || best.score<score) best=new Match(start,direction,score);
            }
        return best!=null && best.score>=.49 ? best : null;
    }

    private static final class Match {
        final double start,score;
        final int direction;
        Match(double start,int direction,double score) { this.start=start; this.direction=direction; this.score=score; }
    }

    private static Vec point(Vec[] route, boolean closed, double station) {
        double index=index(route.length,closed,station);
        int a=(int)index, b=next(a,route.length,closed);
        return new Vec(lerp(route[a].x,route[b].x,index-a),lerp(route[a].y,route[b].y,index-a));
    }

    private static int next(int a, int count, boolean closed) {
        return a+1<count ? a+1 : closed ? 0 : a;
    }

    private static double index(int count, boolean closed, double station) {
        return closed ? Math.min((station-Math.floor(station))*count,count-1e-9) : clamp(station,0,1)*(count-1);
    }

    private static double distance(Vec a, Vec b) { return Math.hypot(a.x-b.x,a.y-b.y); }
}
