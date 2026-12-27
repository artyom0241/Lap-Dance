package io.github.artyom0241.lapdance;

import android.graphics.Canvas;
import android.graphics.ColorFilter;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PixelFormat;
import android.graphics.drawable.Drawable;
import android.widget.TextView;

enum Glyph {
    SETTINGS, COMPARE, RACE, PLAY, PAUSE, RESTART, FINISH, CLOCK, FOLLOW, FIT, DOWNLOAD, REFRESH, FOLDER, LAYERS;

    void attach(TextView view) {
        float density=view.getResources().getDisplayMetrics().density;
        int size=Math.round(16*density);
        Drawable icon=icon(view.getCurrentTextColor());
        icon.setBounds(0,0,size,size);
        view.setCompoundDrawablePadding(Math.round(5*density));
        view.setCompoundDrawablesRelative(icon,null,null,null);
    }

    Drawable icon(int color) { return new Mark(this,color); }

    private static final class Mark extends Drawable {
        private final Glyph type;
        private final Paint pen=new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Path path=new Path();

        Mark(Glyph type,int color) {
            this.type=type;
            pen.setColor(color); pen.setStrokeWidth(1.4f);
            pen.setStrokeJoin(Paint.Join.ROUND); pen.setStrokeCap(Paint.Cap.ROUND);
        }

        @Override public void draw(Canvas c) {
            c.save();
            c.translate(getBounds().left,getBounds().top);
            c.scale(getBounds().width()/16f,getBounds().height()/16f);
            pen.setStyle(Paint.Style.STROKE);
            switch (type) {
                case SETTINGS:
                    c.drawCircle(8,8,4.5f,pen); c.drawCircle(8,8,1.6f,pen);
                    for (int i=0;i<8;i++) {
                        double a=i*Math.PI/4; float x=(float)Math.cos(a), y=(float)Math.sin(a);
                        c.drawLine(8+4.7f*x,8+4.7f*y,8+6.6f*x,8+6.6f*y,pen);
                    }
                    break;
                case COMPARE: line(c,1,11,5,6,9,9,15,3); line(c,1,14,5,11,8,12,15,8); break;
                case RACE:
                    c.drawLine(3,1,3,15,pen); c.drawRect(3,2,14,10,pen);
                    pen.setStyle(Paint.Style.FILL);
                    c.drawRect(3,2,6.7f,6,pen); c.drawRect(6.7f,6,10.4f,10,pen); c.drawRect(10.4f,2,14,6,pen);
                    break;
                case PLAY: pen.setStyle(Paint.Style.FILL); line(c,4,2,14,8,4,14,4,2); break;
                case PAUSE: c.drawLine(5,3,5,13,pen); c.drawLine(11,3,11,13,pen); break;
                case RESTART: c.drawLine(3,3,3,13,pen); line(c,12,3,5,8,12,13,12,3); break;
                case FINISH: c.drawLine(13,3,13,13,pen); line(c,4,3,11,8,4,13,4,3); break;
                case CLOCK: c.drawCircle(8,8,6,pen); line(c,8,4,8,8,11,9); break;
                case FOLLOW:
                    c.drawCircle(8,8,5,pen); c.drawCircle(8,8,1,pen);
                    line(c,8,1,8,4); line(c,8,12,8,15); line(c,1,8,4,8); line(c,12,8,15,8); break;
                case FIT: line(c,2,6,2,2,6,2); line(c,10,2,14,2,14,6); line(c,14,10,14,14,10,14); line(c,6,14,2,14,2,10); break;
                case DOWNLOAD: line(c,8,1,8,10); line(c,5,7,8,10,11,7); line(c,2,11,2,14,14,14,14,11); break;
                case REFRESH: c.drawArc(2,2,14,14,26,291,false,pen); line(c,14,2,14,6,10,6); break;
                case FOLDER: line(c,2,13,2,4,7,4,9,6,14,6,14,13,2,13); break;
                case LAYERS: line(c,1,6,8,2,15,6,8,10,1,6); line(c,1,10,8,14,15,10); break;
            }
            c.restore();
        }

        private void line(Canvas c,float... points) {
            path.reset(); path.moveTo(points[0],points[1]);
            for (int i=2;i<points.length;i+=2) path.lineTo(points[i],points[i+1]);
            c.drawPath(path,pen);
        }

        @Override public void setAlpha(int alpha) { pen.setAlpha(alpha); }
        @Override public void setColorFilter(ColorFilter filter) { pen.setColorFilter(filter); }
        @Override public int getOpacity() { return PixelFormat.TRANSLUCENT; }
    }
}
