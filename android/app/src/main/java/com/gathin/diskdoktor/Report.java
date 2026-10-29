package com.gathin.diskdoktor;

import android.os.Environment;
import android.text.TextUtils;

import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.util.Map;

/** Writes a self-contained HTML report to Download/Disk Doktor. */
final class Report {
    private Report() {}

    static File write(ScanResult r) throws Exception {
        File dir = new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "Disk Doktor");
        if (!dir.isDirectory() && !dir.mkdirs()) throw new Exception("Klasör oluşturulamadı: " + dir);
        File out = new File(dir, "telefon_rapor_" + Fmt.stamp(r.time) + ".html");
        try (Writer w = new OutputStreamWriter(new FileOutputStream(out), StandardCharsets.UTF_8)) {
            w.write(build(r));
        }
        return out;
    }

    private static String h(String s) {
        return TextUtils.htmlEncode(s == null ? "" : s);
    }

    private static String build(ScanResult r) {
        StringBuilder sb = new StringBuilder();
        sb.append("<!doctype html><html lang=tr><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'>")
          .append("<title>Disk Doktor – Telefon Raporu</title><style>")
          .append(":root{--bg:#f6f7f9;--card:#fff;--ink:#0f172a;--mut:#64748b;--line:#e2e8f0;--acc:#2563eb}")
          .append("@media (prefers-color-scheme:dark){:root{--bg:#0b1120;--card:#111827;--ink:#e5e7eb;--mut:#94a3b8;--line:#1f2937;--acc:#60a5fa}}")
          .append("body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.5 system-ui,sans-serif}main{max-width:900px;margin:0 auto;padding:20px 16px}")
          .append("h1{font-size:22px;margin:0}h2{font-size:16px;margin:24px 0 8px}.mut{color:var(--mut)}")
          .append(".card{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:12px 14px;margin:8px 0}")
          .append(".bar{height:8px;background:var(--line);border-radius:4px;overflow:hidden;margin:8px 0}.bar>i{display:block;height:100%;background:var(--acc)}")
          .append("table{width:100%;border-collapse:collapse;background:var(--card);border:1px solid var(--line);border-radius:12px;overflow:hidden}")
          .append("td,th{padding:6px 10px;border-bottom:1px solid var(--line);text-align:left;vertical-align:top}th{font-size:12px;color:var(--mut)}")
          .append("td.n{text-align:right;white-space:nowrap}td.p{font-size:12px;color:var(--mut);word-break:break-all}</style></head><body><main>");

        long used = r.totalBytes - r.freeBytes;
        sb.append("<h1>Disk Doktor – Telefon Raporu</h1><div class=mut>").append(Fmt.dateTime(r.time))
          .append(" • ").append(r.scannedFiles).append(" dosya tarandı</div>");
        sb.append("<div class=card><b>Dahili depolama</b><div class=bar><i style='width:")
          .append(r.totalBytes == 0 ? 0 : used * 100 / r.totalBytes).append("%'></i></div><div class=mut>")
          .append(Fmt.size(r.freeBytes)).append(" boş • ").append(Fmt.size(used)).append(" / ").append(Fmt.size(r.totalBytes)).append(" dolu</div></div>");

        sb.append("<h2>Ne yer kaplıyor?</h2><table>");
        for (Map.Entry<String, Long> e : r.categories.entrySet())
            sb.append("<tr><td>").append(h(e.getKey())).append("</td><td class=n>").append(Fmt.size(e.getValue())).append("</td></tr>");
        sb.append("</table>");

        for (ScanResult.Group g : r.groups) {
            if (g.items.isEmpty()) continue;
            sb.append("<h2>").append(h(g.title)).append(" <span class=mut>— ").append(g.items.size()).append(" öğe, ")
              .append(Fmt.size(g.total())).append("</span></h2><table>");
            int n = 0;
            for (ScanResult.FileItem i : g.items) {
                if (++n > 50) {
                    sb.append("<tr><td colspan=2 class=mut>… ve ").append(g.items.size() - 50).append(" öğe daha</td></tr>");
                    break;
                }
                sb.append("<tr><td>").append(h(i.title)).append("<div class=p>").append(h(i.subtitle)).append("</div></td><td class=n>")
                  .append(Fmt.size(i.size)).append("</td></tr>");
            }
            sb.append("</table>");
        }
        sb.append("<p class=mut>Bu rapor yalnızca bilgi içindir; temizlik Disk Doktor uygulamasından yapılır.</p></main></body></html>");
        return sb.toString();
    }
}
