package io.github.artyom0241.lapdance;

import java.text.DecimalFormat;
import java.text.DecimalFormatSymbols;
import java.util.Locale;

final class Numbers {
    private final Locale locale;
    private final DecimalFormat[] formats = new DecimalFormat[4];

    Numbers(boolean english) {
        locale = english ? Locale.US : Locale.forLanguageTag("ru-RU");
        DecimalFormatSymbols symbols = DecimalFormatSymbols.getInstance(locale);
        String[] patterns = {"0","0.0","0.00","0.000"};
        for (int i = 0; i < patterns.length; i++) formats[i] = new DecimalFormat(patterns[i],symbols);
    }

    String value(double value,int precision) {
        if (!Double.isFinite(value)) return "—";
        return formats[precision].format(Math.abs(value)<.5*Math.pow(10,-precision) ? 0 : value);
    }

    String signed(double value,int precision) {
        if (!Double.isFinite(value)) return "—";
        if (Math.abs(value) < .5*Math.pow(10,-precision)) return value(0,precision);
        return (value > 0 ? "+" : "−") + value(Math.abs(value),precision);
    }

    String gear(double value) {
        return value==Integer.MIN_VALUE ? "—" : value==-1 ? "R" : value==0 ? "N" : value(value,0);
    }

    String lap(double seconds) {
        if (!Double.isFinite(seconds)) return "—";
        long ms = Math.round(seconds*1000);
        return String.format(locale,"%d:%02d%c%03d",ms/60000,(ms/1000)%60,formats[1].getDecimalFormatSymbols().getDecimalSeparator(),ms%1000);
    }
}
