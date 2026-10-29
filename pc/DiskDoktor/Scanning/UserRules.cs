using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiskDoktor.Scanning;

// Extra rules the user writes for programs Disk Doktor does not know:
// %LOCALAPPDATA%\DiskDoktor\kurallar.json, e.g.
// [ { "Title": "Oyun X önbelleği", "Paths": ["%LOCALAPPDATA%\\OyunX\\cache"], "Safety": "Safe" } ]
public static class UserRules
{
    public static readonly string FilePath = Path.Combine(FsUtil.LocalAppData, "DiskDoktor", "kurallar.json");
    const string Category = "Kullanıcı kuralları";

    class Entry
    {
        public string Title { get; set; } = "";
        public string Description { get; set; } = "Kullanıcının eklediği kural.";
        public string Category { get; set; }
        public List<string> Paths { get; set; } = new();
        public Safety Safety { get; set; } = Safety.Caution;
        public CleanAction Action { get; set; } = CleanAction.DeleteContents;
        public bool Admin { get; set; }
        public int MinAgeDays { get; set; }
    }

    internal static IEnumerable<Rule> Load()
    {
        List<Entry> entries;
        try
        {
            if (!File.Exists(FilePath)) return Array.Empty<Rule>();
            entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                Converters = { new JsonStringEnumConverter() },
            }) ?? new();
        }
        catch { return Array.Empty<Rule>(); }

        // Only folder-emptying and recycle actions; a rule file must not be able to run commands.
        return entries
            .Where(e => e.Title.Length > 0 && e.Paths.Count > 0 && e.Action is CleanAction.DeleteContents or CleanAction.DeletePath or CleanAction.RecycleBin or CleanAction.None)
            .Select(e => new Rule(e.Category ?? Category, e.Title, e.Description, e.Safety, e.Paths.ToArray(), e.Action, e.Admin, e.MinAgeDays))
            .ToList();
    }
}
