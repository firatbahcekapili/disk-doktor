using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DiskDoktor;

static class Fmt
{
    public static readonly CultureInfo Tr = new("tr-TR");

    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        string[] units = { "KB", "MB", "GB", "TB" };
        double v = bytes;
        int i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00", Tr) + " " + units[i];
    }

    public static string Date(DateTime d) => d.ToString("dd.MM.yyyy", Tr);
}

static class FsUtil
{
    // Cloud placeholders (OneDrive / Drive "online only") report a size but take no disk space.
    public const FileAttributes NotOnDisk = (FileAttributes)0x400000 | FileAttributes.Offline;

    public static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false
    };

    public static readonly EnumerationOptions Flat = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false
    };

    public static readonly string UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static readonly string SystemDrive = System.IO.Path.GetPathRoot(WinDir);

    public static long Size(string path, int minAgeDays = 0, CancellationToken ct = default)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (!Directory.Exists(path)) return 0;
            var cutoff = DateTime.UtcNow.AddDays(-minAgeDays);
            long sum = 0;
            int n = 0;
            foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", Recursive))
            {
                if ((++n & 2047) == 0) ct.ThrowIfCancellationRequested();
                if (minAgeDays > 0 && f.LastWriteTimeUtc > cutoff) continue;
                if ((f.Attributes & NotOnDisk) != 0) continue;
                sum += f.Length;
            }
            return sum;
        }
        catch (OperationCanceledException) { throw; }
        catch { return 0; }
    }

    // Expands %VARS% and '*' wildcards in any path segment, returning only paths that exist.
    public static List<string> Expand(string pattern)
    {
        pattern = Environment.ExpandEnvironmentVariables(pattern);
        if (pattern.Contains('%')) return new();
        if (!pattern.Contains('*'))
            return File.Exists(pattern) || Directory.Exists(pattern) ? new() { pattern } : new();

        var parts = pattern.Split('\\');
        IEnumerable<string> current = new[] { parts[0] + "\\" };
        for (int i = 1; i < parts.Length; i++)
        {
            var seg = parts[i];
            if (seg.Length == 0) continue;
            bool last = i == parts.Length - 1;
            if (seg.Contains('*'))
                current = current.SelectMany(c => Try(() => last
                    ? Directory.EnumerateFileSystemEntries(c, seg)
                    : Directory.EnumerateDirectories(c, seg))).ToList();
            else
                current = current.Select(c => System.IO.Path.Combine(c, seg))
                    .Where(p => last ? File.Exists(p) || Directory.Exists(p) : Directory.Exists(p)).ToList();
        }
        return current.ToList();
    }

    static IEnumerable<string> Try(Func<IEnumerable<string>> f)
    {
        try { return f().ToList(); } catch { return Array.Empty<string>(); }
    }

    static HashSet<string> _protected;

    // Folders that must never be emptied or removed, whatever a rule or scan result says.
    public static bool IsProtected(string path)
    {
        string full;
        try { full = System.IO.Path.GetFullPath(path).TrimEnd('\\'); } catch { return true; }
        if (full.Length <= 3) return true;

        _protected ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            WinDir, UserProfile, LocalAppData,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            System.IO.Path.Combine(UserProfile, "AppData"),
            System.IO.Path.Combine(UserProfile, "AppData", "LocalLow"),
            KnownFolders.Downloads,
            System.IO.Path.GetDirectoryName(UserProfile),
        };
        if (_protected.Contains(full)) return true;

        foreach (var sub in new[] { "System32", "SysWOW64", "WinSxS", "Boot", "Fonts" })
        {
            var p = System.IO.Path.Combine(WinDir, sub);
            if (full.Equals(p, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool IsUnder(string path, string dir) =>
        path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    public static void Reveal(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
        }
        catch { }
    }
}

static class KnownFolders
{
    public static string Downloads
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
                if (k?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string s)
                    return Environment.ExpandEnvironmentVariables(s).TrimEnd('\\');
            }
            catch { }
            return System.IO.Path.Combine(FsUtil.UserProfile, "Downloads");
        }
    }
}

static class Sys
{
    public static bool IsAdmin =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static long PhysicalMemory => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    // Starts a program through the shell so that UAC prompts appear when the target asks for elevation.
    public static void Launch(string file, string args = "", bool elevate = false)
    {
        var psi = new ProcessStartInfo(file, args ?? "") { UseShellExecute = true };
        if (elevate) psi.Verb = "runas";
        Process.Start(psi);
    }

    // Splits a registry UninstallString into executable and arguments.
    public static (string file, string args) SplitCommand(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return (cmd[..(exe + 4)], cmd[(exe + 4)..].Trim());
        int sp = cmd.IndexOf(' ');
        return sp > 0 ? (cmd[..sp], cmd[(sp + 1)..]) : (cmd, "");
    }
}

static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    public const uint FO_DELETE = 3;
    public const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40,
        FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    [StructLayout(LayoutKind.Sequential)]
    public struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);

    public const uint SHERB_NOCONFIRMATION = 1, SHERB_NOPROGRESSUI = 2, SHERB_NOSOUND = 4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

    // FILETIME is two DWORDs, so the native struct is 4-byte packed.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    public static long RecycleBinSize()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
    }
}
