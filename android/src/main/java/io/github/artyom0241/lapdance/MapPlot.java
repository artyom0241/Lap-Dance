package io.github.artyom0241.lapdance;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Matrix;
import android.graphics.RectF;
import android.graphics.Path;
import android.graphics.Typeface;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;

import static io.github.artyom0241.lapdance.LapData.*;
import static io.github.artyom0241.lapdance.TrackData.*;

final class MapPlot extends View implements Workspace.Listener {
    private final Workspace state;
    private final RaceReplay replay;
    private final Colors colors;
    private final boolean english;
    private final Paint pen = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.FILTER_BITMAP_FLAG);
    private final float dp, slop;
    private final Path road = new Path(), routeA = new Path(), routeB = new Path(), range = new Path();
    private Bitmap background;
    private Scene scene;
    private double centerX, centerY, scale = 1, rotation, cos = 1, sin;
    private boolean dirty = true, navigated, selecting, moved, multi;
    private boolean following;
    Runnable followChanged;
    private float downX, downY, lastX, lastY, span, fingerAngle;
    private double first;
    private float baseScale = 1;

    MapPlot(Context context, Workspace state, Colors colors, boolean english) {
        this(context,state,colors,english,null);
    }

    MapPlot(Context context, Workspace state, Colors colors, boolean english,RaceReplay replay) {
        super(context);
        this.state = state; this.colors = colors; this.english = english; this.replay=replay;
        dp = getResources().getDisplayMetrics().density;
        slop = ViewConfiguration.get(context).getScaledTouchSlop();
        pen.setStrokeCap(Paint.Cap.ROUND);
        pen.setStrokeJoin(Paint.Join.ROUND);
        setClickable(true);
        setContentDescription(english ? "Track map and driving lines" : "Карта трассы и траектории");
        sceneChanged();
    }

    void selection(boolean on) { selecting = on; }
    void fitWhole() {
        if (state.data == null) return;
        follow(false);
        turn(0);
        fit(0,state.data.length);
    }

    void restore(MapPlot other) {
        if (other == null || scene != other.scene) return;
        centerX = other.centerX; centerY = other.centerY;
        scale = other.scale; baseScale = other.baseScale;
        turn(other.rotation); navigated = other.navigated;
        following=other.following;
        refresh();
    }

    @Override public void changed(int flags) {
        if ((flags & Workspace.DATA) != 0) {
            sceneChanged();
            if (scene != null) fit(state.start,state.end);
        } else if ((flags & Workspace.MODE) != 0) refresh();
        else if ((flags & Workspace.RANGE) != 0) {
            if (state.focusMap()) fit(state.start,state.end);
            else refresh();
        } else postInvalidateOnAnimation();
    }

    private void sceneChanged() {
        scene = state.data == null ? null : state.data.maps.diagram;
        road.reset(); routeA.reset(); routeB.reset();
        if (scene != null) {
            if (scene.left != null) closedRibbon(road,scene.left,scene.right,0,1);
            if (state.data.a.hasWorld()) {
                rallyPath(routeA,state.data.a);
                if (state.data.b!=null) rallyPath(routeB,state.data.b);
            } else {
                line(routeA,scene.routeA,0,1);
                line(routeB,scene.routeB,0,1);
            }
        }
        refresh();
    }

    @Override protected void onSizeChanged(int w,int h,int oldW,int oldH) {
        background = null;
        if (scene != null && !navigated) fit(state.start,state.end);
        else refresh();
        if (following) raceFrame(true);
    }

    boolean following() { return following; }

    void follow(boolean value) {
        if (replay==null || following==value) return;
        following=value;
        if (following) raceFrame(true);
        else refresh();
        if (followChanged!=null) followChanged.run();
    }

    void raceFrame(boolean snap) {
        int w=getWidth(),h=getHeight();
        if (following && scene!=null && w>1 && h>1) {
            Vec a=raceWorld(scene.routeA,replay.a.position);
            Vec b=replay.hasReference() ? raceWorld(scene.routeB,replay.b.position) : a;
            centerX=(a.x+b.x)*.5; centerY=(a.y+b.y)*.5;
            double dx=b.x-a.x, dy=b.y-a.y;
            double wSafe=Math.min(w*.72,Math.max(1,w-50*dp)),hSafe=Math.min(h*.72,Math.max(1,h-50*dp));
            double target=Math.min(Math.min(w,h)/190.0,Math.min(wSafe/Math.max(1,Math.abs(dx*cos-dy*sin)),
                hSafe/Math.max(1,Math.abs(dx*sin+dy*cos))));
            scale=snap || target<scale ? target : scale+(target-scale)*.12;
            navigated=true;
        }
        postInvalidateOnAnimation();
    }

    private void refresh() { dirty = true; postInvalidateOnAnimation(); }

    @Override protected void onDetachedFromWindow() {
        super.onDetachedFromWindow();
        background=null; dirty=true;
    }

    private void turn(double value) {
        rotation = angle(value);
        cos = Math.cos(rotation); sin = Math.sin(rotation);
    }

    private void fit(double start,double end) {
        if (scene == null || getWidth() < 2 || getHeight() < 2) return;
        double left = Double.POSITIVE_INFINITY, top = left, right = -left, bottom = -left;
        int from = Math.max(0,(int)Math.floor(start / state.data.step));
        int to = Math.min(scene.routeA.length - 1,(int)Math.ceil(end / state.data.step));
        for (int i = from; i <= to; i++) {
            Vec a = scene.routeA[i], b = scene.routeB==null ? a : scene.routeB[i];
            double ax = a.x*cos-a.y*sin, ay = a.x*sin+a.y*cos;
            double bx = b.x*cos-b.y*sin, by = b.x*sin+b.y*cos;
            left = Math.min(left,Math.min(ax,bx)); right = Math.max(right,Math.max(ax,bx));
            top = Math.min(top,Math.min(ay,by)); bottom = Math.max(bottom,Math.max(ay,by));
        }
        if (state.data.a.hasWorld() && !state.section()) {
            RectF box=new RectF();
            routeA.computeBounds(box,true);
            if (state.data.b!=null) {
                RectF second=new RectF();
                routeB.computeBounds(second,true);
                box.union(second);
            }
            Matrix rotate=new Matrix();
            rotate.setRotate((float)Math.toDegrees(rotation));
            rotate.mapRect(box);
            left=box.left; right=box.right; top=box.top; bottom=box.bottom;
        }
        double pad = Math.max(14,Math.max(right-left,bottom-top)*.095);
        scale = Math.min((getWidth()-16*dp)/(right-left+2*pad), (getHeight()-16*dp)/(bottom-top+2*pad));
        scale = Math.max(.01,scale);
        baseScale = (float)scale;
        double x = (left+right)/2, y = (top+bottom)/2;
        centerX = x*cos+y*sin; centerY = -x*sin+y*cos;
        navigated = false;
        refresh();
    }

    private Vec world(double x,double y) {
        double u = (x-getWidth()/2.0)/scale, v = (y-getHeight()/2.0)/scale;
        return new Vec(centerX+u*cos+v*sin,centerY-u*sin+v*cos);
    }

    private Vec screen(Vec p) {
        double x = p.x-centerX, y = p.y-centerY;
        return new Vec(getWidth()/2.0+(x*cos-y*sin)*scale,getHeight()/2.0+(x*sin+y*cos)*scale);
    }

    private void transform(Canvas c) {
        c.translate(getWidth()/2f,getHeight()/2f);
        c.rotate((float)Math.toDegrees(rotation));
        c.scale((float)scale,(float)scale);
        c.translate((float)-centerX,(float)-centerY);
    }

    private void fill(int color) { pen.setStyle(Paint.Style.FILL); pen.setColor(color); }
    private void stroke(int color,double width) { pen.setStyle(Paint.Style.STROKE); pen.setColor(color); pen.setStrokeWidth((float)width); }

    private static void line(Path path,Vec[] points,double from,double to) {
        if (points==null) return;
        int n = points.length-1;
        Vec start = at(points,from), end = at(points,to);
        path.moveTo(start.x,start.y);
        for (int i = (int)Math.floor(from*n)+1; i < Math.ceil(to*n); i++) path.lineTo(points[i].x,points[i].y);
        path.lineTo(end.x,end.y);
    }

    private static void rallyPath(Path path,Lap lap) {
        Sample previous=lap.samples[0];
        path.moveTo((float)previous.x,(float)previous.y);
        for (int i=1;i<lap.samples.length;i++) {
            Sample next=lap.samples[i];
            boolean last=i==lap.samples.length-1;
            if (!last && !next.jump && !lap.samples[i+1].jump && next.distance-previous.distance<.8) continue;
            if (next.jump) path.moveTo((float)next.x,(float)next.y);
            else path.lineTo((float)next.x,(float)next.y);
            previous=next;
        }
    }

    private static void closedRibbon(Path p,Vec[] left,Vec[] right,double from,double to) {
        line(p,left,from,to);
        Vec r = at(right,to);
        p.lineTo(r.x,r.y);
        int n = right.length-1;
        for (int i = (int)Math.ceil(to*n)-1; i > Math.floor(from*n); i--) p.lineTo(right[i].x,right[i].y);
        r = at(right,from); p.lineTo(r.x,r.y); p.close();
        p.setFillType(Path.FillType.WINDING);
    }

    private int colorA() {
        return state.mode!=Workspace.LINES && scene.labels != null && !colors.light ? Colors.mix(colors.red,0xff000000,.24) : colors.red;
    }

    private int colorB() {
        return state.mode!=Workspace.LINES && scene.labels != null && !colors.light ? Colors.mix(colors.blue,0xff000000,.29) : colors.blue;
    }

    private void lines(Canvas canvas,Path a,Path b,int alpha) {
        stroke(Colors.alpha(colorA(),alpha),1.8*dp/scale); canvas.drawPath(a,pen);
        if (scene.routeB!=null) {
            stroke(Colors.alpha(colorB(),alpha),1.8*dp/scale); canvas.drawPath(b,pen);
        }
    }

    private void tint(Canvas canvas,double from,double to,int alpha) {
        double length = state.data.length;
        range.reset();
        if (scene.left != null) {
            closedRibbon(range,scene.left,scene.right,clamp(from/length,0,1),clamp(to/length,0,1));
            fill(Colors.alpha(colors.blue,alpha));
        } else {
            line(range,scene.center,from/length,to/length);
            stroke(Colors.alpha(colors.blue,alpha),8.5*dp/scale);
        }
        canvas.drawPath(range,pen);
    }

    private void activeLines(Canvas c,double from,double to) {
        Path a = new Path(), b = new Path();
        line(a,scene.routeA,from/state.data.length,to/state.data.length);
        line(b,scene.routeB,from/state.data.length,to/state.data.length);
        lines(c,a,b,255);
    }

    private void base(Canvas canvas) {
        canvas.drawColor(colors.plot);
        if (scene == null) {
            fill(colors.muted);
            pen.setTextSize(14*dp); pen.setTextAlign(Paint.Align.CENTER);
            canvas.drawText(english ? "Open a lap to see the track" : "Открой круг, чтобы увидеть трассу",
                    getWidth()/2f,getHeight()/2f,pen);
            return;
        }
        canvas.save(); transform(canvas);
        boolean linesOnly=state.mode==Workspace.LINES;
        if (!linesOnly && scene.left != null) {
            fill(colors.light ? Colors.mix(colors.plot,colors.ink,.25) : 0xffe9e9ef);
            canvas.drawPath(road,pen);
        } else if (!linesOnly && !state.data.a.hasWorld()) {
            Path center = new Path();
            line(center,scene.center,0,1);
            stroke(Colors.mix(colors.plot,colors.muted,.28),8.5*dp/scale);
            canvas.drawPath(center,pen);
        }
        if (state.section()) {
            if (!linesOnly) tint(canvas,state.start,state.end,68);
            lines(canvas,routeA,routeB,128);
            activeLines(canvas,state.start,state.end);
        } else lines(canvas,routeA,routeB,255);
        canvas.restore();
        if (linesOnly) return;

        fill(colors.ink);
        pen.setTypeface(Typeface.DEFAULT_BOLD);
        pen.setTextAlign(Paint.Align.CENTER);
        pen.setTextSize(11*dp);
        if (scene.labels != null && scene.labels.length > 0) {
            for (int i = 0; i < scene.labels.length; i++) {
                Vec p = screen(scene.labels[i]);
                if (p.x >= 0 && p.x <= getWidth() && p.y >= 0 && p.y <= getHeight())
                    canvas.drawText(Integer.toString(i+1),p.x,p.y+3*dp,pen);
            }
        } else {
            for (int i = 0; i < state.data.a.sectors.length; i++) {
                Vec p = screen(at(scene.center,state.data.a.sectors[i].start/state.data.length));
                String label = i == 0 ? english ? "Start" : "Старт" : "S" + (i+1);
                float x = p.x + 16*dp, y = p.y - 10*dp;
                float half = pen.measureText(label)/2 + 4*dp;
                fill(Colors.alpha(colors.plot,220));
                canvas.drawRoundRect(x-half,y-12*dp,x+half,y+3*dp,3*dp,3*dp,pen);
                fill(colors.ink); canvas.drawText(label,x,y,pen);
            }
            double rough = 68*dp/scale, power = Math.pow(10,Math.floor(Math.log10(rough)));
            double meters = (rough/power >= 5 ? 5 : rough/power >= 2 ? 2 : 1)*power;
            float px = (float)(meters*scale), left = 13*dp, y = getHeight()-13*dp;
            stroke(colors.ink,dp);
            canvas.drawLine(left,y,left+px,y,pen);
            canvas.drawLine(left,y-4*dp,left,y,pen); canvas.drawLine(left+px,y-4*dp,left+px,y,pen);
            fill(colors.ink); pen.setTextSize(9*dp); pen.setTextAlign(Paint.Align.LEFT);
            String label = meters >= 1 ? Integer.toString((int)meters) : String.format(java.util.Locale.US,"%.1f",meters);
            canvas.drawText(label+(english ? " m" : " м"),left,y-6*dp,pen);
        }
    }

    @Override protected void onDraw(Canvas c) {
        super.onDraw(c);
        if (getWidth()<2 || getHeight()<2) return;
        if (following || (navigated && (moved || multi))) base(c);
        else {
            if (background == null) background = Bitmap.createBitmap(getWidth(),getHeight(),Bitmap.Config.ARGB_8888);
            if (dirty) { base(new Canvas(background)); dirty = false; }
            fill(0xffffffff); c.drawBitmap(background,0,0,pen);
        }
        if (scene == null) return;
        if (replay!=null) {
            raceMarker(c,scene.routeA,replay.a.position,colors.red,"A",-1);
            if (replay.hasReference()) raceMarker(c,scene.routeB,replay.b.position,colors.blue,"B",1);
            return;
        }
        if (state.selecting) {
            c.save(); transform(c);
            if (state.mode!=Workspace.LINES) tint(c,state.previewStart,state.previewEnd,112);
            activeLines(c,state.previewStart,state.previewEnd);
            c.restore();
        }
        marker(c,scene.routeA,colorA());
        if (scene.routeB!=null) marker(c,scene.routeB,colorB());
    }

    private Vec raceWorld(Vec[] route,Sample sample) {
        return state.data.a.hasWorld() ? new Vec(sample.x,sample.y) : at(route,sample.distance/state.data.length);
    }

    private void raceMarker(Canvas c,Vec[] route,Sample point,int color,String letter,int side) {
        Vec dot=screen(raceWorld(route,point));
        float x=dot.x+side*13*dp, y=dot.y-15*dp, r=(side<0 ? 6 : 4)*dp;
        stroke(color,1.5*dp); c.drawLine(dot.x,dot.y,x,y,pen);
        fill(colors.plot); c.drawCircle(dot.x,dot.y,r+dp,pen);
        fill(color); c.drawCircle(dot.x,dot.y,r,pen); c.drawCircle(x,y,9*dp,pen);
        fill(colors.light ? 0xffffffff : 0xff0f1218);
        pen.setTypeface(Typeface.DEFAULT_BOLD); pen.setTextSize(10*dp); pen.setTextAlign(Paint.Align.CENTER);
        c.drawText(letter,x,y-(pen.ascent()+pen.descent())/2,pen);
    }

    private void marker(Canvas c,Vec[] route,int color) {
        double lap = state.data.length;
        Vec dot = screen(at(route,state.cursor/lap));
        double tipStation = Math.min(lap,state.cursor+Math.min(68,18*dp/scale));
        Vec tip = screen(at(route,tipStation/lap));
        Vec before = screen(at(route,(Math.max(0,tipStation-3))/lap));
        Vec after = screen(at(route,(Math.min(lap,tipStation+3))/lap));
        double direction = Math.atan2(after.y-before.y,after.x-before.x);
        stroke(color,1.8*dp);
        c.drawLine(tip.x,tip.y,tip.x+(float)Math.cos(direction+2.58)*7*dp,tip.y+(float)Math.sin(direction+2.58)*7*dp,pen);
        c.drawLine(tip.x,tip.y,tip.x+(float)Math.cos(direction-2.58)*7*dp,tip.y+(float)Math.sin(direction-2.58)*7*dp,pen);
        fill(color); c.drawCircle(dot.x,dot.y,3.6f*dp,pen);
    }

    private double nearest(float x,float y) {
        Vec point = world(x,y);
        double limit = 28*dp/scale, best = limit*limit, station = -1;
        for (Vec[] route : new Vec[][]{scene.routeA,scene.routeB}) {
            if (route==null) continue;
            for (int i = 1; i < route.length; i++) {
                Vec a = route[i-1], b = route[i];
                if (point.x<Math.min(a.x,b.x)-limit || point.x>Math.max(a.x,b.x)+limit
                    || point.y<Math.min(a.y,b.y)-limit || point.y>Math.max(a.y,b.y)+limit) continue;
                double dx=b.x-a.x,dy=b.y-a.y,px=point.x-a.x,py=point.y-a.y;
                double square=dx*dx+dy*dy;
                double t=square<.000001 ? 0 : clamp((px*dx+py*dy)/square,0,1);
                double u=px-dx*t,v=py-dy*t;
                if (u*u+v*v < best) { best=u*u+v*v; station=(i-1+t)*state.data.step; }
            }
        }
        return station;
    }

    private void multi(MotionEvent event,boolean start) {
        float dx = event.getX(1)-event.getX(0), dy = event.getY(1)-event.getY(0);
        float distance = (float)Math.hypot(dx,dy), bearing = (float)Math.atan2(dy,dx);
        float x = (event.getX(0)+event.getX(1))/2, y = (event.getY(0)+event.getY(1))/2;
        if (!start && span > 8*dp && distance > 8*dp) {
            follow(false);
            Vec anchor = world(lastX,lastY);
            turn(rotation + angle(bearing-fingerAngle));
            scale = clamp(scale * distance / span,baseScale*.2,baseScale*160);
            Vec now = world(x,y);
            centerX += anchor.x-now.x; centerY += anchor.y-now.y;
            navigated = true;
            refresh();
        }
        lastX=x; lastY=y; span=distance; fingerAngle=bearing;
    }

    @Override public boolean onTouchEvent(MotionEvent e) {
        if (scene == null) return false;
        switch (e.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                getParent().requestDisallowInterceptTouchEvent(true);
                downX=lastX=e.getX(); downY=lastY=e.getY();
                first=selecting ? nearest(downX,downY) : -1;
                moved=multi=false;
                return true;
            case MotionEvent.ACTION_POINTER_DOWN:
                multi=true; moved=true; state.cancelPreview();
                multi(e,true);
                return true;
            case MotionEvent.ACTION_MOVE:
                if (e.getPointerCount()>=2) { multi(e,false); return true; }
                if (multi) return true;
                float x=e.getX(), y=e.getY();
                if (!moved && Math.hypot(x-downX,y-downY)<slop) return true;
                moved=true;
                if (selecting) {
                    double next = first < 0 ? -1 : nearest(x,y);
                    if (next >= 0) state.preview(first,next);
                } else {
                    follow(false);
                    double dx=(lastX-x)/scale,dy=(lastY-y)/scale;
                    centerX += dx*cos+dy*sin; centerY += -dx*sin+dy*cos;
                    navigated=true; refresh();
                }
                lastX=x; lastY=y;
                return true;
            case MotionEvent.ACTION_POINTER_UP:
                if (e.getPointerCount() > 2) span = 0;
                return true;
            case MotionEvent.ACTION_UP:
                boolean click = !moved && !multi;
                moved=multi=false;
                if (state.selecting) state.window(state.previewStart,state.previewEnd,true);
                else if (click && replay==null) {
                    double p = nearest(e.getX(),e.getY());
                    if (p >= 0) state.point(p,true);
                    performClick();
                }
                getParent().requestDisallowInterceptTouchEvent(false);
                refresh();
                return true;
            case MotionEvent.ACTION_CANCEL:
                moved=multi=false;
                state.cancelPreview();
                getParent().requestDisallowInterceptTouchEvent(false);
                refresh();
                return true;
            default: return true;
        }
    }

    @Override public boolean performClick() { super.performClick(); return true; }
}
