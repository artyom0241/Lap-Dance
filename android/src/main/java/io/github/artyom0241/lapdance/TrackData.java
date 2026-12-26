package io.github.artyom0241.lapdance;

import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;

import static io.github.artyom0241.lapdance.LapData.*;

final class TrackData {
    interface Source { InputStream open() throws IOException; }
    static final class Vec {
        final float x,y;
        Vec(double x,double y) { this.x = (float)x; this.y = (float)y; }
        Vec plus(Vec n, double offset) { return new Vec(x + n.x * offset, y + n.y * offset); }
    }

    static Vec at(Vec[] values, double fraction) {
        double index = clamp(fraction, 0, 1) * (values.length - 1);
        int left = (int)index;
        Vec a = values[left], b = values[Math.min(left + 1, values.length - 1)];
        return new Vec(lerp(a.x,b.x,index-left), lerp(a.y,b.y,index-left));
    }

    static final class Scene {
        final Vec[] center, routeA, routeB, left, right, labels;
        Scene(Vec[] center, Vec[] a, Vec[] b, Vec[] left, Vec[] right, Vec[] labels) {
            this.center = center; routeA = a; routeB = b; this.left = left; this.right = right;
            this.labels = labels;
        }
    }

    static final class Maps {
        final Scene diagram;
        final double closureError;
        final String title;
        Maps(Scene diagram, double closureError) {
            this(diagram, closureError, null);
        }
        Maps(Scene diagram, double closureError, String title) {
            this.diagram = diagram; this.closureError = closureError;
            this.title = title;
        }
    }

    static final class Navarra {
        final Vec[] diagram, diagramNormal, diagramLeft, diagramRight, labels;

        Navarra(InputStream diagramFile) throws IOException {
            ByteBuffer outline = buffer(diagramFile, 256 * 1024);
            if (outline.remaining() < 12 || outline.getInt() != 0x3144564e) throw invalid();
            int count = outline.getInt();
            if (count < 3 || count > 10000 || outline.remaining() != 4 + (count + 15) * 8) throw invalid();
            double width = number(outline);
            if (!(width >= 5 && width <= 30)) throw invalid();
            diagram = new Vec[count]; diagramNormal = new Vec[count]; labels = new Vec[15];
            diagramLeft = new Vec[count]; diagramRight = new Vec[count];
            for (int i = 0; i < count; i++) diagram[i] = vector(outline);
            for (int i = 0; i < labels.length; i++) labels[i] = vector(outline);
            int intervals = count - 1;
            if (diagram[0].x != diagram[intervals].x || diagram[0].y != diagram[intervals].y) throw invalid();
            for (int i = 0; i < intervals; i++) {
                Vec a = diagram[(i + intervals - 1) % intervals], b = diagram[(i + 1) % intervals];
                diagramNormal[i] = unit(new Vec(b.y - a.y, a.x - b.x));
            }
            diagramNormal[intervals] = diagramNormal[0];
            for (int i = 0; i < count; i++) {
                diagramLeft[i] = diagram[i].plus(diagramNormal[i], width / 2);
                diagramRight[i] = diagram[i].plus(diagramNormal[i], -width / 2);
            }
        }

        private static IOException invalid() { return new IOException("Invalid embedded Navarra map"); }
        private static Vec vector(ByteBuffer buffer) throws IOException { return new Vec(number(buffer), number(buffer)); }

        boolean supports(Lap lap) {
            double[] ends = { 1049.0703125, 2209.35009765625, 2858.373046875, 3887.38671875 };
            if (!lap.track.replace('\\','/').equalsIgnoreCase("navarra/speedlong") || lap.sectors.length != ends.length)
                return false;
            for (int i = 0; i < ends.length; i++)
                if (Math.abs(lap.sectors[i].end - ends[i]) > .75) return false;
            return true;
        }
    }

    private static Vec unit(Vec v) {
        double mag = Math.hypot(v.x,v.y);
        return mag < 1e-8 ? new Vec(0, -1) : new Vec(v.x/mag, v.y/mag);
    }

    static Maps build(Comparison data, Navarra track, Source catalog) throws IOException {
        if (data.axis!=null) {
            Vec[] center=new Vec[data.points.length],a=new Vec[center.length],b=data.hasReference() ? new Vec[center.length] : null;
            for (int i=0;i<center.length;i++) {
                Pair point=data.points[i];
                a[i]=new Vec(point.a.x,point.a.y);
                if (b!=null) b[i]=new Vec(point.b.x,point.b.y);
                center[i]=data.axis.referenceIsA ? a[i] : b[i];
            }
            return new Maps(new Scene(center,a,b,null,null,null),0);
        }
        if (track != null && track.supports(data.a)) return new Maps(project(data,track), 0, "Navarra Speed Circuit");
        Maps official = catalog == null ? null : OfficialTrackMaps.build(data, catalog);
        return official == null ? fallback(data) : official;
    }

    private static Scene project(Comparison data, Navarra track) {
        Vec[] center = new Vec[data.points.length], a = new Vec[center.length], b = data.hasReference() ? new Vec[center.length] : null;
        for (int i = 0; i < center.length; i++) {
            Pair p = data.points[i];
            double fraction = (double)i / (center.length - 1);
            center[i] = at(track.diagram, fraction);
            Vec n = unit(at(track.diagramNormal, fraction));
            a[i] = center[i].plus(n, p.a.lateral);
            if (b!=null) b[i] = center[i].plus(n, p.b.lateral);
        }
        return new Scene(center, a, b, track.diagramLeft,
                track.diagramRight, track.labels);
    }

    private static Maps fallback(Comparison data) {
        int n = data.points.length;
        double[] headings = new double[n], smooth = new double[n];
        for (int i = 0; i < n; i++) {
            int left = Math.max(0, i-1), right = Math.min(n-1,i+1);
            double width = (right - left) * data.step;
            Pair p = data.points[i], first = data.points[left], last = data.points[right];
            double a = p.a.yaw - Math.atan((last.a.lateral - first.a.lateral) / width);
            double middle = a;
            if (data.hasReference()) {
                double b = p.b.yaw - Math.atan((last.b.lateral - first.b.lateral) / width);
                middle += angle(b-a)/2;
            }
            headings[i] = i == 0 ? middle : headings[i-1] + angle(middle-headings[i-1]);
        }
        int radius = Math.min(12, Math.max(1, (int)Math.round(10 / data.step)));
        for (int i = 0; i < n; i++) {
            double total = 0, weights = 0;
            for (int j = Math.max(0,i-radius); j <= Math.min(n-1,i+radius); j++) {
                int w = radius+1-Math.abs(j-i);
                total += headings[j]*w;
                weights += w;
            }
            smooth[i] = total/weights;
        }
        Vec[] center = new Vec[n], a = new Vec[n], b = data.hasReference() ? new Vec[n] : null;
        center[0] = new Vec(0,0);
        for (int i = 1; i < n; i++) {
            double heading = (smooth[i-1]+smooth[i])/2;
            Vec before = center[i-1];
            center[i] = new Vec(before.x + Math.cos(heading)*data.step, before.y - Math.sin(heading)*data.step);
        }
        Vec residual = center[n-1];
        for (int i = 0; i < n; i++) {
            double share = i / (double)(n-1);
            center[i] = center[i].plus(residual, -share);
            Vec normal = new Vec(-Math.sin(smooth[i]),-Math.cos(smooth[i]));
            a[i] = center[i].plus(normal, data.points[i].a.lateral);
            if (b!=null) b[i] = center[i].plus(normal, data.points[i].b.lateral);
        }
        return new Maps(new Scene(center,a,b,null,null,null), Math.hypot(residual.x,residual.y));
    }
}
