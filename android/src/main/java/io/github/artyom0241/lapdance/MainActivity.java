package io.github.artyom0241.lapdance;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.Dialog;
import android.content.ActivityNotFoundException;
import android.content.ClipData;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.res.ColorStateList;
import android.content.res.Configuration;
import android.content.pm.PackageManager;
import android.content.pm.PackageInstaller;
import android.database.Cursor;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.RippleDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.OpenableColumns;
import android.provider.Settings;
import android.text.TextUtils;
import android.view.ContextThemeWrapper;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.View;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.File;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

import static io.github.artyom0241.lapdance.LapData.*;

public final class MainActivity extends Activity {
    private static final int LAPS=100, FILE_A=101, FILE_B=102, IBT_A=103, IBT_B=104, ALLOW_UPDATE=105;
    private final Workspace state=new Workspace();
    private final ExecutorService worker=Executors.newSingleThreadExecutor();
    private final Lap[] laps=new Lap[2];
    private final TextView[] readings=new TextView[6], metricNames=new TextView[6];
    private SharedPreferences settings;
    private boolean english,light,selectionMode,busy,raceOpen,faqOpen,liveOpen;
    private final LiveConnection liveConnection=new LiveConnection();
    private boolean updateStarted,resumed;
    private boolean updateChecking,updateChecked,updateFailed,manualUpdate;
    private String installed;
    private ReleaseCheck pendingUpdate;
    private ReleaseCheck latestRelease;
    private ReleaseCheck waitingForPermission;
    private boolean installing;
    private volatile int installSession=-1;
    private String installStatus;
    private PackageInstaller installer;
    private final PackageInstaller.SessionCallback installCallback=new PackageInstaller.SessionCallback() {
        @Override public void onCreated(int sessionId) { }
        @Override public void onBadgingChanged(int sessionId) { }
        @Override public void onActiveChanged(int sessionId,boolean active) { }
        @Override public void onProgressChanged(int sessionId,float progress) { }
        @Override public void onFinished(int sessionId,boolean success) {
            if (sessionId!=installSession) return;
            finishUpdate(success ? t("Обновление установлено","Update installed") :
                t("Установка прервана","Installation stopped"));
        }
    };
    private Dialog settingsWindow;
    private SettingsPanel settingsPanel;
    private Colors colors;
    private Numbers numbers;
    private TrackData.Navarra navarra;
    private LinearLayout mapCard;
    private MapPlot map;
    private ChartPlot charts,overview;
    private ScrollView primaryScroll,secondaryScroll;
    private TextView windowSummary,mapChoice,mapSelect,chartSelect,mapNote;
    private ProgressBar progress;
    private RaceReplay replay;
    private RaceScreen raceScreen;
    private JSONArray faqContent;

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        settings=getSharedPreferences("lap-dance",MODE_PRIVATE);
        installer=getPackageManager().getPackageInstaller();
        installer.registerSessionCallback(installCallback,new Handler(Looper.getMainLooper()));
        try { installed=getPackageManager().getPackageInfo(getPackageName(),0).versionName; }
        catch (PackageManager.NameNotFoundException ignored) { installed="—"; }
        english=settings.getBoolean("english",false); light=settings.getBoolean("light",false);
        state.mode=settings.getInt("map",Workspace.DIAGRAM)==Workspace.LINES ? Workspace.LINES : Workspace.DIAGRAM;
        try (InputStream diagram=getAssets().open("navarra-speedlong.diagram")) {
            navarra=new TrackData.Navarra(diagram);
        } catch (IOException error) { android.util.Log.e("LapDance","Bundled map could not be loaded",error); }
        build();
    }

    @Override public void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        build();
        if (settingsWindow!=null) renderSettings();
    }

    @Override protected void onResume() {
        super.onResume();
        resumed=true;
        if (!updateStarted) {
            updateStarted=true;
            checkUpdates(false);
        }
        offerUpdate();
    }

    private void checkUpdates(boolean manual) {
        if (installing) return;
        if (manual) installStatus=null;
        if (manual) { manualUpdate=true; pendingUpdate=null; }
        if (updateChecking) return;
        updateChecking=true; updateFailed=false;
        updateSettingsStatus();
        new Thread(() -> {
            ReleaseCheck found=null;
            boolean error=false;
            try { found=ReleaseCheck.search(installed); }
            catch (IOException failure) { error=true; }
            ReleaseCheck update=found;
            boolean failed=error;
            runOnUiThread(() -> {
                if (isDestroyed() || isFinishing()) return;
                updateChecking=false; updateFailed=failed; updateChecked=!failed;
                if (!failed) latestRelease=update;
                if (!manualUpdate && !failed) pendingUpdate=update;
                updateSettingsStatus();
                offerUpdate();
            });
        },"Lap Dance update check").start();
    }

    @Override public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        if (focused) offerUpdate();
    }

    private void offerUpdate() {
        if (pendingUpdate==null || !resumed || !hasWindowFocus() || busy || installing || raceOpen || liveOpen || settingsWindow!=null || isFinishing()) return;
        ReleaseCheck update=pendingUpdate;
        pendingUpdate=null;
        dialog().setTitle(t("Доступно обновление","Update available"))
                .setMessage(t("Вышла Lap Dance ","Lap Dance ")+update.version+
                    t(". Установить обновление сейчас?"," is available. Install it now?"))
                .setPositiveButton(t("Обновить","Update"),(window,which) -> installUpdate(update))
                .setNegativeButton(t("Позже","Later"),null)
                .show();
    }

    private void installUpdate(ReleaseCheck update) {
        if (update==null || installing) return;
        pendingUpdate=null;
        installing=true;
        if (getPackageManager().canRequestPackageInstalls()) { downloadUpdate(update); return; }
        waitingForPermission=update;
        installStatus=t("Разреши установку для Lap Dance в настройках Android.","Allow Lap Dance to install updates in Android settings.");
        updateSettingsStatus();
        Toast.makeText(this,installStatus,Toast.LENGTH_LONG).show();
        try {
            Intent settings=new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,Uri.parse("package:"+getPackageName()));
            startActivityForResult(settings,ALLOW_UPDATE);
        } catch (ActivityNotFoundException | SecurityException unavailable) {
            finishUpdate(t("Android не разрешает установку из приложения.","Android disallows installation from this app."));
        }
    }

    private void downloadUpdate(ReleaseCheck update) {
        setInstallStatus(t("Скачиваем обновление…","Downloading the update…"));
        if (settingsWindow==null) Toast.makeText(this,installStatus,Toast.LENGTH_SHORT).show();
        new Thread(() -> {
            try {
                AndroidUpdater.install(getApplicationContext(),update,
                    percent -> runOnUiThread(() -> {
                        if (!isDestroyed() && installing)
                            setInstallStatus(t("Скачиваем… ","Downloading… ")+percent+"%");
                    }),
                    id -> {
                        installSession=id;
                        runOnUiThread(() -> {
                            if (!isDestroyed() && installing)
                                setInstallStatus(t("Устанавливаем обновление…","Installing the update…"));
                        });
                    });
            } catch (IOException | PackageManager.NameNotFoundException | RuntimeException failure) {
                android.util.Log.w("LapDance","Update installation failed",failure);
                runOnUiThread(() -> {
                    if (!isDestroyed())
                        finishUpdate(t("Не удалось установить обновление. Попробуй ещё раз.","Could not install the update. Try again."));
                });
            }
        },"Lap Dance installer").start();
    }

    private void setInstallStatus(String value) {
        installStatus=value;
        updateSettingsStatus();
    }

    private void finishUpdate(String message) {
        installSession=-1; installing=false; waitingForPermission=null;
        setInstallStatus(message);
        if (settingsWindow==null) Toast.makeText(this,message,Toast.LENGTH_LONG).show();
    }

    private String t(String ru,String en) { return english ? en : ru; }
    private int dp(float n) { return Math.round(n*getResources().getDisplayMetrics().density); }
    private LinearLayout column() {
        LinearLayout view=new LinearLayout(this);
        view.setOrientation(LinearLayout.VERTICAL);
        return view;
    }
    private LinearLayout row() {
        LinearLayout view=new LinearLayout(this);
        view.setGravity(Gravity.CENTER_VERTICAL);
        return view;
    }
    private TextView text(String contents,int size,int color,boolean bold) {
        TextView view=new TextView(this);
        view.setText(contents); view.setTextSize(size); view.setTextColor(color); view.setIncludeFontPadding(false);
        if (bold) view.setTypeface(Typeface.DEFAULT,Typeface.BOLD);
        return view;
    }
    private void singleLine(TextView view) {
        view.setSingleLine(true); view.setEllipsize(TextUtils.TruncateAt.END);
    }
    private GradientDrawable shape(int fill,int radius,int stroke) {
        GradientDrawable drawable=new GradientDrawable();
        drawable.setColor(fill); drawable.setCornerRadius(dp(radius));
        if (stroke!=0) drawable.setStroke(dp(1),stroke);
        return drawable;
    }
    private TextView button(String label,boolean primary,Runnable action) {
        int fill=primary ? colors.accent : colors.raised;
        int ink=primary ? colors.accentInk : colors.ink;
        TextView view=text(label,12,ink,true);
        singleLine(view); view.setGravity(Gravity.CENTER); view.setMinHeight(dp(40));
        view.setPadding(dp(11),dp(6),dp(11),dp(6));
        view.setBackground(new RippleDrawable(ColorStateList.valueOf(Colors.alpha(ink,42)),shape(fill,30,0),shape(0xffffffff,30,0)));
        view.setFocusable(true); view.setOnClickListener(ignored -> action.run());
        return view;
    }
    private void add(LinearLayout parent,View view,int top) {
        LinearLayout.LayoutParams size=new LinearLayout.LayoutParams(-1,-2);
        size.topMargin=dp(top); parent.addView(view,size);
    }
    private void inline(LinearLayout parent,View view,int left) {
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-2,-2);
        p.leftMargin=dp(left); parent.addView(view,p);
    }
    private void equal(LinearLayout parent,View view,int left) {
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(0,-1,1);
        p.leftMargin=dp(left); parent.addView(view,p);
    }
    private void space(LinearLayout parent) { parent.addView(new View(this),new LinearLayout.LayoutParams(0,1,1)); }
    private LinearLayout card() {
        LinearLayout panel=column();
        panel.setPadding(dp(10),dp(9),dp(10),dp(9));
        panel.setBackground(shape(colors.surface,16,colors.border));
        return panel;
    }
    private ScrollView scroller(LinearLayout content) {
        ScrollView source=new ScrollView(this);
        source.setVerticalScrollBarEnabled(false);
        source.addView(content,new ScrollView.LayoutParams(-1,-2));
        return source;
    }

    private void build() {
        int oldScroll=primaryScroll==null ? 0 : primaryScroll.getScrollY();
        int oldSecondary=secondaryScroll==null ? 0 : secondaryScroll.getScrollY();
        MapPlot former=map;
        state.listeners.clear();
        boolean wide=getResources().getConfiguration().screenWidthDp>=700;
        Colors[] choices=light ? Colors.LIGHT : Colors.DARK;
        int selected=settings.getInt(light ? "lightPalette" : "darkPalette",0);
        colors=choices[Math.max(0,Math.min(choices.length-1,selected))];
        numbers=new Numbers(english);
        getWindow().setStatusBarColor(colors.background);
        getWindow().setNavigationBarColor(colors.background);
        LinearLayout root=column();
        root.setBackgroundColor(colors.background);
        root.setOnApplyWindowInsetsListener((view,insets) -> {
            int left,right,top,bottom;
            if (Build.VERSION.SDK_INT>=30) {
                Insets bars=insets.getInsets(WindowInsets.Type.systemBars()|WindowInsets.Type.displayCutout());
                left=bars.left; right=bars.right; top=bars.top; bottom=bars.bottom;
            } else {
                left=insets.getSystemWindowInsetLeft(); right=insets.getSystemWindowInsetRight();
                top=insets.getSystemWindowInsetTop(); bottom=insets.getSystemWindowInsetBottom();
            }
            view.setPadding(left+dp(10),top+dp(4),right+dp(10),bottom+dp(4));
            return insets;
        });
        setContentView(root); root.requestApplyInsets();
        if (Build.VERSION.SDK_INT>=30) {
            int lightBars=WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS|WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
            root.post(() -> {
                WindowInsetsController controller=root.getWindowInsetsController();
                if (controller!=null) controller.setSystemBarsAppearance(light ? lightBars : 0,lightBars);
            });
        } else getWindow().getDecorView().setSystemUiVisibility(light ? View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR|View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR : 0);

        boolean compact=getResources().getConfiguration().orientation==Configuration.ORIENTATION_LANDSCAPE;
        boolean tabsInHeader=compact && getResources().getConfiguration().screenWidthDp>=800;
        LinearLayout tabs=row();
        boolean paired=hasReference();
        TextView compareTab=button(paired ? t("Сравнение","Comparison") : t("Обзор","Overview"),!raceOpen&&!faqOpen&&!liveOpen,this::closeRace);
        Glyph.COMPARE.attach(compareTab); inline(tabs,compareTab,0);
        TextView raceTab=button(t("Гонка","Race"),raceOpen,this::openRace);
        Glyph.RACE.attach(raceTab);
        raceTab.setEnabled(state.data!=null);
        raceTab.setAlpha(state.data!=null ? 1 : .55f);
        inline(tabs,raceTab,6);
        TextView liveTab=button(t("Эфир","Live"),liveOpen,this::openLive);
        inline(tabs,liveTab,6);
        TextView faqTab=button("FAQ",faqOpen,this::openFaq);
        faqTab.setContentDescription(t("Справка и ответы на вопросы","Help and frequently asked questions"));
        inline(tabs,faqTab,6);
        LinearLayout header=row();
        header.setPadding(dp(12),dp(6),dp(6),dp(6)); header.setBackground(shape(colors.surface,17,colors.border));
        if (!compact || getResources().getConfiguration().screenWidthDp>=640)
            header.addView(text("Lap Dance",22,colors.ink,true));
        if (tabsInHeader) inline(header,tabs,8);
        space(header);
        progress=new ProgressBar(this);
        progress.setIndeterminateTintList(ColorStateList.valueOf(colors.accent));
        progress.setVisibility(busy ? View.VISIBLE : View.GONE);
        header.addView(progress,new LinearLayout.LayoutParams(dp(19),dp(19)));
        TextView open=button(t("Открыть","Open"),true,() -> pick(LAPS));
        Glyph.FOLDER.attach(open); inline(header,open,5);
        TextView gear=button("",false,this::showSettings);
        gear.setMinWidth(dp(44)); gear.setContentDescription(t("Настройки","Settings")); Glyph.SETTINGS.attach(gear);
        inline(header,gear,5); add(root,header,0);

        if (!tabsInHeader) {
            HorizontalScrollView tabStrip=new HorizontalScrollView(this);
            tabStrip.setHorizontalScrollBarEnabled(false);
            tabStrip.addView(tabs);
            add(root,tabStrip,5);
        }

        if (liveOpen) {
            LinearLayout.LayoutParams content=new LinearLayout.LayoutParams(-1,0,1);
            content.topMargin=dp(5);
            root.addView(new LiveScreen(this,colors,english,settings,liveConnection),content);
            return;
        }

        if (faqOpen) {
            LinearLayout.LayoutParams content=new LinearLayout.LayoutParams(-1,0,1);
            content.topMargin=dp(5);
            root.addView(faq(),content);
            return;
        }

        if (raceOpen) {
            raceScreen=new RaceScreen(this,colors,english,wide||compact,replay,state.data,state.mode,raceScreen,this::mapMenu);
            LinearLayout.LayoutParams content=new LinearLayout.LayoutParams(-1,0,1); content.topMargin=dp(5);
            root.addView(raceScreen,content);
            return;
        }

        LinearLayout main=column();
        add(main,sessionTitle(),9);
        LinearLayout files=row();
        equal(files,lapCard(0),0); equal(files,lapCard(1),7); add(main,files,7);
        for (int j=0;j<2;j++) {
            LinearLayout metrics=row();
            for (int i=0;i<3;i++) equal(metrics,metric(i+3*j),i==0?0:6);
            add(main,metrics,6);
        }
        add(main,tools(),7);
        windowSummary=null;
        if (state.data!=null) add(main,sectors(),5);

        map=new MapPlot(this,state,colors,english);
        map.restore(former); map.selection(selectionMode);
        state.listeners.add(map);
        mapCard=card();
        LinearLayout mapHead=row();
        mapHead.addView(text(t("Карта траекторий","Driving lines"),16,colors.ink,true)); space(mapHead);
        mapSelect=button(selectionLabel(),false,this::toggleSelection); mapHead.addView(mapSelect);
        inline(mapHead,button(t("Вся карта","Fit map"),false,() -> map.fitWhole()),5);
        add(mapCard,mapHead,0);
        LinearLayout.LayoutParams mapSize=new LinearLayout.LayoutParams(-1,dp(wide?370:308));
        mapSize.topMargin=dp(5); mapCard.addView(map,mapSize);
        mapNote=text("",10,colors.muted,false); add(mapCard,mapNote,5);
        add(main,mapCard,8);

        overview=null;
        if (paired) {
            overview=new ChartPlot(this,state,colors,english,true); overview.selection(selectionMode);
            state.listeners.add(overview);
            LinearLayout compare=card();
            add(compare,text(t("Сравнение кругов","Lap comparison"),15,colors.ink,true),0);
            add(compare,overview,5); add(main,compare,8);
        }
        charts=new ChartPlot(this,state,colors,english,false); charts.selection(selectionMode);
        state.listeners.add(charts);
        LinearLayout telemetry=card(), chartHead=row();
        chartHead.addView(text(t("Телеметрия","Telemetry"),16,colors.ink,true)); space(chartHead);
        chartSelect=button(selectionLabel(),false,this::toggleSelection); chartHead.addView(chartSelect);
        add(telemetry,chartHead,0); add(telemetry,charts,5);

        if (wide) {
            LinearLayout panels=row();
            panels.setGravity(Gravity.TOP);
            primaryScroll=scroller(main); secondaryScroll=scroller(telemetry);
            equal(panels,primaryScroll,0); equal(panels,secondaryScroll,8);
            LinearLayout.LayoutParams height=new LinearLayout.LayoutParams(-1,0,1);
            height.topMargin=dp(3); root.addView(panels,height);
            ScrollView side=secondaryScroll;
            side.post(() -> side.scrollTo(0,oldSecondary));
        } else {
            add(main,telemetry,8);
            primaryScroll=scroller(main); secondaryScroll=null;
            root.addView(primaryScroll,new LinearLayout.LayoutParams(-1,0,1));
        }
        ScrollView mainScroll=primaryScroll;
        mainScroll.post(() -> mainScroll.scrollTo(0,oldScroll));
        state.listeners.add(flags -> updateMetrics((flags & (Workspace.DATA | Workspace.RANGE)) != 0));
        updateMetrics(true); updateMapMode();
    }

    private View sessionTitle() {
        String layout=t("Анализ заездов","Run analysis");
        Lap lap=laps[0]!=null ? laps[0] : laps[1];
        if (lap!=null) {
            String track=lap.track.replace('\\','/'), car=lap.car.replace('\\','/');
            layout=(state.data.maps.title==null ? track.replace("/", " · ") : state.data.maps.title)
                + "  /  " + (car.equalsIgnoreCase("mx5/mx52016") ? "Mazda MX-5 Cup" : car.replace("/", " · "));
        }
        TextView title=text(layout,13,colors.muted,true);
        title.setPadding(dp(3),0,0,0); return title;
    }

    private View lapCard(int slot) {
        LinearLayout panel=card(), top=row();
        Lap lap=laps[slot];
        int hue=slot==0 ? colors.red : colors.blue;
        TextView chip=text(slot==0 ? "A" : "B",13,hue,true);
        chip.setGravity(Gravity.CENTER); chip.setBackground(shape(Colors.mix(colors.surface,hue,.13),30,0));
        top.addView(chip,new LinearLayout.LayoutParams(dp(24),dp(24)));
        String empty=slot==0 ? t("Выбрать круг","Choose lap") : t("Добавить круг","Add a lap");
        TextView driver=text(lap==null ? empty :
            lap.driver.isEmpty() ? lap.filename : lap.driver,12,colors.ink,true);
        singleLine(driver);
        LinearLayout.LayoutParams width=new LinearLayout.LayoutParams(0,-2,1);
        width.leftMargin=dp(6); top.addView(driver,width); panel.addView(top);
        add(panel,text(lap==null ? "BLAP / OLAP / RPL / ACREPLAY / RAF" : (lap.rally() ? "≈ " : "")+numbers.lap(lap.duration),lap==null ? 10 : 16,hue,true),5);
        if (lap!=null) {
            TextView filename=text((lap.hasWorld() ? lap.formatLabel()+" · " : lap.optimal ? "OLAP · " : "BLAP · ") + lap.filename +
                    (lap.hasTelemetry() ? (lap.rally() ? " · NGP" : " · IBT") : ""),9,colors.muted,false);
            singleLine(filename); add(panel,filename,4);
        }
        panel.setContentDescription((slot==0?"A: ":"B: ")+driver.getText()+". "+t("Выбрать или заменить круг","Choose or replace lap"));
        panel.setFocusable(true); panel.setOnClickListener(view -> pick(slot==0 ? FILE_A : FILE_B));
        return panel;
    }

    private View metric(int i) {
        boolean paired=hasReference();
        String suffix=paired ? " A / B" : "";
        String[] names={t("ПОЗИЦИЯ","DISTANCE"),paired ? t("ДЕЛЬТА A − B","TIME DELTA A − B") : t("ВРЕМЯ ОТ СТАРТА","ELAPSED TIME"),
            paired ? t("РАСХОЖДЕНИЕ","LINE DIFFERENCE") : t("ПЕРЕДАЧА","GEAR"),
            t("СКОРОСТЬ","SPEED")+suffix,t("ГАЗ","THROTTLE")+suffix,t("ТОРМОЗ","BRAKE")+suffix};
        LinearLayout field=card(); field.setPadding(dp(8),dp(7),dp(6),dp(7));
        metricNames[i]=text(names[i],8,colors.muted,true); singleLine(metricNames[i]); field.addView(metricNames[i]);
        readings[i]=text("—",i==3?12:14,i==1?colors.accent:colors.ink,true); singleLine(readings[i]);
        add(field,readings[i],5);
        if (i==0) { field.setFocusable(true); field.setOnClickListener(view -> state.togglePin()); }
        return field;
    }

    private View tools() {
        LinearLayout controls=row();
        mapChoice=button("",false,this::mapMenu); controls.addView(mapChoice);
        Glyph.LAYERS.attach(mapChoice);
        boolean rally=laps[0]!=null && laps[0].rally();
        TextView telemetry=button(rally ? "NGP ▾" : "IBT ▾",false,this::telemetryMenu);
        telemetry.setContentDescription(rally ? t("Подключить NGP","Attach NGP") : t("Подключить IBT","Attach IBT"));
        if (laps[0]==null || laps[0].hasAuxiliaryTelemetry()) inline(controls,telemetry,5);
        if (state.data!=null) {
            if (hasReference()) inline(controls,button("A ↔ B",false,this::swap),5);
            space(controls); inline(controls,button(t("Весь круг","Full lap"),false,this::full),4);
        }
        HorizontalScrollView strip=new HorizontalScrollView(this);
        strip.setFillViewport(true); strip.setHorizontalScrollBarEnabled(false);
        strip.addView(controls);
        return strip;
    }

    private void openRace() {
        if (busy || state.data==null || raceOpen) return;
        if (replay==null) replay=new RaceReplay(state.data);
        faqOpen=liveOpen=false;
        raceOpen=true;
        build();
    }

    private void closeRace() {
        if (!raceOpen && !faqOpen && !liveOpen) return;
        if (raceOpen && raceScreen!=null) raceScreen.pause();
        raceOpen=false;
        faqOpen=liveOpen=false;
        build();
        offerUpdate();
    }

    private void openFaq() {
        if (faqOpen) return;
        if (raceOpen && raceScreen!=null) raceScreen.pause();
        raceOpen=liveOpen=false;
        faqOpen=true;
        build();
    }

    private void openLive() {
        if (liveOpen) return;
        if (raceOpen && raceScreen!=null) raceScreen.pause();
        raceOpen=faqOpen=false;
        liveOpen=true;
        build();
    }

    private View faq() {
        LinearLayout page=column(), sections=column(), shortcuts=row();
        sections.setPadding(dp(4),dp(8),dp(4),dp(25));
        HorizontalScrollView strip=new HorizontalScrollView(this);
        strip.setHorizontalScrollBarEnabled(false);
        strip.addView(shortcuts);
        ScrollView scroll=scroller(sections);
        add(page,strip,2);
        page.addView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        add(sections,text(t("Справка Lap Dance","Lap Dance help"),25,colors.ink,true),4);
        try {
            if (faqContent==null) {
                try (InputStream file=getAssets().open("faq.json")) {
                    faqContent=new JSONArray(new String(buffer(file,128*1024).array(),StandardCharsets.UTF_8));
                }
            }
            int language=english ? 1 : 0;
            for (int i=0;i<faqContent.length();i++) {
                JSONObject topic=faqContent.getJSONObject(i);
                String name=topic.getJSONArray("title").getString(language);
                TextView heading=text(name,17,colors.accent,true);
                add(sections,heading,19);
                inline(shortcuts,button(name,false,() -> scroll.smoothScrollTo(0,heading.getTop()-dp(8))),i==0 ? 0 : 6);
                JSONArray items=topic.getJSONArray("cards");
                for (int j=0;j<items.length();j++) {
                    JSONObject entry=items.getJSONObject(j);
                    LinearLayout panel=card();
                    panel.setPadding(dp(14),dp(13),dp(14),dp(13));
                    add(panel,text(entry.getJSONArray("title").getString(language),14,colors.ink,true),0);
                    TextView answer=text(entry.getJSONArray("body").getString(language),14,colors.ink,false);
                    answer.setLineSpacing(dp(3),1);
                    add(panel,answer,7);
                    add(sections,panel,7);
                }
            }
        } catch (IOException | JSONException error) {
            add(sections,text(t("Справка недоступна.","Help is unavailable."),14,colors.muted,false),10);
        }
        return page;
    }

    private View sectors() {
        LinearLayout layout=column(), chips=row(), summary=row();
        Comparison data=state.data;
        for (int i=0;i<data.a.sectors.length;i++) {
            final Sector a=data.a.sectors[i];
            String duration=data.hasReference() ? numbers.signed(a.seconds-data.b.sectors[i].seconds,2) : numbers.value(a.seconds,2);
            inline(chips,button("S"+(i+1)+" "+duration,false,() -> state.window(a.start,a.end,true)),i==0?0:5);
        }
        HorizontalScrollView scroll=new HorizontalScrollView(this);
        scroll.setHorizontalScrollBarEnabled(false); scroll.addView(chips); add(layout,scroll,0);
        windowSummary=text("",12,colors.accent,true);
        summary.addView(windowSummary); space(summary);
        if (data.hasReference()) inline(summary,button(t("Макс. расхождение","Largest line gap"),false,this::peak),4);
        add(layout,summary,5); return layout;
    }

    private void updateMetrics(boolean rangeChanged) {
        Pair point=state.point;
        if (point==null) return;
        metricNames[0].setText(state.pinned ? t("ТОЧКА ЗАКРЕПЛЕНА","POSITION PINNED") : t("ПОЗИЦИЯ","DISTANCE"));
        readings[0].setText(numbers.value(point.distance,0)+t(" м"," m"));
        boolean rally=state.data.a.rally();
        String approx=rally ? "≈ " : "";
        if (hasReference()) {
            readings[1].setText(Double.isNaN(point.gap()) ? "—" : approx+numbers.signed(point.gap(),3)+t(" с"," s"));
            double offset=point.offset();
            String direction=Math.abs(offset)<.05 ? "" : offset>0 ? t(" левее"," left") : t(" правее"," right");
            readings[2].setText(Double.isNaN(offset) ? "—" : numbers.value(Math.abs(offset),1)+t(" м"," m")+direction);
        } else {
            readings[1].setText(approx+numbers.lap(point.a.time));
            double gear=state.data.a.signal(point.a,Signal.GEAR,Double.NaN);
            readings[2].setText(numbers.gear(gear));
        }
        readings[3].setText(readSignal(point,Signal.SPEED,1,t(" км/ч"," km/h")));
        readings[4].setText(readSignal(point,Signal.GAS,100," %"));
        readings[5].setText(readSignal(point,Signal.BRAKE,100," %"));
        if (rangeChanged && windowSummary!=null) {
            Pair start=state.data.at(state.start),end=state.data.at(state.end);
            String duration=hasReference() ? numbers.signed(end.gap()-start.gap(),3)+t(" с"," s") : numbers.lap(end.a.time-start.a.time);
            windowSummary.setText((state.section() ? t("Отрезок","Section") : rally ? t("Доп","Stage") : t("Круг","Lap"))+"   "+approx+duration);
        }
    }

    private String readSignal(Pair point,Signal signal,int factor,String unit) {
        double a=state.data.a.signal(point.a,signal,point.speedA)*factor;
        double b=hasReference() ? state.data.b.signal(point.b,signal,point.speedB)*factor : Double.NaN;
        if (Double.isNaN(a) && Double.isNaN(b)) return "—";
        return numbers.value(a,0)+(hasReference() ? " / "+numbers.value(b,0) : "")+unit;
    }

    private boolean hasReference() { return state.data!=null && state.data.hasReference(); }

    private void full() { if (state.data!=null) state.window(0,state.data.length,true); }
    private void peak() {
        if (!hasReference()) return;
        double d=state.data.peakOffset;
        state.window(d-65,d+65,true); state.point(d,true);
    }
    private void swap() {
        if (busy || !hasReference()) return;
        Lap a=laps[0],b=laps[1];
        submit(() -> prepare(b,a),result -> apply((Prepared)result));
    }

    private String selectionLabel() { return selectionMode ? t("Выбор ✓","Select ✓") : t("Выбор","Select"); }
    private void toggleSelection() {
        selectionMode=!selectionMode; state.cancelPreview();
        map.selection(selectionMode); charts.selection(selectionMode);
        if (overview!=null) overview.selection(selectionMode);
        mapSelect.setText(selectionLabel()); chartSelect.setText(selectionLabel()); updateMapMode();
    }

    private AlertDialog.Builder dialog() {
        return new AlertDialog.Builder(new ContextThemeWrapper(this,light ? android.R.style.Theme_Material_Light_Dialog_Alert
                : android.R.style.Theme_Material_Dialog_Alert));
    }

    private void showSettings() {
        if (settingsWindow!=null) return;
        if (raceOpen) raceScreen.pause();
        settingsWindow=new Dialog(this);
        settingsWindow.requestWindowFeature(Window.FEATURE_NO_TITLE);
        settingsWindow.setOnDismissListener(window -> { settingsWindow=null; settingsPanel=null; offerUpdate(); });
        renderSettings();
        settingsWindow.show();
        resizeSettings();
    }

    private void renderSettings() {
        int selected=settings.getInt(light ? "lightPalette" : "darkPalette",0);
        settingsPanel=new SettingsPanel(this,colors,english,selected,(language,theme,palette) -> {
            english=language; light=theme;
            SharedPreferences.Editor editor=settings.edit().putBoolean("english",english).putBoolean("light",light);
            if (palette>=0) editor.putInt(light ? "lightPalette" : "darkPalette",palette);
            editor.apply();
            build(); renderSettings();
        },() -> settingsWindow.dismiss(),() -> checkUpdates(true),() -> installUpdate(latestRelease));
        settingsWindow.setContentView(settingsPanel);
        updateSettingsStatus();
        resizeSettings();
    }

    private void resizeSettings() {
        Window window=settingsWindow.getWindow();
        window.setBackgroundDrawable(new ColorDrawable(android.graphics.Color.TRANSPARENT));
        int width=Math.min(dp(562),getResources().getDisplayMetrics().widthPixels-dp(24));
        window.setLayout(width,-2);
    }

    private void updateSettingsStatus() {
        if (settingsPanel!=null)
            settingsPanel.update(installed,latestRelease,updateChecking,updateChecked,updateFailed,installing,installStatus);
    }

    private void mapMenu() {
        String[] labels={t("Схема","Diagram"),t("Без карты","Lines only")};
        int choice=state.mode==Workspace.LINES ? 1 : 0;
        dialog().setTitle(t("Режим карты","Map mode")).setSingleChoiceItems(labels,choice,(d,i) -> {
            d.dismiss();
            int mode=i==1 ? Workspace.LINES : Workspace.DIAGRAM;
            settings.edit().putInt("map",mode).apply(); state.mode(mode);
            if (raceScreen!=null) raceScreen.mode(mode);
            updateMapMode();
        }).show();
    }

    private void updateMapMode() {
        int mode=state.mode;
        mapChoice.setText(mode==Workspace.LINES ? t("Без карты ▾","Lines only ▾") :
            t("Схема ▾","Diagram ▾"));
        String hint=selectionMode ? t("Проведи от начала до конца участка","Drag from the start to the end of a section") :
            t("Палец — сдвиг. Два пальца — масштаб и поворот.","Drag to pan. Pinch or twist with two fingers.");
        if (mode==Workspace.DIAGRAM && state.data!=null && state.data.maps.diagram.left!=null) hint += " · iRacing";
        else if (state.data!=null && state.data.maps.closureError/state.data.length>.05) hint += t("\nФорма трассы приблизительная.","\nTrack shape is approximate.");
        mapNote.setText(hint);
    }

    private void telemetryMenu() {
        if (busy) return;
        List<String> labels=new ArrayList<>();
        List<Runnable> actions=new ArrayList<>();
        for (int i=0;i<laps.length;i++) {
            int slot=i;
            Lap lap=laps[i];
            if (lap==null || lap.optimal || !lap.hasAuxiliaryTelemetry()) continue;
            String letter=i==0 ? "A" : "B";
            String format=lap.rally() ? "NGP" : "IBT";
            String suffix=hasReference() ? " · "+letter : "";
            labels.add(t("Открыть ","Open ")+format+suffix);
            actions.add(() -> pick(slot==0?IBT_A:IBT_B));
            if (lap.hasTelemetry()) {
                labels.add(t("Убрать ","Remove ")+format+suffix);
                actions.add(() -> { lap.ibt=null; lap.ngp=null; build(); });
            }
        }
        if (actions.isEmpty()) {
            dialog().setTitle("IBT").setMessage(t("Сначала открой записанный круг BLAP.","Open a recorded BLAP lap first."))
                .setPositiveButton(android.R.string.ok,null).show();
            return;
        }
        dialog().setTitle(t("Записи телеметрии","Telemetry recordings")).setItems(labels.toArray(new String[0]),(d,i) -> actions.get(i).run()).show();
    }

    private void pick(int request) {
        if (busy) return;
        Intent intent=new Intent(Intent.ACTION_OPEN_DOCUMENT);
        intent.addCategory(Intent.CATEGORY_OPENABLE); intent.setType("*/*");
        if (request==LAPS) intent.putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true);
        try { startActivityForResult(intent,request); }
        catch (android.content.ActivityNotFoundException unavailable) {
            Toast.makeText(this,t("На устройстве нет системного выбора файлов.","No system document picker is installed."),Toast.LENGTH_LONG).show();
        }
    }

    @Override protected void onActivityResult(int request,int resultCode,Intent data) {
        super.onActivityResult(request,resultCode,data);
        if (request==ALLOW_UPDATE) {
            ReleaseCheck update=waitingForPermission;
            waitingForPermission=null;
            if (update!=null && getPackageManager().canRequestPackageInstalls()) downloadUpdate(update);
            else finishUpdate(t("Установка не разрешена.","Installation permission was not granted."));
            return;
        }
        if (resultCode!=RESULT_OK || data==null || busy || request<LAPS || request>IBT_B) return;
        List<Uri> files=new ArrayList<>();
        ClipData clip=data.getClipData();
        if (clip!=null) {
            for (int i=0;i<clip.getItemCount();i++) {
                Uri uri=clip.getItemAt(i).getUri();
                if (uri!=null) files.add(uri);
            }
        } else if (data.getData()!=null) files.add(data.getData());
        int maximum=request==LAPS ? 2 : 1;
        if (files.isEmpty() || files.size()>maximum) {
            Toast.makeText(this,maximum==2 ? t("Выбери один или два файла круга.",
                    "Select one or two lap files.") : t("Выбери один файл.","Select one file."),
                    Toast.LENGTH_LONG).show();
            return;
        }
        if (request==IBT_A || request==IBT_B) {
            Lap target=laps[request-IBT_A];
            if (target!=null && target.rally())
                submit(() -> readNgp(files.get(0),target),result -> { target.ngp=(NgpTelemetry)result; build(); });
            else if (target!=null)
                submit(() -> readIbt(files.get(0),target),result -> { target.ibt=(IbtLap)result; build(); });
            return;
        }
        Lap a=laps[0],b=laps[1];
        submit(() -> {
            Lap first=readLap(files.get(0));
            if (request==LAPS) return prepare(first,files.size()==2 ? readLap(files.get(1)) : null);
            return request==FILE_A ? prepare(first,b) : prepare(a,first);
        },result -> apply((Prepared)result));
    }

    private String name(Uri uri) {
        try (Cursor result=getContentResolver().query(uri,new String[]{OpenableColumns.DISPLAY_NAME},null,null,null)) {
            if (result!=null && result.moveToFirst() && !result.isNull(0)) return result.getString(0);
        }
        return t("Файл круга","Lap file");
    }

    private InputStream input(Uri uri) throws IOException {
        InputStream opened=getContentResolver().openInputStream(uri);
        if (opened==null) throw new Problem("Couldn't open the file.","Не удалось открыть файл.");
        return opened;
    }

    private Lap readLap(Uri uri) throws IOException {
        try (InputStream stream=input(uri)) { return Lap.read(stream,name(uri)); }
    }

    private NgpTelemetry readNgp(Uri uri,Lap target) throws IOException {
        try (BufferedReader reader=new BufferedReader(new InputStreamReader(input(uri),StandardCharsets.UTF_8),65536)) {
            return NgpTelemetry.read(reader,name(uri),target);
        }
    }

    private IbtLap readIbt(Uri uri,Lap target) throws IOException {
        File copy=File.createTempFile("telemetry-",".ibt",getCacheDir());
        try {
            try (InputStream in=input(uri); FileOutputStream out=new FileOutputStream(copy)) {
                byte[] block=new byte[65536];
                int length;
                while ((length=in.read(block))!=-1) out.write(block,0,length);
            }
            return IbtLap.read(copy,name(uri),target);
        } finally {
            if (!copy.delete()) android.util.Log.w("LapDance","Could not remove cached telemetry");
        }
    }

    private static final class Prepared {
        final Lap a,b;
        final Comparison comparison;
        Prepared(Lap a,Lap b,Comparison c) { this.a=a; this.b=b; comparison=c; }
    }
    private Prepared prepare(Lap a,Lap b) throws IOException {
        if (a==null) { a=b; b=null; }
        return new Prepared(a,b,a!=null ? new Comparison(a,b,navarra,() -> getAssets().open("iracing-maps.zip")) : null);
    }
    private void apply(Prepared ready) {
        if (raceScreen!=null) raceScreen.pause();
        raceOpen=faqOpen=liveOpen=false; replay=null; raceScreen=null;
        laps[0]=ready.a; laps[1]=ready.b; state.load(ready.comparison); build();
    }

    private interface Job { Object run() throws IOException; }
    private interface Completed { void run(Object result); }
    private void submit(Job job,Completed completed) {
        if (busy) return;
        busy=true; progress.setVisibility(View.VISIBLE);
        worker.execute(() -> {
            try {
                Object result=job.run();
                runOnUiThread(() -> { if (!isDestroyed()) { done(); completed.run(result); } });
            } catch (IOException | SecurityException failure) {
                runOnUiThread(() -> {
                    if (isDestroyed()) return;
                    done();
                    String message;
                    if (failure instanceof Problem) {
                        Problem issue=(Problem)failure;
                        message=t(issue.russian,issue.english);
                    } else message=t("Не удалось прочитать выбранный файл.","Couldn't read the selected file.");
                    dialog().setTitle(t("Ошибка загрузки","Import error")).setMessage(message).setPositiveButton(android.R.string.ok,null).show();
                });
            }
        });
    }
    private void done() { busy=false; progress.setVisibility(View.GONE); getWindow().getDecorView().post(this::offerUpdate); }

    @Override public boolean dispatchKeyEvent(KeyEvent event) {
        if (raceOpen && raceScreen!=null && settingsWindow==null && raceScreen.handlePlaybackKey(event)) return true;
        return super.dispatchKeyEvent(event);
    }

    @Override public boolean onKeyDown(int code,KeyEvent event) {
        if (raceOpen || faqOpen || liveOpen) {
            if (code==KeyEvent.KEYCODE_ESCAPE) { closeRace(); return true; }
            return super.onKeyDown(code,event);
        }
        if (state.data!=null) {
            if (code==KeyEvent.KEYCODE_ESCAPE) {
                if (state.selecting) state.cancelPreview();
                else if (state.pinned) state.togglePin();
                return true;
            }
            if (code==KeyEvent.KEYCODE_F) { full(); return true; }
            if (code==KeyEvent.KEYCODE_DPAD_LEFT || code==KeyEvent.KEYCODE_DPAD_RIGHT) {
                double step=event.isShiftPressed()?20:2;
                double d=state.cursor+(code==KeyEvent.KEYCODE_DPAD_LEFT?-step:step);
                if (d<state.start || d>state.end) state.window(state.start+d-state.cursor,state.end+d-state.cursor,false);
                state.point(d,true); return true;
            }
        }
        return super.onKeyDown(code,event);
    }

    @Override public void onBackPressed() {
        if (raceOpen || faqOpen || liveOpen) closeRace();
        else super.onBackPressed();
    }

    @Override protected void onPause() {
        resumed=false;
        if (raceOpen && raceScreen!=null) raceScreen.pause();
        super.onPause();
    }

    @Override protected void onDestroy() {
        if (settingsWindow!=null) { settingsWindow.setOnDismissListener(null); settingsWindow.dismiss(); settingsWindow=null; }
        liveConnection.close();
        installer.unregisterSessionCallback(installCallback);
        worker.shutdownNow(); super.onDestroy();
    }
}
