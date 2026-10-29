using System.Net;
using System.Text;

namespace DiskDoktor;

// Self-contained HTML report of a scan, readable on any device.
public static class ReportWriter
{
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Disk Doktor Raporları");

    public static string Write(ScanResult r, string path = null)
    {
        path ??= Path.Combine(DefaultFolder, $"rapor_{r.Time:yyyyMMdd_HHmm}.html");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, Build(r), new UTF8Encoding(false));
        return path;
    }

    static string H(string s) => WebUtility.HtmlEncode(s ?? "");

    static string Build(ScanResult r)
    {
        var sb = new StringBuilder();
        sb.Append("""
<!doctype html><html lang="tr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Disk Doktor Raporu</title><style>
:root{--bg:#f6f7f9;--card:#fff;--ink:#0f172a;--mut:#64748b;--line:#e2e8f0;--acc:#2563eb}
@media (prefers-color-scheme:dark){:root{--bg:#0b1120;--card:#111827;--ink:#e5e7eb;--mut:#94a3b8;--line:#1f2937;--acc:#60a5fa}}
body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.5 "Segoe UI",system-ui,sans-serif}
main{max-width:1100px;margin:0 auto;padding:24px 16px}
h1{font-size:24px;margin:0 0 4px}h2{font-size:17px;margin:28px 0 10px}
.mut{color:var(--mut)}.card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:14px 16px;margin:8px 0}
.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:10px}
.big{font-size:22px;font-weight:600}.bar{height:8px;background:var(--line);border-radius:4px;overflow:hidden;margin:8px 0 4px}
.bar>i{display:block;height:100%;background:var(--acc)}
table{width:100%;border-collapse:collapse;background:var(--card);border:1px solid var(--line);border-radius:10px;overflow:hidden}
th,td{text-align:left;padding:7px 10px;border-bottom:1px solid var(--line);vertical-align:top}
th{font-size:12px;color:var(--mut);font-weight:600}td.n{text-align:right;white-space:nowrap;font-variant-numeric:tabular-nums}
td.p{color:var(--mut);font-size:12px;word-break:break-all}.tag{font-size:11px;padding:1px 7px;border-radius:9px;color:#fff;white-space:nowrap}
.wrap{overflow-x:auto}
</style></head><body><main>
""");
        sb.Append($"<h1>Disk Doktor Raporu</h1><div class=mut>{r.Time:dd.MM.yyyy HH:mm} • Taranan: {H(r.Root)} • Süre: {r.Duration:mm\\:ss}</div>");

        sb.Append("<h2>Sürücüler</h2><div class=grid>");
        foreach (var d in r.Drives)
            sb.Append($"<div class=card><b>{H(d.Title)}</b><div class=bar><i style=\"width:{d.UsedPercent:0}%;background:{d.BarColor}\"></i></div><div class=mut>{H(d.Detail)}</div></div>");
        sb.Append("</div>");

        if (r.PreviousFree is long prev && r.PreviousTime is DateTime pt)
        {
            var drive = r.Drives.FirstOrDefault(d => r.Root.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));
            if (drive != null)
            {
                long diff = drive.Free - prev;
                sb.Append($"<div class=card>Önceki tarama ({pt:dd.MM.yyyy HH:mm}) sonrası boş alan değişimi: <b>{(diff >= 0 ? "+" : "−")}{Fmt.Size(Math.Abs(diff))}</b></div>");
            }
        }

        if (r.Tips.Count > 0)
        {
            sb.Append("<h2>Öneriler</h2>");
            foreach (var t in r.Tips) sb.Append($"<div class=card><b>{H(t.Title)}</b><div class=mut>{H(t.Text)}</div></div>");
        }

        sb.Append("<h2>En büyük klasörler</h2><div class=wrap><table><tr><th>Klasör</th><th>Boyut</th><th>Pay</th></tr>");
        foreach (var n in TopFolders(r.Tree, 25))
            sb.Append($"<tr><td class=p>{H(n.FullPath)}</td><td class=n>{n.SizeText}</td><td class=n>{n.PercentText}</td></tr>");
        sb.Append("</table></div>");

        sb.Append("<h2>Uygulamalar ve oyunlar</h2><div class=wrap><table><tr><th>Ad</th><th>Kaynak</th><th>Boyut</th><th>Kurulum</th><th>Son kullanım</th></tr>");
        foreach (var a in r.Apps.Where(a => a.Size > 0).Take(40))
            sb.Append($"<tr><td>{H(a.Name)}</td><td>{H(a.Source)}</td><td class=n>{a.SizeText}</td><td>{H(a.InstallDate)}</td><td>{H(a.LastUsed)}</td></tr>");
        sb.Append("</table></div>");

        foreach (var g in r.Items.GroupBy(i => i.Category))
        {
            var list = g.OrderByDescending(i => i.Size).ToList();
            sb.Append($"<h2>{H(g.Key)} <span class=mut>— {list.Count} öğe, {Fmt.Size(list.Sum(i => i.Size))}</span></h2>");
            sb.Append("<div class=wrap><table><tr><th>Öğe</th><th>Boyut</th><th>Durum</th><th>Açıklama / Konum</th></tr>");
            foreach (var i in list.Take(60))
                sb.Append($"<tr><td>{H(i.Title)}</td><td class=n>{i.SizeText}</td><td><span class=tag style=\"background:{i.SafetyColor}\">{i.SafetyText}</span></td>" +
                          $"<td>{H(i.Description)}<div class=p>{H(string.Join(" • ", i.Paths.Take(3)))}</div></td></tr>");
            if (list.Count > 60) sb.Append($"<tr><td colspan=4 class=mut>… ve {list.Count - 60} öğe daha</td></tr>");
            sb.Append("</table></div>");
        }

        sb.Append("<p class=mut style=\"margin-top:32px\">Bu rapor yalnızca bilgi içindir; temizlik Disk Doktor uygulamasından yapılır.</p></main></body></html>");
        return sb.ToString();
    }

    public static IEnumerable<DirNode> TopFolders(DirNode root, int count)
    {
        // The biggest folders at depth 1–3, skipping parents that are mostly one child.
        var all = new List<DirNode>();
        void Walk(DirNode n, int depth)
        {
            foreach (var c in n.Children.Where(c => !c.IsFilesBucket))
            {
                if (depth >= 1) all.Add(c);
                if (depth < 3) Walk(c, depth + 1);
            }
        }
        if (root == null) return all;
        Walk(root, 0);
        var chosen = new List<DirNode>();
        foreach (var n in all.OrderByDescending(n => n.Size))
        {
            // Parents come first (they are bigger); a child holding most of its parent replaces it.
            int parent = chosen.FindIndex(c => FsUtil.IsUnder(n.FullPath, c.FullPath) && n.Size > c.Size * 0.85);
            if (parent >= 0) { chosen[parent] = n; continue; }
            if (chosen.Count < count) chosen.Add(n);
        }
        return chosen.OrderByDescending(n => n.Size);
    }
}
