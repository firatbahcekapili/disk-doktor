using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiskDoktor.Scanning;

/// <summary>Keeps the last scan on disk so the window opens with results instead of an empty screen.</summary>
public static class ScanStore
{
    static readonly string FilePath = Path.Combine(FsUtil.LocalAppData, "DiskDoktor", "son-tarama.json");
    static readonly object Gate = new();

    static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        MaxDepth = 256,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Save(ScanResult result)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                // Write next to the target and swap, so a crash never leaves a half-written file.
                var tmp = FilePath + ".tmp";
                using (var fs = File.Create(tmp))
                    JsonSerializer.Serialize(fs, result, Options);
                File.Move(tmp, FilePath, overwrite: true);
            }
        }
        catch { /* a missing cache only means the next start shows an empty window */ }
    }

    public static ScanResult Load()
    {
        try
        {
            lock (Gate)
            {
                if (!File.Exists(FilePath)) return null;
                using var fs = File.OpenRead(FilePath);
                var r = JsonSerializer.Deserialize<ScanResult>(fs, Options);
                return r?.Version == ScanResult.CurrentVersion && r.Tree != null ? r : null;
            }
        }
        catch { return null; }
    }
}
