using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiskDoktor.Scanning;

/// <summary>Keeps the last scan of each drive on disk so the window opens with results instead of an empty screen.</summary>
public static class ScanStore
{
    static readonly string Folder = Path.Combine(FsUtil.LocalAppData, "DiskDoktor");
    /// <summary>Single-file store of earlier versions; moved to its drive's file on first use.</summary>
    static readonly string OldFile = Path.Combine(Folder, "son-tarama.json");
    static readonly object Gate = new();

    static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        MaxDepth = 256,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    static string FileFor(string root) =>
        Path.Combine(Folder, $"son-tarama-{new string(root.Where(char.IsLetterOrDigit).ToArray())}.json");

    static string RootOf(string file)
    {
        var key = Path.GetFileNameWithoutExtension(file)["son-tarama-".Length..];
        return key.Length == 1 ? key + @":\" : null;
    }

    public static void Save(ScanResult result)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var file = FileFor(result.Root);
                // Write next to the target and swap, so a crash never leaves a half-written file.
                var tmp = file + ".tmp";
                using (var fs = File.Create(tmp))
                    JsonSerializer.Serialize(fs, result, Options);
                File.Move(tmp, file, overwrite: true);
            }
        }
        catch { /* a missing cache only means the next start shows an empty window */ }
    }

    public static ScanResult Load(string root)
    {
        try
        {
            lock (Gate)
            {
                Migrate();
                var file = FileFor(root);
                if (!File.Exists(file)) return null;
                using var fs = File.OpenRead(file);
                var r = JsonSerializer.Deserialize<ScanResult>(fs, Options);
                return r?.Version == ScanResult.CurrentVersion && r.Tree != null ? r : null;
            }
        }
        catch { return null; }
    }

    /// <summary>Drives that have a saved scan, most recently saved first.</summary>
    public static List<string> SavedRoots()
    {
        try
        {
            lock (Gate)
            {
                Migrate();
                if (!Directory.Exists(Folder)) return new();
                return new DirectoryInfo(Folder).GetFiles("son-tarama-*.json")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Select(f => RootOf(f.FullName)).Where(r => r != null).ToList();
            }
        }
        catch { return new(); }
    }

    static void Migrate()
    {
        if (!File.Exists(OldFile)) return;
        try
        {
            string root;
            using (var fs = File.OpenRead(OldFile))
                root = JsonSerializer.Deserialize<ScanResult>(fs, Options)?.Root;
            var target = string.IsNullOrEmpty(root) ? null : FileFor(root);
            if (target != null && !File.Exists(target)) File.Move(OldFile, target);
            else File.Delete(OldFile);
        }
        catch { }
    }
}
