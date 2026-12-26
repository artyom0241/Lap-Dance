package io.github.artyom0241.lapdance;

import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

final class SettingsPanel extends ScrollView {
    interface Choice { void apply(boolean english,boolean light,int palette); }

    private final Colors colors;
    private final boolean english;
    private final TextView status,check,download;

    SettingsPanel(Context context,Colors colors,boolean english,int selected,Choice choice,Runnable close,
                  Runnable checkUpdate,Runnable downloadUpdate) {
        super(context);
        this.colors=colors; this.english=english;
        setBackground(shape(colors.background,20,colors.border));
        setVerticalScrollBarEnabled(false);
        LinearLayout main=box(false); main.setPadding(dp(12),dp(10),dp(12),dp(12));
        addView(main,new ScrollView.LayoutParams(-1,-2));

        LinearLayout header=box(true);
        header.addView(text(t("Настройки","Settings"),22,colors.ink,true),new LinearLayout.LayoutParams(0,-2,1));
        header.addView(action(t("Готово","Done"),false,close),new LinearLayout.LayoutParams(-2,-2));
        add(main,header,0);

        LinearLayout columns=box(true);
        columns.setGravity(Gravity.TOP);
        LinearLayout theme=card(), palette=card();
        columns.addView(theme,new LinearLayout.LayoutParams(0,-1,4));
        LinearLayout.LayoutParams right=new LinearLayout.LayoutParams(0,-1,6); right.leftMargin=dp(7);
        columns.addView(palette,right);
        add(main,columns,9);

        add(theme,text(t("Тема","Theme"),14,colors.ink,true),0);
        add(theme,action(t("Тёмная","Dark"),!colors.light,() -> choice.apply(english,false,-1)),6);
        add(theme,action(t("Светлая","Light"),colors.light,() -> choice.apply(english,true,-1)),4);
        add(theme,text(t("Язык","Language"),14,colors.ink,true),10);
        add(theme,action("Русский",!english,() -> choice.apply(false,colors.light,-1)),6);
        add(theme,action("English",english,() -> choice.apply(true,colors.light,-1)),4);

        add(palette,text(colors.light ? t("Светлая палитра","Light palette") : t("Тёмная палитра","Dark palette"),14,colors.ink,true),0);
        Colors[] palettes=colors.light ? Colors.LIGHT : Colors.DARK;
        for (int i=0;i<palettes.length;i++) {
            final int index=i;
            Colors option=palettes[i];
            LinearLayout row=box(true), sample=box(true);
            sample.setBackground(shape(option.background,5,colors.border));
            sample.setClipToOutline(true);
            View shade=new View(context); shade.setBackgroundColor(option.accent);
            sample.setGravity(Gravity.END); sample.addView(shade,new LinearLayout.LayoutParams(dp(8),-1));
            row.addView(sample,new LinearLayout.LayoutParams(dp(19),dp(17)));
            TextView name=action(english ? option.en : option.ru,i==selected,() -> choice.apply(english,colors.light,index));
            LinearLayout.LayoutParams space=new LinearLayout.LayoutParams(0,-2,1); space.leftMargin=dp(5);
            row.addView(name,space);
            add(palette,row,4);
        }

        LinearLayout updates=card();
        add(updates,text(t("Обновления","Updates"),15,colors.ink,true),0);
        status=text("",12,colors.muted,false); add(updates,status,5);
        LinearLayout actions=box(true);
        check=action(t("Проверить","Check for updates"),false,checkUpdate); Glyph.REFRESH.attach(check);
        download=action(t("Обновить","Update"),true,downloadUpdate); Glyph.DOWNLOAD.attach(download);
        actions.addView(check,new LinearLayout.LayoutParams(0,-2,1));
        LinearLayout.LayoutParams button=new LinearLayout.LayoutParams(0,-2,1); button.leftMargin=dp(5);
        actions.addView(download,button);
        add(updates,actions,8); add(main,updates,8);
    }

    void update(String installed,ReleaseCheck available,boolean checking,boolean checked,boolean failed,
                boolean installing,String installStatus) {
        status.setText(installStatus!=null ? installStatus : checking ? t("Проверяем GitHub…","Checking GitHub…") :
            failed ? t("Проверка не удалась","Couldn't check for updates") :
            available!=null ? t("Доступна версия ","Available: ")+available.version :
            checked ? t("Установлена актуальная версия","You're up to date") : "Lap Dance "+installed);
        check.setEnabled(!checking && !installing); check.setAlpha(check.isEnabled() ? 1 : .55f);
        download.setEnabled(!checking && !installing && available!=null);
        download.setAlpha(download.isEnabled() ? 1 : .48f);
    }

    private LinearLayout box(boolean horizontal) {
        LinearLayout v=new LinearLayout(getContext());
        v.setOrientation(horizontal ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        if (horizontal) v.setGravity(Gravity.CENTER_VERTICAL);
        return v;
    }

    private LinearLayout card() {
        LinearLayout v=box(false);
        v.setBackground(shape(colors.surface,13,colors.border));
        v.setPadding(dp(8),dp(8),dp(8),dp(8));
        return v;
    }

    private GradientDrawable shape(int fill,int radius,int stroke) {
        GradientDrawable d=new GradientDrawable();
        d.setColor(fill); d.setCornerRadius(dp(radius));
        if (stroke!=0) d.setStroke(dp(1),stroke);
        return d;
    }

    private TextView text(String value,int size,int color,boolean bold) {
        TextView view=new TextView(getContext());
        view.setText(value); view.setTextSize(size); view.setTextColor(color);
        if (bold) view.setTypeface(Typeface.DEFAULT_BOLD);
        return view;
    }

    private TextView action(String value,boolean active,Runnable task) {
        int ink=active ? colors.accentInk : colors.ink;
        TextView view=text(value,12,ink,true);
        view.setGravity(Gravity.CENTER);
        view.setMinHeight(dp(44)); view.setPadding(dp(7),dp(3),dp(7),dp(3));
        view.setBackground(new RippleDrawable(ColorStateList.valueOf(Colors.alpha(ink,45)),
            shape(active ? colors.accent : colors.raised,22,0),shape(0xffffffff,22,0)));
        view.setFocusable(true); view.setOnClickListener(v -> task.run());
        return view;
    }

    private void add(LinearLayout parent,View view,int margin) {
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-1,-2);
        p.topMargin=dp(margin); parent.addView(view,p);
    }

    private int dp(float n) { return Math.round(n*getResources().getDisplayMetrics().density); }
    private String t(String ru,String en) { return english ? en : ru; }
}
