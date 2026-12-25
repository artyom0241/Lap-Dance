package io.github.artyom0241.lapdance;

import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;

import static io.github.artyom0241.lapdance.LapData.*;

final class TrackData {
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
        final float[] coverage;
        Scene(Vec[] center, Vec[] a, Vec[] b, Vec[] left, Vec[] right, Vec[] labels, float[] coverage) {
            this.center = center; routeA = a; routeB = b; this.left = left; this.right = right;
            this.labels = labels; this.coverage = coverage;
        }
    }

    static final class Maps {
        final Scene diagram, photo;
        final double closureError;
        Maps(Scene diagram, Scene photo, double closureError) {
            this.diagram = diagram; this.photo = photo; this.closureError = closureError;
        }
    }

    static final class Navarra {
        final Vec[] geo, geoNormal, photoLeft, photoRight;
        final Vec[] diagram, diagramNormal, diagramLeft, diagramRight, labels;
        final float[] coverage;
        final double length;

        Navarra(InputStream axisFile, InputStream edgesFile, InputStream diagramFile) throws IOException {
            ByteBuffer axis = buffer(axisFile, 256 * 1024);
            if (axis.remaining() < 32 || axis.getInt() != 0x3152564e) throw invalid();
            length = axis.getDouble();
            int count = axis.getInt();
            if (!(length > 0) || count < 3 || count > 10000 || axis.remaining() != 16 + count * 16) throw invalid();
            coverage = new float[] {number(axis),number(axis),number(axis),number(axis)};
            if (!(coverage[2] > 0 && coverage[3] > 0)) throw invalid();
            geo = new Vec[count]; geoNormal = new Vec[count];
            for (int i = 0; i < count; i++) {
                geo[i] = vector(axis); geoNormal[i] = vector(axis);
            }
            ByteBuffer edges = buffer(edgesFile, 256 * 1024);
            if (edges.remaining() < 12 + count * 8 || edges.getInt() != 0x3153564e || edges.getInt() != count) throw invalid();
            photoLeft = new Vec[count]; photoRight = new Vec[count];
            for (int i = 0; i < count; i++) {
                photoLeft[i] = geo[i].plus(geoNormal[i], number(edges));
                photoRight[i] = geo[i].plus(geoNormal[i], -number(edges));
            }
            ByteBuffer outline = buffer(diagramFile, 256 * 1024);
            if (outline.remaining() != 12 + (count + 15) * 8 || outline.getInt() != 0x3144564e || outline.getInt() != count)
                throw invalid();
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

    static Maps build(Comparison data, Navarra track) {
        if (track == null || !track.supports(data.a)) return fallback(data);
        Scene diagram = project(data, track, false), photo = project(data, track, true);
        return new Maps(diagram, photo, 0);
    }

    private static Scene project(Comparison data, Navarra track, boolean photo) {
        Vec[] axis = photo ? track.geo : track.diagram;
        Vec[] normal = photo ? track.geoNormal : track.diagramNormal;
        Vec[] center = new Vec[data.points.length], a = new Vec[center.length], b = new Vec[center.length];
        for (int i = 0; i < center.length; i++) {
            Pair p = data.points[i];
            double fraction = photo ? p.distance / track.length : (double)i / (center.length - 1);
            center[i] = at(axis, fraction);
            Vec n = unit(at(normal, fraction));
            a[i] = center[i].plus(n, p.a.lateral);
            b[i] = center[i].plus(n, p.b.lateral);
        }
        return new Scene(center, a, b, photo ? track.photoLeft : track.diagramLeft,
                photo ? track.photoRight : track.diagramRight, photo ? null : track.labels, photo ? track.coverage : null);
    }

    private static Maps fallback(Comparison data) {
        int n = data.points.length;
        double[] headings = new double[n], smooth = new double[n];
        for (int i = 0; i < n; i++) {
            int left = Math.max(0, i-1), right = Math.min(n-1,i+1);
            double width = (right - left) * data.step;
            Pair p = data.points[i], first = data.points[left], last = data.points[right];
            double a = p.a.yaw - Math.atan((last.a.lateral - first.a.lateral) / width);
            double b = p.b.yaw - Math.atan((last.b.lateral - first.b.lateral) / width);
            double middle = a + angle(b-a)/2;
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
        Vec[] center = new Vec[n], a = new Vec[n], b = new Vec[n];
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
            b[i] = center[i].plus(normal, data.points[i].b.lateral);
        }
        return new Maps(new Scene(center,a,b,null,null,null,null), null, Math.hypot(residual.x,residual.y));
    }
}
