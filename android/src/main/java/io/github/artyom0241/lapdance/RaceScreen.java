package io.github.artyom0241.lapdance;

import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.text.TextUtils;
import android.view.ContextThemeWrapper;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.Menu;
import android.view.View;
import android.widget.ImageButton;
import android.widget.LinearLayout;
import android.widget.PopupMenu;
import android.widget.SeekBar;
import android.widget.TextView;

import java.text.DecimalFormat;
import java.text.DecimalFormatSymbols;
import java.util.Locale;

final class RaceScreen extends LinearLayout {
    private static final double[] RATES={.25,.5,.75,1,1.25,1.5,2,4};
    private final Colors colors;
    private final boolean english,wide;
    private final Numbers numbers;
    private final DecimalFormat speedFormat;
    private final RaceReplay replay;
    private final Workspace mapState;
    private final MapPlot map;
    private final RaceHud a,b;
    private final SeekBar timeline;
    private final TextView play,rate,time,follow;
    private final Runnable frame=this::advance;
    private boolean scrubbing,resume;
    private Glyph playIcon;
    private PopupMenu speedMenu;
    private int previous=-1;

    RaceScreen(Context context,Colors colors,boolean english,boolean wide,RaceReplay replay,
               LapData.Comparison data,int mode,RaceScreen previousScreen,Runnable chooseMap) {
        super(context);
        this.colors=colors; this.english=english; this.wide=wide; this.replay=replay;
        numbers=new Numbers(english);
        speedFormat=new DecimalFormat("0.##",DecimalFormatSymbols.getInstance(english ? Locale.US : Locale.forLanguageTag("ru-RU")));
        setOrientation(VERTICAL);
        setFocusableInTouchMode(true);
        setDefaultFocusHighlightEnabled(false);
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
        ImageButton start=boundaryButton(Glyph.RESTART,t("К началу","Go to start"),() -> seekTo(0));
        ImageButton end=boundaryButton(Glyph.FINISH,t("К концу","Go to end"),() -> seekTo(replay.duration));
        if (wide) chip(buttons,start,0);
        playerControl(buttons,skipButton(-5));
        playerControl(buttons,skipButton(-1));
        play=button("",true,this::toggle);
        playerControl(buttons,play);
        playerControl(buttons,skipButton(1));
        playerControl(buttons,skipButton(5));
        if (wide) chip(buttons,end,4);
        rate=button("",false,this::showSpeedMenu);
        rate.setTooltipText(t("Скорость воспроизведения","Playback speed"));
        showRate();
        if (wide) Glyph.CLOCK.attach(rate);
        time=text("",12,colors.ink,true);
        time.setGravity(wide ? Gravity.END|Gravity.CENTER_VERTICAL : Gravity.CENTER);
        LinearLayout details=buttons;
        playback.addView(buttons,new LayoutParams(-1,-2));
        if (wide) {
            time.setPadding(dp(8),0,dp(8),0);
            chip(details,rate,10);
        } else {
            details=new LinearLayout(context);
            details.setGravity(Gravity.CENTER_VERTICAL);
            time.setSingleLine(false);
            time.setMaxLines(2);
            chip(details,start,0);
            chip(details,end,4);
            LayoutParams detailsSize=new LayoutParams(-1,-2);
            detailsSize.topMargin=dp(4);
            playback.addView(details,detailsSize);
        }
        details.addView(time,new LayoutParams(0,dp(48),1));
        if (!wide) chip(details,rate,4);
        timeline=new SeekBar(context);
        timeline.setMax(10000);
        timeline.setProgressTintList(ColorStateList.valueOf(colors.accent));
        timeline.setThumbTintList(ColorStateList.valueOf(colors.accent));
        timeline.setContentDescription(t("Время гонки","Race timeline"));
        timeline.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(SeekBar seek,int position,boolean user) {
                if (user) seekTo(replay.duration*position/seek.getMax());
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

    private void seekTo(double seconds) {
        replay.seek(seconds);
        redraw(true);
    }

    private void seekBy(int seconds) {
        if (replay.playing) replay.advance();
        seekTo(replay.elapsed+seconds);
    }

    boolean handlePlaybackKey(KeyEvent event) {
        if (speedMenu!=null || (!event.hasNoModifiers() && !event.hasModifiers(KeyEvent.META_SHIFT_ON))) return false;
        int step=event.isShiftPressed() ? 5 : 1;
        Runnable action;
        switch (event.getKeyCode()) {
            case KeyEvent.KEYCODE_SPACE:
                if (!event.hasNoModifiers()) return false;
                if (event.getAction()==KeyEvent.ACTION_DOWN && event.getRepeatCount()==0) toggle();
                return true;
            case KeyEvent.KEYCODE_DPAD_LEFT: action=() -> seekBy(-step); break;
            case KeyEvent.KEYCODE_DPAD_RIGHT: action=() -> seekBy(step); break;
            case KeyEvent.KEYCODE_DPAD_DOWN: action=() -> seekBy(-5); break;
            case KeyEvent.KEYCODE_DPAD_UP: action=() -> seekBy(5); break;
            case KeyEvent.KEYCODE_MOVE_HOME: action=() -> seekTo(0); break;
            case KeyEvent.KEYCODE_MOVE_END: action=() -> seekTo(replay.duration); break;
            default: return false;
        }
        if (event.getAction()==KeyEvent.ACTION_DOWN) action.run();
        return true;
    }

    private String speedLabel(double value) {
        return speedFormat.format(value)+"×";
    }

    private void showRate() {
        String value=speedLabel(replay.rate());
        rate.setText(value+" ▾");
        rate.setContentDescription(t("Скорость воспроизведения","Playback speed")+", "+value);
    }

    private void showSpeedMenu() {
        if (speedMenu!=null) return;
        Context menuTheme=new ContextThemeWrapper(getContext(),colors.light ? android.R.style.Theme_Material_Light : android.R.style.Theme_Material);
        PopupMenu menu=new PopupMenu(menuTheme,rate);
        speedMenu=menu;
        for (int i=0; i<RATES.length; i++)
            menu.getMenu().add(1,i,Menu.NONE,speedLabel(RATES[i])).setCheckable(true).setChecked(RATES[i]==replay.rate());
        menu.getMenu().setGroupCheckable(1,true,true);
        menu.setOnMenuItemClickListener(item -> {
            replay.rate(RATES[item.getItemId()]);
            showRate();
            redraw(true);
            return true;
        });
        menu.setOnDismissListener(popup -> speedMenu=null);
        menu.show();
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
            Glyph icon=replay.playing ? Glyph.PAUSE : Glyph.PLAY;
            if (playIcon!=icon) {
                playIcon=icon;
                play.setText(replay.playing ? t("Пауза","Pause") : t("Старт","Play"));
                icon.attach(play);
            }
            String clock=formatTime(replay.elapsed)+" / "+formatTime(replay.duration);
            time.setText(replay.a.lap.rally() ? "≈ "+clock : replay.hasReference() && !replay.a.lap.hasWorld() ?
                clock+(wide ? "    ·    " : "\n")+"Δ A − B  "+numbers.signed(replay.gap(),2)+t(" с"," s") : clock);
        }
        removeCallbacks(frame);
        if (replay.playing && isAttachedToWindow()) postOnAnimation(frame);
    }

    @Override protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        if (isInTouchMode()) requestFocus();
        if (replay.playing) postOnAnimation(frame);
    }

    @Override protected void onDetachedFromWindow() {
        removeCallbacks(frame);
        if (speedMenu!=null) speedMenu.dismiss();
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

    private TextView skipButton(int seconds) {
        int length=Math.abs(seconds);
        String label=(seconds<0 ? "−" : "+")+length+t(" с"," s");
        String name=seconds<0 ? t("Назад на ","Back ")+length+t(" с"," s")
            : t("Вперёд на ","Forward ")+length+t(" с"," s");
        TextView button=button(label,false,() -> seekBy(seconds));
        button.setContentDescription(name);
        button.setTooltipText(name);
        return button;
    }

    private ImageButton boundaryButton(Glyph glyph,String name,Runnable click) {
        ImageButton button=new ImageButton(getContext());
        button.setMinimumWidth(dp(48)); button.setMinimumHeight(dp(48));
        button.setPadding(dp(16),dp(16),dp(16),dp(16));
        button.setScaleType(ImageButton.ScaleType.FIT_CENTER);
        button.setImageDrawable(glyph.icon(colors.ink));
        button.setFocusable(true);
        button.setContentDescription(name);
        button.setTooltipText(name);
        button.setOnClickListener(view -> click.run());
        buttonBackground(button,false);
        return button;
    }

    private void playerControl(LinearLayout line,TextView button) {
        button.setPadding(dp(4),0,dp(4),0);
        if (wide) {
            if (button==play) button.setMinWidth(dp(78));
            chip(line,button,4);
        } else {
            LayoutParams size=new LayoutParams(0,dp(48),button==play ? 1.4f : 1);
            size.leftMargin=line.getChildCount()==0 ? 0 : dp(4);
            line.addView(button,size);
        }
    }

    private void buttonBackground(View button,boolean primary) {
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
