package io.github.artyom0241.lapdance;

import android.content.Context;
import android.content.SharedPreferences;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.inputmethod.InputMethodManager;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.ArrayDeque;

final class LiveScreen extends ScrollView {
    private final Colors colors;
    private final boolean english;
    private final Numbers numbers;
    private final SharedPreferences preferences;
    private final LiveConnection link;
    private final Handler handler=new Handler(Looper.getMainLooper());
    private final int gasColor,brakeColor,clutchColor;
    private final EditText address,code;
    private final LinearLayout setup,slipCard;
    private final TextView button,status,game,steeringLabel;
    private final TextView[] values=new TextView[4],pedals=new TextView[3];
    private final TextView frontSlip,rearSlip;
    private final Trace trace,slipTrace;
    private final ArrayDeque<Sample> samples=new ArrayDeque<>();
    private boolean locked;
    private int lastGame=-1;
    private LiveConnection.Snapshot last;
    private final Runnable refresh=new Runnable() {
        @Override public void run() {
            showSnapshot();
            handler.postDelayed(this,40);
        }
    };

    LiveScreen(Context context,Colors colors,boolean english,SharedPreferences preferences,LiveConnection link) {
        super(context);
        this.colors=colors; this.english=english; this.preferences=preferences; this.link=link;
        numbers=new Numbers(english);
        gasColor=Colors.rgb(colors.light ? 0x1b6d28 : 0x69d77a);
        brakeColor=colors.red; clutchColor=colors.blue;
        setFillViewport(true);
        LinearLayout page=column();
        page.setPadding(dp(3),dp(4),dp(3),dp(20));
        page.setFocusableInTouchMode(true);
        addView(page,new ScrollView.LayoutParams(-1,-2));

        LinearLayout connection=card();
        connection.addView(label(t("Прямой эфир","Live telemetry"),22,colors.ink,true));
        setup=column();
        add(setup,label(t("На ПК нажмите «Подключить телефон» и введите здесь адрес и код. Оба устройства должны быть в одной локальной сети.",
            "Select Connect a device on the PC and enter its address and code here. Both devices must be on the same local network."),13,colors.muted,false),5);
        LinearLayout fields=row();
        LinearLayout host=column(), pin=column();
        host.addView(label(t("Адрес ПК","PC address"),12,colors.muted,true));
        address=field("192.168.1.10:48173",InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_URI,21);
        address.setContentDescription(t("Адрес ПК","PC address"));
        address.setText(preferences.getString("liveAddress",""));
        add(host,address,4);
        pin.addView(label(t("Код","Code"),12,colors.muted,true));
        code=field("123456",InputType.TYPE_CLASS_NUMBER,6);
        code.setContentDescription(t("Код подключения","Pairing code"));
        add(pin,code,4);
        fields.addView(host,new LinearLayout.LayoutParams(0,-2,1));
        LinearLayout.LayoutParams pinWidth=new LinearLayout.LayoutParams(dp(98),-2);
        pinWidth.leftMargin=dp(8);
        fields.addView(pin,pinWidth);
        add(setup,fields,12);
        add(connection,setup,0);
        LinearLayout controls=row();
        controls.setGravity(Gravity.CENTER_VERTICAL);
        button=label(t("Подключиться","Connect"),14,colors.accentInk,true);
        button.setPadding(dp(14),0,dp(14),0);
        button.setGravity(Gravity.CENTER);
        button.setBackground(shape(colors.accent,colors.accent));
        button.setOnClickListener(view -> toggle());
        controls.addView(button,new LinearLayout.LayoutParams(-2,dp(44)));
        status=label("",13,colors.muted,false);
        LinearLayout.LayoutParams statusWidth=new LinearLayout.LayoutParams(0,-2,1);
        statusWidth.leftMargin=dp(12);
        controls.addView(status,statusWidth);
        add(connection,controls,10);
        add(page,connection,0);

        LinearLayout readings=card();
        game=label(t("Заезд","Session"),18,colors.ink,true);
        readings.addView(game);
        LinearLayout motion=row(), controlsRow=row();
        metric(motion,0,t("Скорость, км/ч","Speed, km/h"));
        metric(motion,1,t("Обороты, об/мин","Engine, rpm"));
        metric(controlsRow,2,t("Передача","Gear"));
        steeringLabel=metric(controlsRow,3,t("Руль","Steering"));
        add(readings,motion,10);
        add(readings,controlsRow,6);
        add(page,readings,8);

        slipCard=card();
        slipCard.addView(label(t("Угол увода шин (оценка)","Tyre slip angle (estimate)"),18,colors.ink,true));
        LinearLayout slipLegend=row();
        frontSlip=label("",12,colors.blue,true);
        rearSlip=label("",12,colors.red,true);
        slipLegend.addView(frontSlip,new LinearLayout.LayoutParams(0,-2,1));
        slipLegend.addView(rearSlip,new LinearLayout.LayoutParams(0,-2,1));
        add(slipCard,slipLegend,8);
        slipTrace=new Trace(context,true);
        addTrace(slipCard,slipTrace);
        slipCard.setVisibility(GONE);
        add(page,slipCard,8);

        LinearLayout input=card();
        input.addView(label(t("Педали","Pedals"),18,colors.ink,true));
        LinearLayout legend=row();
        int[] hues={gasColor,brakeColor,clutchColor};
        for (int i=0;i<pedals.length;i++) {
            pedals[i]=label("",12,hues[i],true);
            legend.addView(pedals[i],new LinearLayout.LayoutParams(0,-2,1));
        }
        add(input,legend,8);
        trace=new Trace(context,false);
        addTrace(input,trace);
        add(page,input,8);
        page.requestFocus();
        showSnapshot();
    }

    @Override protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        handler.post(refresh);
    }

    @Override protected void onDetachedFromWindow() {
        handler.removeCallbacks(refresh);
        super.onDetachedFromWindow();
    }

    private void toggle() {
        if (locked) {
            link.close();
            showSnapshot();
            return;
        }
        String host=address.getText().toString().trim(), pin=code.getText().toString();
        try {
            link.open(host,pin);
        } catch (IllegalArgumentException invalid) {
            status.setText(t("Проверьте IPv4-адрес, порт и код из шести цифр.",
                "Check the IPv4 address, port and six-digit code."));
            return;
        }
        preferences.edit().putString("liveAddress",host).apply();
        InputMethodManager keyboard=(InputMethodManager)getContext().getSystemService(Context.INPUT_METHOD_SERVICE);
        if (keyboard!=null) keyboard.hideSoftInputFromWindow(getWindowToken(),0);
        address.clearFocus();
        code.clearFocus();
        showSnapshot();
    }

    private void showSnapshot() {
        LiveConnection.Snapshot snapshot=link.current();
        if (snapshot==last) return;
        last=snapshot;
        LiveConnection.Frame frame=snapshot.frame;
        int simulator=frame==null ? -1 : frame.game;
        boolean receiving=frame!=null && frame.receiving();
        set(game,frame==null ? t("Заезд","Session") : frame.simulator());
        boolean active=snapshot.state==LiveConnection.State.CONNECTING || snapshot.state==LiveConnection.State.CONNECTED;
        int fieldsVisibility=snapshot.state==LiveConnection.State.CONNECTED ? GONE : VISIBLE;
        if (setup.getVisibility()!=fieldsVisibility) setup.setVisibility(fieldsVisibility);
        if (active!=locked) {
            locked=active;
            address.setEnabled(!active);
            code.setEnabled(!active);
            button.setText(active ? t("Отключиться","Disconnect") : t("Подключиться","Connect"));
            button.setTextColor(active ? colors.ink : colors.accentInk);
            button.setBackground(active ? shape(colors.raised,colors.border) : shape(colors.accent,colors.accent));
        }
        String message;
        switch (snapshot.state) {
            case CONNECTING: message=t("Подключение…","Connecting…"); break;
            case CONNECTED: message=receiving ? t("● В эфире","● Live") : t("Ожидание симулятора","Waiting for simulator"); break;
            case REJECTED: message=t("Неверный код подключения","Incorrect pairing code"); break;
            case LOST: message=t("Нет связи с ПК","PC unavailable"); break;
            default: message=t("Нет подключения","Not connected");
        }
        set(status,message);
        status.setTextColor(receiving ? gasColor : colors.muted);
        set(steeringLabel, simulator==0 ? t("Руль, °","Steering, °") :
            simulator==1 || simulator==2 ? t("Руль, %","Steering, %") : t("Руль","Steering"));
        set(values[0],receiving ? numbers.value(frame.speed,0) : "—");
        set(values[1],receiving ? numbers.value(frame.rpm,0) : "—");
        set(values[2],receiving ? gear(frame.gear) : "—");
        set(values[3],receiving ? numbers.signed(frame.steering*(simulator==0 ? 1 : 100),0) : "—");
        set(pedals[0],t("Газ ","Throttle ")+percent(receiving ? frame.gas : Double.NaN));
        set(pedals[1],t("Тормоз ","Brake ")+percent(receiving ? frame.brake : Double.NaN));
        set(pedals[2],t("Сцепление ","Clutch ")+percent(receiving ? frame.clutch : Double.NaN));
        int slipVisibility=receiving && frame.axleSlip ? VISIBLE : GONE;
        if (slipCard.getVisibility()!=slipVisibility) slipCard.setVisibility(slipVisibility);
        if (slipVisibility==VISIBLE) {
            set(frontSlip,t("Передняя ось ","Front axle ")+angle(frame.frontSlip));
            set(rearSlip,t("Задняя ось ","Rear axle ")+angle(frame.rearSlip));
            slipTrace.invalidate();
        }
        if (simulator!=lastGame || !receiving) samples.clear();
        lastGame=simulator;
        if (receiving) {
            long now=SystemClock.elapsedRealtime();
            samples.add(new Sample(now,frame));
            while (now-samples.peekFirst().time>Trace.WINDOW) samples.removeFirst();
        }
        trace.invalidate();
    }

    private String gear(int selected) {
        if (selected==LiveConnection.NO_GEAR) return "—";
        if (selected==-1) return "R";
        return selected==0 ? "N" : Integer.toString(selected);
    }

    private String percent(double value) {
        return Double.isFinite(value) ? numbers.value(value*100,0)+"%" : "—";
    }

    private String angle(double value) {
        return Double.isFinite(value) ? numbers.signed(value,1)+"°" : "—";
    }

    private TextView metric(LinearLayout row,int index,String title) {
        LinearLayout tile=column();
        tile.setPadding(dp(10),dp(6),dp(10),dp(7));
        tile.setBackground(shape(colors.plot,colors.border));
        TextView name=label(title,12,colors.muted,true);
        tile.addView(name);
        values[index]=label("—",25,colors.ink,true);
        values[index].setTypeface(Typeface.MONOSPACE,Typeface.BOLD);
        add(tile,values[index],1);
        LinearLayout.LayoutParams layout=new LinearLayout.LayoutParams(0,-2,1);
        if (index%2!=0) layout.leftMargin=dp(6);
        row.addView(tile,layout);
        return name;
    }

    private EditText field(String hint,int mode,int maxLength) {
        EditText input=new EditText(getContext());
        input.setInputType(mode);
        input.setFilters(new InputFilter[]{new InputFilter.LengthFilter(maxLength)});
        input.setSingleLine(true);
        input.setTextSize(16);
        input.setTextColor(colors.ink);
        input.setHintTextColor(colors.muted);
        input.setHint(hint);
        input.setPadding(dp(10),0,dp(8),0);
        input.setMinHeight(dp(44));
        input.setBackground(shape(colors.plot,colors.border));
        return input;
    }

    private void set(TextView view,String value) { if (!TextUtils.equals(view.getText(),value)) view.setText(value); }
    private String t(String ru,String en) { return english ? en : ru; }
    private int dp(float value) { return Math.round(getResources().getDisplayMetrics().density*value); }
    private LinearLayout row() { return new LinearLayout(getContext()); }
    private LinearLayout column() {
        LinearLayout layout=new LinearLayout(getContext());
        layout.setOrientation(LinearLayout.VERTICAL);
        return layout;
    }
    private LinearLayout card() {
        LinearLayout panel=column();
        panel.setPadding(dp(12),dp(10),dp(12),dp(11));
        panel.setBackground(shape(colors.surface,colors.border));
        return panel;
    }
    private void add(LinearLayout parent,View child,int gap) {
        LinearLayout.LayoutParams layout=new LinearLayout.LayoutParams(-1,-2);
        layout.topMargin=dp(gap);
        parent.addView(child,layout);
    }
    private void addTrace(LinearLayout parent,Trace view) {
        LinearLayout.LayoutParams chart=new LinearLayout.LayoutParams(-1,dp(144));
        chart.topMargin=dp(7);
        parent.addView(view,chart);
    }
    private GradientDrawable shape(int fill,int outline) {
        GradientDrawable shape=new GradientDrawable();
        shape.setColor(fill);
        shape.setCornerRadius(dp(12));
        shape.setStroke(dp(1),outline);
        return shape;
    }
    private TextView label(String value,int size,int color,boolean bold) {
        TextView text=new TextView(getContext());
        text.setText(value);
        text.setTextSize(size);
        text.setTextColor(color);
        if (bold) text.setTypeface(Typeface.DEFAULT,Typeface.BOLD);
        return text;
    }

    private static final class Sample {
        final long time;
        final LiveConnection.Frame frame;
        Sample(long time,LiveConnection.Frame frame) { this.time=time; this.frame=frame; }
    }

    private final class Trace extends View {
        private static final long WINDOW=8000;
        private final boolean slip;
        private final int[] hues;
        private final Paint paint=new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Path line=new Path();
        Trace(Context context,boolean slip) {
            super(context);
            this.slip=slip;
            hues=slip ? new int[]{colors.blue,colors.red} : new int[]{gasColor,brakeColor,clutchColor};
            setBackground(shape(colors.plot,colors.border));
        }
        @Override protected void onDraw(Canvas canvas) {
            super.onDraw(canvas);
            float left=dp(slip ? 33 : 9),top=dp(9),right=getWidth()-dp(9),bottom=getHeight()-dp(21);
            paint.setStyle(Paint.Style.FILL);
            paint.setStrokeWidth(dp(1));
            paint.setColor(colors.grid);
            for (int i=0;i<=4;i++) {
                float x=left+(right-left)*i/4;
                float y=top+(bottom-top)*i/4;
                canvas.drawLine(left,y,right,y,paint);
                canvas.drawLine(x,top,x,bottom,paint);
            }
            paint.setColor(colors.muted);
            paint.setTextSize(dp(10));
            if (slip) {
                canvas.drawText("+20°",dp(4),top+dp(6),paint);
                canvas.drawText("0°",dp(9),(top+bottom)/2+dp(3),paint);
                canvas.drawText("−20°",dp(4),bottom,paint);
            }
            canvas.drawText(t("−8 с","−8 s"),left,getHeight()-dp(6),paint);
            String now=t("Сейчас","Now");
            canvas.drawText(now,right-paint.measureText(now),getHeight()-dp(6),paint);
            if (samples.isEmpty()) return;
            long end=samples.peekLast().time;
            canvas.save();
            canvas.clipRect(left,top,right,bottom);
            paint.setStyle(Paint.Style.STROKE);
            paint.setStrokeWidth(dp(2));
            for (int i=0;i<hues.length;i++) {
                line.rewind();
                boolean drawing=false;
                long previous=0;
                for (Sample sample:samples) {
                    double value=traceValue(sample.frame,i);
                    if (!Double.isFinite(value)) { drawing=false; continue; }
                    float x=right-(right-left)*(end-sample.time)/WINDOW;
                    float y=bottom-(bottom-top)*(float)value;
                    if (drawing && sample.time-previous<300) line.lineTo(x,y);
                    else line.moveTo(x,y);
                    drawing=true; previous=sample.time;
                }
                paint.setColor(hues[i]);
                canvas.drawPath(line,paint);
            }
            canvas.restore();
        }

        private double traceValue(LiveConnection.Frame frame,int channel) {
            if (slip) return .5+(channel==0 ? frame.frontSlip : frame.rearSlip)/40;
            return channel==0 ? frame.gas : channel==1 ? frame.brake : frame.clutch;
        }
    }
}
