package io.github.artyom0241.lapdance;

import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.TextView;

final class RaceScreen extends LinearLayout {
    private static final double[] RATES={.5,1,2,4};
    private final Colors colors;
    private final boolean english;
    private final Numbers numbers;
    private final RaceReplay replay;
    private final Workspace mapState;
    private final MapPlot map;
    private final RaceHud a,b;
    private final SeekBar timeline;
    private final TextView play,rate,time,follow;
    private final Runnable frame=this::advance;
    private boolean scrubbing,resume;
    private Glyph playIcon;
    private int speed=1,previous=-1;

    RaceScreen(Context context,Colors colors,boolean english,boolean wide,RaceReplay replay,
               LapData.Comparison data,int mode,RaceScreen previousScreen,Runnable chooseMap) {
        super(context);
        this.colors=colors; this.english=english; this.replay=replay;
        numbers=new Numbers(english);
        for (int i=0; i<RATES.length; i++) if (RATES[i]==replay.rate()) speed=i;
        setOrientation(VERTICAL);
        mapState=new Workspace();
        mapState.mode=mode;
        mapState.load(data);
        map=new MapPlot(context,mapState,colors,english,replay);
        if (previousScreen!=null) map.restore(previousScreen.map);
        mapState.listeners.add(map);

        LinearLayout header=panel(HORIZONTAL,5);
        TextView title=text(replay.hasReference() ? t("Гонка","Race") : t("Повтор","Replay"),19,colors.ink,true);
        header.addView(title,new LayoutParams(0,-2,1));
        TextView layers=button("",false,chooseMap);
        layers.setContentDescription(t("Режим карты","Map mode")); Glyph.LAYERS.attach(layers);
        chip(header,layers,4);
        TextView fit=button(t("Вся трасса","Fit track"),false,map::fitWhole);
        Glyph.FIT.attach(fit); chip(header,fit,4);
        follow=button(t("Слежение","Follow"),false,() -> map.follow(!map.following()));
        map.followChanged=this::showFollow;
        showFollow();
        chip(header,follow,4);
        addView(header,new LayoutParams(-1,-2));

        LinearLayout playback=panel(VERTICAL,5), buttons=new LinearLayout(context);
        buttons.setGravity(Gravity.CENTER_VERTICAL);
        play=button("",true,this::toggle);
        chip(buttons,play,0);
        TextView restart=button(t("К старту","To start"),false,() -> { replay.seek(0); redraw(true); });
        Glyph.RESTART.attach(restart); chip(buttons,restart,4);
        rate=button("",false,() -> {
            speed=(speed+1)%RATES.length; replay.rate(RATES[speed]); redraw(true);
        });
        Glyph.CLOCK.attach(rate);
        chip(buttons,rate,4);
        time=text("",12,colors.ink,true);
        time.setGravity(wide ? Gravity.END|Gravity.CENTER_VERTICAL : Gravity.CENTER);
        if (wide) {
            time.setPadding(dp(8),0,dp(8),0);
            buttons.addView(time,new LayoutParams(0,dp(48),1));
        }
        playback.addView(buttons,new LayoutParams(-1,-2));
        if (!wide) playback.addView(time,new LayoutParams(-1,dp(25)));
        timeline=new SeekBar(context);
        timeline.setMax(10000);
        timeline.setProgressTintList(ColorStateList.valueOf(colors.accent));
        timeline.setThumbTintList(ColorStateList.valueOf(colors.accent));
        timeline.setContentDescription(t("Время гонки","Race timeline"));
        timeline.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(SeekBar seek,int position,boolean user) {
                if (user) { replay.seek(replay.duration*position/seek.getMax()); redraw(true); }
            }
            @Override public void onStartTrackingTouch(SeekBar seek) {
                scrubbing=true; resume=replay.playing;
                replay.pause(); redraw(true);
            }
            @Override public void onStopTrackingTouch(SeekBar seek) {
                scrubbing=false;
                if (resume && replay.elapsed<replay.duration) replay.play();
                redraw(true);
            }
        });
        playback.addView(timeline,new LayoutParams(-1,dp(36)));
        LayoutParams transportSize=new LayoutParams(-1,-2);
        transportSize.topMargin=dp(5);
        addView(playback,transportSize);

        LinearLayout body=new LinearLayout(context);
        body.setOrientation(wide ? HORIZONTAL : VERTICAL);
        LayoutParams bodySize=new LayoutParams(-1,0,1);
        bodySize.topMargin=dp(6);
        addView(body,bodySize);
        LinearLayout mapPanel=panel(VERTICAL,1);
        mapPanel.setClipToOutline(true);
        mapPanel.addView(map,new LayoutParams(-1,0,1));
        TextView mapNote=text(t("Палец — сдвиг · два пальца — зум и поворот","Drag to pan · pinch or twist to navigate"),10,colors.muted,false);
        mapNote.setPadding(dp(6),dp(3),dp(6),dp(4));
        mapPanel.addView(mapNote,new LayoutParams(-1,-2));
        body.addView(mapPanel,wide ? new LayoutParams(0,-1,1) : new LayoutParams(-1,0,1));
        LinearLayout instruments=new LinearLayout(context);
        int hudHeight=getResources().getConfiguration().screenHeightDp<600 ? 145 : 168;
        LayoutParams hudGroup=wide ? new LayoutParams(0,-1,1) : new LayoutParams(-1,dp(hudHeight));
        if (wide) hudGroup.leftMargin=dp(6);
        else hudGroup.topMargin=dp(6);
        body.addView(instruments,hudGroup);
        a=new RaceHud(context,replay.a,colors,english,"A",colors.red);
        b=replay.hasReference() ? new RaceHud(context,replay.b,colors,english,"B",colors.blue) : null;
        instruments.addView(a,new LayoutParams(0,-1,1));
        if (b!=null) {
            LayoutParams second=new LayoutParams(0,-1,1);
            second.leftMargin=dp(5);
            instruments.addView(b,second);
        }
        redraw(true);
    }



    void pause() { replay.pause(); resume=false; redraw(true); }

    void mode(int mode) { mapState.mode(mode); }

    private void showFollow() {
        boolean on=map.following();
        follow.setSelected(on);
        follow.setTextColor(on ? colors.accentInk : colors.ink);
        buttonBackground(follow,on);
        Glyph.FOLLOW.attach(follow);
    }

    private void toggle() {
        if (replay.playing) replay.pause();
        else replay.play();
        redraw(true);
    }

    private void advance() { replay.advance(); redraw(false); }

    private void redraw(boolean force) {
        if (force) replay.refreshInputs();
        map.raceFrame(force); a.invalidate();
        if (b!=null) b.invalidate();
        int tenth=(int)(replay.elapsed*10);
        if (force || !replay.playing || tenth!=previous) {
            previous=tenth;
            if (!scrubbing) timeline.setProgress((int)Math.round(timeline.getMax()*replay.elapsed/replay.duration));
            play.setText(replay.playing ? t("Пауза","Pause") : t("Старт","Play"));
            Glyph icon=replay.playing ? Glyph.PAUSE : Glyph.PLAY;
            if (playIcon!=icon) { playIcon=icon; icon.attach(play); }
            rate.setText((speed==0 ? "0.5" : Integer.toString((int)RATES[speed]))+"×");
            String clock=formatTime(replay.elapsed)+" / "+formatTime(replay.duration);
            time.setText(replay.a.lap.rally() ? "≈ "+clock : replay.hasReference() && !replay.a.lap.hasWorld() ? clock+"    ·    Δ A − B  "+numbers.signed(replay.gap(),2)+t(" с"," s") : clock);
        }
        removeCallbacks(frame);
        if (replay.playing && isAttachedToWindow()) postOnAnimation(frame);
    }

    @Override protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        if (replay.playing) postOnAnimation(frame);
    }

    @Override protected void onDetachedFromWindow() {
        removeCallbacks(frame);
        super.onDetachedFromWindow();
    }

    private String formatTime(double seconds) {
        int tenths=(int)Math.round(seconds*10), whole=tenths/10%60;
        return tenths/600+":"+(whole<10 ? "0" : "")+whole+(english ? "." : ",")+tenths%10;
    }

    private int dp(float value) { return Math.round(value*getResources().getDisplayMetrics().density); }
    private String t(String ru,String en) { return english ? en : ru; }

    private GradientDrawable shape(int color,int radius,int outline) {
        GradientDrawable d=new GradientDrawable();
        d.setColor(color); d.setCornerRadius(dp(radius));
        if (outline!=0) d.setStroke(dp(1),outline);
        return d;
    }

    private LinearLayout panel(int orientation,int padding) {
        LinearLayout panel=new LinearLayout(getContext());
        panel.setOrientation(orientation);
        if (orientation==HORIZONTAL) panel.setGravity(Gravity.CENTER_VERTICAL);
        panel.setPadding(dp(padding),dp(padding),dp(padding),dp(padding));
        panel.setBackground(shape(colors.surface,14,colors.border));
        return panel;
    }

    private TextView text(String value,int size,int color,boolean bold) {
        TextView text=new TextView(getContext());
        text.setText(value); text.setTextSize(size); text.setTextColor(color); text.setSingleLine(true);
        text.setEllipsize(TextUtils.TruncateAt.END);
        if (bold) text.setTypeface(Typeface.DEFAULT_BOLD);
        return text;
    }

    private TextView button(String label,boolean primary,Runnable click) {
        int ink=primary ? colors.accentInk : colors.ink;
        TextView button=text(label,12,ink,true);
        button.setGravity(Gravity.CENTER);
        button.setMinHeight(dp(48)); button.setMinWidth(dp(48));
        button.setPadding(dp(10),0,dp(10),0);
        buttonBackground(button,primary);
        button.setFocusable(true);
        button.setOnClickListener(view -> click.run());
        return button;
    }

    private void buttonBackground(TextView button,boolean primary) {
        int fill=primary ? colors.accent : colors.raised, ink=primary ? colors.accentInk : colors.ink;
        button.setBackground(new RippleDrawable(ColorStateList.valueOf(Colors.alpha(ink,45)),
            shape(fill,24,0),shape(0xffffffff,24,0)));
    }

    private void chip(LinearLayout line,View button,int margin) {
        LayoutParams size=new LayoutParams(-2,-2);
        size.leftMargin=dp(margin);
        line.addView(button,size);
    }
}
