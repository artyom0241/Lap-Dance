package io.github.artyom0241.lapdance;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;

import java.util.ArrayList;
import java.util.List;

import static io.github.artyom0241.lapdance.LapData.*;

final class ChartPlot extends View implements Workspace.Listener {
    private enum Channel { SPEED, GAS, BRAKE, GEAR, RPM, STEER, HANDBRAKE, LINE, GAP }
    private static final Channel[] DRIVING = {Channel.SPEED,Channel.GAS,Channel.BRAKE,Channel.GEAR,Channel.RPM,Channel.STEER,Channel.HANDBRAKE};
    private static final Channel[] OVERVIEW = {Channel.LINE,Channel.GAP};
    private static final class Band {
        final RectF plot;
        final Channel channel;
        final double start,end;
        double low,high,tick;
        Band(RectF plot,Channel channel,double start,double end) { this.plot=plot; this.channel=channel; this.start=start; this.end=end; }
        float x(double distance) { return plot.left+(float)((distance-start)/(end-start))*plot.width(); }
        float y(double value) { return plot.bottom-(float)((value-low)/(high-low))*plot.height(); }
        double at(float x) { return start+clamp((x-plot.left)/plot.width(),0,1)*(end-start); }
    }
    private final Workspace state;
    private final Colors colors;
    private final boolean english;
    private final Channel[] channels;
    private final float dp,slop;
    private final Numbers numbers;
    private final Paint pen = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final DashPathEffect dashed;
    private final List<Band> bands = new ArrayList<>();
    private Bitmap background;
    private boolean dirty=true, selectionMode, dragging, vertical, pinching;
    private Band gesture;
    private float downX,downY,pinchSpan;
    private double pinchWidth,pinchAnchor,pinchFraction;

    ChartPlot(Context context,Workspace state,Colors colors,boolean english,boolean overview) {
        super(context);
        this.state=state; this.colors=colors; this.english=english;
        channels=overview ? OVERVIEW : DRIVING;
        dp=getResources().getDisplayMetrics().density; slop=ViewConfiguration.get(context).getScaledTouchSlop();
        numbers=new Numbers(english);
        dashed=new DashPathEffect(new float[]{3*dp,3*dp},0);
        setClickable(true);
        setContentDescription(overview ? t("Разница траекторий и дельта","Line difference and lap delta") : t("Телеметрия","Driving telemetry"));
    }

    void selection(boolean enable) { selectionMode=enable; }
    private String t(String ru,String en) { return english ? en : ru; }

    @Override public void changed(int flags) {
        if ((flags&(Workspace.DATA|Workspace.RANGE))!=0) {
            dirty=true;
            if ((flags&Workspace.DATA)!=0) requestLayout();
        }
        postInvalidateOnAnimation();
    }

    @Override protected void onMeasure(int widthSpec,int heightSpec) {
        int height= state.data==null ? 100 : 8;
        if (state.data!=null)
            for (Channel channel : channels) if (show(channel)) height+=available(channel) ? (channel==Channel.LINE || channel==Channel.GAP ? 112 : 119) : 32;
        setMeasuredDimension(resolveSize((int)(310*dp),widthSpec),resolveSize(Math.round(height*dp),heightSpec));
    }

    @Override protected void onSizeChanged(int w,int h,int oldW,int oldH) { background=null; dirty=true; }

    private static final Signal[] SIGNALS=Signal.values();

    private boolean show(Channel channel) { return channel!=Channel.HANDBRAKE || state.data.a.rally() || available(channel); }

    private boolean available(Channel channel) {
        if (channel==Channel.LINE || channel==Channel.GAP) return true;
        Signal signal=SIGNALS[channel.ordinal()];
        return state.data!=null && (state.data.a.has(signal) || (state.data.b!=null && state.data.b.has(signal)));
    }

    private double value(Pair point,Channel channel,boolean first) {
        if (!first && !state.data.hasReference()) return Double.NaN;
        if (channel==Channel.LINE) return first || Double.isNaN(point.offset()) ? point.offset() : 0;
        if (channel==Channel.GAP) return first || Double.isNaN(point.gap()) ? point.gap() : 0;
        Lap lap=first ? state.data.a : state.data.b;
        double value=lap.signal(first ? point.a : point.b,SIGNALS[channel.ordinal()],first ? point.speedA : point.speedB);
        if (channel==Channel.GAS || channel==Channel.BRAKE || channel==Channel.HANDBRAKE || (lap.rally() && channel==Channel.STEER)) value*=100;
        return value;
    }

    private String title(Channel channel) {
        switch(channel) {
            case SPEED: return t("Скорость, км/ч · оценка","Speed, km/h · estimated");
            case GAS: return t("Газ, %","Throttle, %");
            case BRAKE: return t("Тормоз, %","Brake, %");
            case GEAR: return t("Передача","Gear");
            case RPM: return t("Обороты, об/мин","Engine speed, RPM");
            case STEER: return state.data.a.rally() ? t("Руль, %","Steering, %") : t("Угол руля, °","Steering angle, °");
            case HANDBRAKE: return t("Ручник, %","Handbrake, %");
            case LINE: return t("Расхождение A − B, м","Line difference A − B, m");
            default: return state.data.a.rally() ? t("Дельта A − B, с · оценка","Time delta A − B, s · estimated") : t("Дельта A − B за круг, с","Full lap delta A − B, s");
        }
    }

    private static double nice(double amount) {
        if (!(amount>0)) return 1;
        double decade=Math.pow(10,Math.floor(Math.log10(amount))), ratio=amount/decade;
        return decade*(ratio<=1 ? 1 : ratio<=2 ? 2 : ratio<=5 ? 5 : 10);
    }

    private void scale(Band band,int from,int to) {
        Channel q=band.channel;
        if (q==Channel.GAS || q==Channel.BRAKE || q==Channel.HANDBRAKE) { band.low=0; band.high=100; band.tick=25; return; }
        boolean zero=q==Channel.LINE || q==Channel.GAP || q==Channel.STEER;
        double min=zero ? 0 : Double.POSITIVE_INFINITY, max=zero ? 0 : Double.NEGATIVE_INFINITY;
        for (int i=from;i<=to;i++) {
            double a=value(state.data.points[i],q,true), b=value(state.data.points[i],q,false);
            if (Double.isFinite(a)) { min=Math.min(min,a); max=Math.max(max,a); }
            if (Double.isFinite(b)) { min=Math.min(min,b); max=Math.max(max,b); }
        }
        if (!Double.isFinite(min)) { min=0; max=1; }
        double floor=q==Channel.SPEED ? 5 : q==Channel.RPM ? 200 : q==Channel.GAP ? .1 : q==Channel.LINE ? .5 : q==Channel.STEER ? 2 : 1;
        band.tick=nice(Math.max(floor,(max-min)/4));
        band.low=Math.floor(min/band.tick)*band.tick;
        band.high=Math.ceil(max/band.tick)*band.tick;
        if ((q==Channel.GAP || q==Channel.LINE) && min<0 && -min<band.tick*.23) band.low=Math.floor(min/floor)*floor;
        if (!(band.high>band.low)) { band.low-=band.tick; band.high+=band.tick; }
        if (q==Channel.SPEED || q==Channel.RPM) band.low=Math.max(0,band.low);
    }

    private void fill(int color) { pen.setStyle(Paint.Style.FILL); pen.setColor(color); }
    private void stroke(int color,float width) { pen.setStyle(Paint.Style.STROKE); pen.setColor(color); pen.setStrokeWidth(width); }
    private void text(Canvas c,String what,float x,float y,int color,float size,boolean bold,Paint.Align align) {
        fill(color); pen.setTextSize(size*dp); pen.setTypeface(bold ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT);
        pen.setTextAlign(align); c.drawText(what,x,y,pen);
    }

    private void layer(Canvas c) {
        c.drawColor(colors.plot);
        bands.clear();
        if (state.data==null) {
            text(c,t("Открой круг","Open a lap"),getWidth()/2f,getHeight()/2f,colors.muted,14,true,Paint.Align.CENTER);
            return;
        }
        float y=4*dp;
        for (Channel channel : channels) {
            if (!show(channel)) continue;
            text(c,title(channel),12*dp,y+13*dp,colors.ink,12,true,Paint.Align.LEFT);
            if (!available(channel)) {
                text(c,state.data.a.rally() ? t("Из лога NGP","From an NGP log") : t("Из IBT","From IBT"),getWidth()-11*dp,y+13*dp,colors.muted,10,false,Paint.Align.RIGHT);
                stroke(colors.border,dp);
                c.drawLine(12*dp,y+26*dp,getWidth()-11*dp,y+26*dp,pen);
                y+=32*dp;
                continue;
            }
            boolean overview=channel==Channel.LINE || channel==Channel.GAP;
            float height=(overview ? 112 : 119)*dp;
            Band band=new Band(new RectF(44*dp,y+21*dp,getWidth()-12*dp,y+height-22*dp),
                channel,channel==Channel.GAP ? 0 : state.start,channel==Channel.GAP ? state.data.length : state.end);
            bands.add(band);
            int from=Math.max(0,(int)Math.floor(band.start/state.data.step));
            int to=Math.min(state.data.points.length-1,(int)Math.ceil(band.end/state.data.step));
            scale(band,from,to);
            if (channel==Channel.GAP && state.section()) shade(c,band,state.start,state.end,34);

            double tickStart=Math.ceil(band.low/band.tick-.0001)*band.tick;
            for (double tick=tickStart; tick<=band.high+band.tick*.0001; tick+=band.tick) {
                float gy=band.y(tick);
                stroke(colors.grid,dp*.8f); pen.setPathEffect(dashed);
                c.drawLine(band.plot.left,gy,band.plot.right,gy,pen);
                pen.setPathEffect(null);
                String label=band.channel==Channel.GEAR ? numbers.gear(tick) : numbers.value(tick,band.tick<1 ? 1 : 0);
                text(c,label,band.plot.left-4*dp,gy+3*dp,colors.muted,8.5f,false,Paint.Align.RIGHT);
            }
            stroke(colors.border,dp);
            c.drawLine(band.plot.left,band.plot.top,band.plot.left,band.plot.bottom,pen);
            c.drawLine(band.plot.left,band.plot.bottom,band.plot.right,band.plot.bottom,pen);
            c.save(); c.clipRect(band.plot.left,band.plot.top-2*dp,band.plot.right,band.plot.bottom+2*dp);
            trace(c,band,from,to,true);
            if (state.data.hasReference()) trace(c,band,from,to,false);
            c.restore();
            double step=nice((band.end-band.start)/Math.max(2,band.plot.width()/(70*dp)));
            for (double d=Math.ceil(band.start/step)*step;d<=band.end+.001;d+=step) {
                String label=d>=1000 && step>=100 ? numbers.value(d/1000,d%1000==0?0:1)+t(" км"," km")
                        : numbers.value(d,0)+t(" м"," m");
                text(c,label,Math.min(band.plot.right-12*dp,band.x(d)),band.plot.bottom+12*dp,colors.muted,8.5f,false,Paint.Align.CENTER);
            }
            y+=height;
        }
    }

    private void trace(Canvas c,Band band,int from,int to,boolean first) {
        Path path=new Path();
        boolean connected=false;
        float previousY=0;
        for (int i=from;i<=to;i++) {
            Pair p=state.data.points[i];
            double v=value(p,band.channel,first);
            if (!Double.isFinite(v)) { connected=false; continue; }
            float x=band.x(p.distance),y=band.y(v);
            if (!connected) path.moveTo(x,y);
            else {
                if (band.channel==Channel.GEAR) path.lineTo(x,previousY);
                path.lineTo(x,y);
            }
            connected=true; previousY=y;
        }
        stroke(first ? colors.red : colors.blue,1.45f*dp);
        c.drawPath(path,pen);
    }

    private void shade(Canvas c,Band band,double left,double right,int alpha) {
        float a=band.x(Math.max(left,band.start)),b=band.x(Math.min(right,band.end));
        if (b<=a) return;
        fill(Colors.alpha(colors.blue,alpha));
        c.drawRect(a,band.plot.top,b,band.plot.bottom,pen);
    }

    @Override protected void onDraw(Canvas c) {
        super.onDraw(c);
        if (getWidth()<2 || getHeight()<2) return;
        if (background==null) background=Bitmap.createBitmap(getWidth(),getHeight(),Bitmap.Config.ARGB_8888);
        if (dirty) { layer(new Canvas(background)); dirty=false; }
        fill(0xffffffff); c.drawBitmap(background,0,0,pen);
        if (state.point==null) return;
        for (Band band : bands) {
            if (state.selecting) shade(c,band,state.previewStart,state.previewEnd,85);
            if (state.cursor<band.start || state.cursor>band.end) continue;
            float x=band.x(state.cursor);
            stroke(Colors.alpha(colors.ink,state.pinned?210:145),dp);
            c.drawLine(x,band.plot.top,x,band.plot.bottom,pen);
            double a=value(state.point,band.channel,true),b=value(state.point,band.channel,false);
            dot(c,band,x,a,colors.red);
            if (state.data.hasReference()) dot(c,band,x,b,colors.blue);
            if (state.selecting) continue;
            float bx=x+6*dp;
            float width=(state.data.hasReference() ? 96 : 49)*dp;
            if (bx+width>band.plot.right) bx=Math.max(band.plot.left,x-width-6*dp);
            float by=band.plot.top+3*dp;
            fill(colors.raised);
            c.drawRoundRect(bx,by,bx+width,by+16*dp,5*dp,5*dp,pen);
            int decimals=band.channel==Channel.LINE || band.channel==Channel.GAP ? 2 : band.channel==Channel.SPEED ? 1 : 0;
            chip(c,bx,by,band.channel==Channel.GEAR ? numbers.gear(a) : numbers.value(a,decimals),colors.red);
            if (state.data.hasReference())
                chip(c,bx+48*dp,by,band.channel==Channel.GEAR ? numbers.gear(b) : numbers.value(b,decimals),colors.blue);
        }
    }

    private void dot(Canvas c,Band band,float x,double value,int color) {
        if (!Double.isFinite(value)) return;
        float y=band.y(value);
        if (y<band.plot.top-1 || y>band.plot.bottom+1) return;
        fill(color); c.drawCircle(x,y,3*dp,pen);
    }

    private void chip(Canvas c,float x,float y,String reading,int color) {
        fill(color); c.drawCircle(x+5*dp,y+8*dp,2*dp,pen);
        text(c,reading,x+10*dp,y+11.3f*dp,colors.ink,9,false,Paint.Align.LEFT);
    }

    private Band bandAt(float y) {
        for (Band band : bands)
            if (y>=band.plot.top-13*dp && y<=band.plot.bottom+14*dp) return band;
        return null;
    }

    @Override public boolean onTouchEvent(MotionEvent event) {
        if (state.data==null) return false;
        float x=event.getX(),y=event.getY();
        switch(event.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                gesture=bandAt(y);
                downX=x; downY=y; dragging=false; vertical=false; pinching=false;
                return gesture!=null;
            case MotionEvent.ACTION_POINTER_DOWN:
                if (gesture==null) return false;
                getParent().requestDisallowInterceptTouchEvent(true);
                state.cancelPreview();
                pinching=true; dragging=true;
                pinchSpan=Math.abs(event.getX(1)-x);
                pinchWidth=state.end-state.start;
                pinchAnchor=gesture.at((x+event.getX(1))/2);
                pinchFraction=clamp((pinchAnchor-state.start)/pinchWidth,0,1);
                if (pinchAnchor<state.start || pinchAnchor>state.end) pinchFraction=.5;
                return true;
            case MotionEvent.ACTION_MOVE:
                if (gesture==null || vertical) return false;
                if (pinching) {
                    if (event.getPointerCount()>=2 && pinchSpan>11*dp) {
                        double span=Math.max(11*dp,Math.abs(event.getX(1)-x));
                        double width=clamp(pinchWidth*pinchSpan/span,Math.min(30,state.data.length),state.data.length);
                        state.window(pinchAnchor-pinchFraction*width,pinchAnchor+(1-pinchFraction)*width,true);
                    }
                    return true;
                }
                if (!dragging) {
                    if (Math.abs(y-downY)>slop && Math.abs(y-downY)>Math.abs(x-downX)) { vertical=true; return false; }
                    if (Math.abs(x-downX)<slop) return true;
                    dragging=true;
                    getParent().requestDisallowInterceptTouchEvent(true);
                }
                if (selectionMode) state.preview(gesture.at(downX),gesture.at(x));
                else state.point(gesture.at(x),false);
                return true;
            case MotionEvent.ACTION_UP:
                if (gesture!=null && !vertical && !pinching) {
                    if (state.selecting) state.window(state.previewStart,state.previewEnd,true);
                    else if (!dragging) { state.point(gesture.at(x),true); performClick(); }
                }
                clear();
                return true;
            case MotionEvent.ACTION_CANCEL:
                state.cancelPreview();
                clear();
                return true;
            default: return true;
        }
    }

    private void clear() {
        gesture=null; dragging=false; vertical=false; pinching=false;
        getParent().requestDisallowInterceptTouchEvent(false);
    }

    @Override public boolean performClick() { super.performClick(); return true; }
}
