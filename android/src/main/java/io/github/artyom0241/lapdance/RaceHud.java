package io.github.artyom0241.lapdance;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.text.TextPaint;
import android.text.TextUtils;
import android.view.View;

final class RaceHud extends View {
    private final RaceReplay.Car car;
    private final Colors colors;
    private final Numbers numbers;
    private final boolean english;
    private final String slot,driver;
    private final int accent,throttle;
    private final float dp;
    private final TextPaint pen=new TextPaint(Paint.ANTI_ALIAS_FLAG);
    private final Path line=new Path();
    private final RectF plot=new RectF();

    RaceHud(Context context,RaceReplay.Car car,Colors colors,boolean english,String slot,int accent) {
        super(context);
        this.car=car; this.colors=colors; this.english=english; this.slot=slot; this.accent=accent;
        driver=car.lap.driver.isEmpty() ? car.lap.filename : car.lap.driver;
        dp=getResources().getDisplayMetrics().density;
        numbers=new Numbers(english);
        throttle=colors.light ? 0xff137b2d : 0xff66dd60;
        setContentDescription(slot+" · "+driver+" · "+t("Инпуты","Inputs"));
    }

    private String t(String ru,String en) { return english ? en : ru; }

    private void label(Canvas c,String value,float x,float y,float width,float size,int color,boolean bold) {
        pen.setStyle(Paint.Style.FILL); pen.setTextAlign(Paint.Align.LEFT);
        pen.setTypeface(bold ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT); pen.setTextSize(size*dp); pen.setColor(color);
        c.drawText(TextUtils.ellipsize(value,pen,Math.max(0,width),TextUtils.TruncateAt.END).toString(),x,y,pen);
    }

    @Override protected void onDraw(Canvas c) {
        float width=getWidth(),height=getHeight(),pad=9*dp;
        float column=(width-2*pad)/3;
        pen.setColor(colors.surface); pen.setStyle(Paint.Style.FILL);
        c.drawRoundRect(0,0,width,height,14*dp,14*dp,pen);
        pen.setStyle(Paint.Style.STROKE); pen.setStrokeWidth(dp); pen.setColor(colors.border);
        c.drawRoundRect(dp/2,dp/2,width-dp/2,height-dp/2,14*dp,14*dp,pen);
        pen.setStyle(Paint.Style.FILL); pen.setColor(accent);
        c.drawRoundRect(pad,10*dp,pad+16*dp,26*dp,5*dp,5*dp,pen);
        label(c,slot,pad+4*dp,22*dp,13*dp,10,colors.light ? 0xffffffff : 0xff0f1218,true);
        label(c,driver,pad+22*dp,22*dp,width-2*pad-22*dp,12,colors.ink,true);
        String gear=car.position.gear==0 ? "N" : Integer.toString(car.position.gear);
        String speed="≈"+numbers.value(car.speed,0)+t(" км/ч"," km/h")+"  ·  "+gear;
        String rpm=Double.isFinite(car.rpm) ? numbers.value(car.rpm,0)+t(" об/мин"," rpm") :
            (car.finished() ? t("Финиш","Finished") : "");
        if (car.finished() && Double.isFinite(car.rpm)) speed+=t(" · финиш"," · finished");
        label(c,speed,pad,42*dp,width-2*pad,10.5f,colors.muted,true);
        label(c,rpm,pad,56*dp,width-2*pad,10,colors.muted,false);

        label(c,t("Газ","Gas"),pad,71*dp,column,9,throttle,true);
        label(c,t("Тормоз","Brake"),pad+column,71*dp,column,9,colors.red,true);
        label(c,t("Руль","Steer"),pad+2*column,71*dp,column,9,colors.muted,true);
        label(c,numbers.value(car.position.gas*100,0)+"%",pad,84*dp,column,10,throttle,true);
        label(c,numbers.value(car.position.brake*100,0)+"%",pad+column,84*dp,column,10,colors.red,true);
        String wheel=car.hasWheel() ? numbers.value(car.steering,0)+"°" : "IBT";
        label(c,wheel,pad+2*column,84*dp,column,10,colors.muted,true);

        plot.set(pad+19*dp,91*dp,width-pad,Math.max(92*dp,height-21*dp));
        meter(c,pad,0,car.position.gas,throttle);
        meter(c,pad+6*dp,0,car.position.brake,colors.red);
        if (car.hasWheel()) meter(c,pad+12*dp,.5,car.wheel[car.count-1],colors.muted);
        pen.setColor(colors.plot); c.drawRect(plot,pen);
        pen.setColor(colors.grid); pen.setStrokeWidth(dp);
        for (int i=0; i<=4; i++) {
            float x=plot.left+plot.width()*i/4;
            c.drawLine(x,plot.top,x,plot.bottom,pen);
        }
        c.drawLine(plot.left,plot.centerY(),plot.right,plot.centerY(),pen);
        c.drawLine(plot.left,plot.bottom,plot.right,plot.bottom,pen);
        trace(c,car.gas,throttle);
        trace(c,car.brake,colors.red);
        if (car.hasWheel()) trace(c,car.wheel,colors.muted);
        label(c,t("−4 с","−4 s"),plot.left,height-7*dp,width/2,9,colors.muted,false);
        String now=t("Сейчас","Now");
        float size=pen.measureText(now);
        label(c,now,plot.right-size,height-7*dp,size+dp,9,colors.muted,false);
    }

    private void meter(Canvas c,float x,double zero,double value,int color) {
        float end=plot.bottom-(float)value*plot.height(), baseline=plot.bottom-(float)zero*plot.height();
        pen.setColor(Colors.mix(colors.plot,color,.22));
        c.drawRect(x,plot.top,x+4*dp,plot.bottom,pen);
        pen.setColor(color);
        c.drawRect(x,Math.min(end,baseline),x+4*dp,Math.max(end,baseline),pen);
    }

    private void trace(Canvas c,double[] values,int color) {
        float width=(float)(plot.width()*car.historyWidth), x=plot.right, y=plot.bottom;
        line.reset();
        for (int i=0; i<car.count; i++) {
            x=car.count>1 ? plot.right-width+width*i/(car.count-1) : plot.right;
            y=plot.bottom-(float)values[i]*plot.height();
            if (i==0) line.moveTo(x,y);
            else line.lineTo(x,y);
        }
        pen.setColor(color); pen.setStyle(Paint.Style.STROKE); pen.setStrokeWidth(1.3f*dp);
        pen.setStrokeJoin(Paint.Join.ROUND);
        if (car.count>1) c.drawPath(line,pen);
        pen.setStyle(Paint.Style.FILL); c.drawCircle(x,y,1.7f*dp,pen);
    }
}
