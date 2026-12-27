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

import static io.github.artyom0241.lapdance.LapData.Signal;

final class RaceHud extends View {
    private final RaceReplay.Car car;
    private final Colors colors;
    private final Numbers numbers;
    private final boolean english;
    private final String slot,driver;
    private final int accent,throttle,handbrake;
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
        handbrake=colors.light ? 0xff7300a7 : 0xffdda0dd;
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
        boolean manual=car.lap.has(Signal.HANDBRAKE);
        int last=car.count-1;
        float column=(width-2*pad)/(manual ? 4 : 3);
        pen.setColor(colors.surface); pen.setStyle(Paint.Style.FILL);
        c.drawRoundRect(0,0,width,height,14*dp,14*dp,pen);
        pen.setStyle(Paint.Style.STROKE); pen.setStrokeWidth(dp); pen.setColor(colors.border);
        c.drawRoundRect(dp/2,dp/2,width-dp/2,height-dp/2,14*dp,14*dp,pen);
        pen.setStyle(Paint.Style.FILL); pen.setColor(accent);
        c.drawRoundRect(pad,10*dp,pad+16*dp,26*dp,5*dp,5*dp,pen);
        label(c,slot,pad+4*dp,22*dp,13*dp,10,colors.light ? 0xffffffff : 0xff0f1218,true);
        label(c,driver,pad+22*dp,22*dp,width-2*pad-22*dp,12,colors.ink,true);
        String gear=numbers.gear(car.gear);
        String speed="≈"+numbers.value(car.speed,0)+t(" км/ч"," km/h")+"  ·  "+gear;
        String rpm=Double.isFinite(car.rpm) ? numbers.value(car.rpm,0)+t(" об/мин"," rpm") :
            (car.finished() ? car.lap.rally() ? t("Конец записи","End of recording") : t("Финиш","Finished") : "");
        if (car.finished() && Double.isFinite(car.rpm)) speed+=car.lap.rally() ? t(" · конец записи"," · end of recording") : t(" · финиш"," · finished");
        label(c,speed,pad,42*dp,width-2*pad,10.5f,colors.muted,true);
        label(c,rpm,pad,56*dp,width-2*pad,10,colors.muted,false);

        label(c,t("Газ","Gas"),pad,71*dp,column,9,throttle,true);
        label(c,t("Тормоз","Brake"),pad+column,71*dp,column,9,colors.red,true);
        label(c,t("Руль","Steer"),pad+2*column,71*dp,column,9,colors.muted,true);
        label(c,percent(car.gas[last]),pad,84*dp,column,10,throttle,true);
        label(c,percent(car.brake[last]),pad+column,84*dp,column,10,colors.red,true);
        String wheel=car.lap.rally() ? percent(car.steering) : Double.isNaN(car.steering) ? "IBT" : numbers.value(car.steering,0)+"°";
        label(c,wheel,pad+2*column,84*dp,column,10,colors.muted,true);

        if (manual) {
            label(c,t("Ручник","Handbrake"),pad+3*column,71*dp,column,9,handbrake,true);
            label(c,percent(car.handbrake[last]),pad+3*column,84*dp,column,10,handbrake,true);
        }
        plot.set(pad+19*dp,91*dp,width-pad,Math.max(92*dp,height-21*dp));
        meter(c,pad,0,car.gas[last],throttle);
        meter(c,pad+6*dp,0,car.brake[last],colors.red);
        if (car.hasWheel()) meter(c,pad+12*dp,.5,car.wheel[car.count-1],colors.muted);
        pen.setColor(colors.plot); c.drawRect(plot,pen);
        pen.setColor(colors.grid); pen.setStrokeWidth(dp);
        for (int i=0; i<=4; i++) {
            float x=plot.left+plot.width()*i/4;
            c.drawLine(x,plot.top,x,plot.bottom,pen);
        }
        c.drawLine(plot.left,plot.centerY(),plot.right,plot.centerY(),pen);
        c.drawLine(plot.left,plot.bottom,plot.right,plot.bottom,pen);
        trace(c,car.gas,throttle,2.5f);
        trace(c,car.brake,colors.red,1.25f);
        if (car.hasWheel()) trace(c,car.wheel,colors.muted,1.3f);
        if (manual) trace(c,car.handbrake,handbrake,1.3f);
        label(c,t("−4 с","−4 s"),plot.left,height-7*dp,width/2,9,colors.muted,false);
        String now=t("Сейчас","Now");
        float size=pen.measureText(now);
        label(c,now,plot.right-size,height-7*dp,size+dp,9,colors.muted,false);
    }

    private String percent(double value) { return Double.isNaN(value) ? "—" : numbers.value(value*100,0)+"%"; }

    private void meter(Canvas c,float x,double zero,double value,int color) {
        if (Double.isNaN(value)) return;
        float end=plot.bottom-(float)value*plot.height(), baseline=plot.bottom-(float)zero*plot.height();
        pen.setColor(Colors.mix(colors.plot,color,.22));
        c.drawRect(x,plot.top,x+4*dp,plot.bottom,pen);
        pen.setColor(color);
        c.drawRect(x,Math.min(end,baseline),x+4*dp,Math.max(end,baseline),pen);
    }

    private void trace(Canvas c,double[] values,int color,float strokeWidth) {
        double now=car.historyTime[car.count-1];
        float x=plot.right, y=plot.bottom;
        line.reset();
        boolean connected=false;
        for (int i=0; i<car.count; i++) {
            if (Double.isNaN(values[i])) { connected=false; continue; }
            x=plot.right-(float)((now-car.historyTime[i])*plot.width()/RaceReplay.HISTORY_SECONDS);
            y=plot.bottom-(float)values[i]*plot.height();
            if (!connected) line.moveTo(x,y);
            else line.lineTo(x,y);
            connected=true;
        }
        pen.setColor(color); pen.setStyle(Paint.Style.STROKE); pen.setStrokeWidth(strokeWidth*dp);
        pen.setStrokeJoin(Paint.Join.ROUND);
        if (car.count>1) c.drawPath(line,pen);
        pen.setStyle(Paint.Style.FILL);
        if (connected) c.drawCircle(x,y,Math.max(1.6f,strokeWidth*.9f)*dp,pen);
    }
}
