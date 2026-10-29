package com.gathin.diskdoktor;

import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

final class Fmt {
    private static final Locale TR = new Locale("tr", "TR");

    private Fmt() {}

    static String size(long bytes) {
        if (bytes < 1024) return bytes + " B";
        String[] units = {"KB", "MB", "GB", "TB"};
        double v = bytes;
        int i = -1;
        do {
            v /= 1024;
            i++;
        } while (v >= 1024 && i < units.length - 1);
        String pattern = v >= 100 ? "%.0f" : v >= 10 ? "%.1f" : "%.2f";
        return String.format(TR, pattern, v) + " " + units[i];
    }

    static String date(long ms) {
        return new SimpleDateFormat("dd.MM.yyyy", TR).format(new Date(ms));
    }

    static String stamp(long ms) {
        return new SimpleDateFormat("yyyyMMdd_HHmm", TR).format(new Date(ms));
    }

    static String dateTime(long ms) {
        return new SimpleDateFormat("dd.MM.yyyy HH:mm", TR).format(new Date(ms));
    }

    static String ago(long ms) {
        long days = (System.currentTimeMillis() - ms) / 86_400_000L;
        if (days <= 0) return "bugün";
        if (days < 30) return days + " gün önce";
        if (days < 365) return (days / 30) + " ay önce";
        return (days / 365) + " yıl önce";
    }
}
