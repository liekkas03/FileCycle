using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FileCycle.Core;

public static class Paths
{
    public static string Key(string path) => path.ToUpperInvariant();
    public static bool Under(string path, string root) => path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + "\\", StringComparison.OrdinalIgnoreCase);

    static readonly string[] Forbidden = new[]{
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
    }.Where(x => x.Length > 0).ToArray();

    public static string Local(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length <= 3 || path[1] != ':' || path[2] != '\\' ||
           path[3..].Contains(':') || path.Contains('/') || Path.GetFullPath(path) != path ||
           path.Split('\\').Any(p => p.EndsWith(' ') || p.EndsWith('.') || p.StartsWith('$') ||
           p.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"Unsafe path / 不支持的路径 {path}");
        if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Local disk only / 仅支持本地磁盘");
        return path;
    }
    public static string Watch(string path, Store store)
    {
        path = Local(Path.TrimEndingDirectorySeparator(path));
        if (Forbidden.Any(p => Under(path, p)) ||
            new[]{store.Home,store.Archive}.Any(p => Under(path, p) || Under(p, path)))
            throw new IOException($"Protected folder / 受保护的目录 {path}");
        Check(path);
        if (!Directory.Exists(path)) throw new IOException("Select a folder / 请选择文件夹");
        var canonical = new StringBuilder(32768);
        var length = GetLongPathNameW(@"\\?\" + path, canonical, canonical.Capacity);
        if (length==0 || length>=canonical.Capacity ||
            !string.Equals(canonical.ToString(),@"\\?\" + path,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use the full folder name / 请使用完整目录名");
        return path;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint GetLongPathNameW(string path,StringBuilder result,int capacity);
    public static bool Skip(string path, Store store) => Forbidden.Any(p => Under(path, p)) ||
        Under(path, store.Home) || Under(path, store.Archive) || Path.GetFileName(path).StartsWith('$') ||
        Path.GetFileName(path).Equals("System Volume Information", StringComparison.OrdinalIgnoreCase);
    public static void Check(string path, bool create = false)
    {
        Local(path);
        string current = path[..3];
        foreach (string part in path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (create && !Directory.Exists(current)) Directory.CreateDirectory(current);
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException("Link or offline / 链接或离线文件 " + current);
        }
    }
    public static void Make(string path) => Check(path, true);
    public static void Destination(string path, Store store)
    {
        Local(path);
        if (Forbidden.Any(p => Under(path, p)) || Under(path, store.Home) &&
           !Under(path, store.Bin) && !Under(path, Path.Combine(store.Home, "Archive")))
            throw new IOException("Protected destination / 目标目录受保护");
        Make(path);
    }
    public static string Suggested(bool downloads)
    {
        var id = new Guid(downloads ? "374DE290-123F-4565-9164-39C4925E467B" : "B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref id, 0, 0, out var p));
        try { return Marshal.PtrToStringUni(p)!; } finally { Marshal.FreeCoTaskMem(p); }
    }
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);
}

public static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    struct Info
    {
        public uint Attr;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Access, Write;
        public uint Volume, High, Low, Links, FileHi, FileLo;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Basic { public long Created, Access, Write, Change; public uint Attributes; }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info info);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int type, out Basic info, uint length);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h, int type, byte[] info, uint length);
    static void Ensure(bool ok)
    {
        if (!ok) throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }
    public static FileStream Open(string path, bool move = false)
    {
        var h = CreateFileW(@"\\?\" + path, move ? 0x80010000u : 0x80000000u, move ? 0u : 1u, 0, 3, 0x00200000, 0);
        Ensure(!h.IsInvalid);
        return new FileStream(h, FileAccess.Read, 65536, false);
    }
    public static Stamp Read(FileStream file, bool changing = false)
    {
        var h = file.SafeFileHandle;
        Ensure(GetFileInformationByHandle(h, out var i));
        Ensure(GetFileInformationByHandleEx(h, 0, out var b, (uint)Marshal.SizeOf<Basic>()));
        var a = (FileAttributes)b.Attributes;
        if ((a & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System | FileAttributes.Directory)) != 0 ||
            changing && (a & (FileAttributes.ReadOnly | FileAttributes.Encrypted)) != 0)
            throw new IOException("Protected, read-only or linked / 文件受保护、只读或为链接");
        return new($"{i.Volume:X8}-{i.FileHi:X8}{i.FileLo:X8}", ((long)i.High << 32) | i.Low, DateTime.FromFileTimeUtc(b.Write), b.Change, i.Links, DateTime.FromFileTimeUtc(b.Created));
    }
    public static void Expect(FileStream stream, Stamp mark, bool changing = false)
    {
        if (Read(stream, changing) != mark) throw new IOException("File changed, refresh first / 文件已变化，请刷新");
    }
    // FILE_RENAME_INFO on x64, ReplaceIfExists=FALSE. Rename and disposition target the verified handle.
    internal static void Rename(FileStream stream, string target)
    {
        var bytes = Encoding.Unicode.GetBytes(target);
        var buffer = new byte[24 + bytes.Length];
        BitConverter.GetBytes(bytes.Length).CopyTo(buffer, 16);
        bytes.CopyTo(buffer, 20);
        Ensure(SetFileInformationByHandle(stream.SafeFileHandle, 3, buffer, (uint)buffer.Length));
    }
    internal static void RemoveVerifiedSource(FileStream stream) =>
        Ensure(SetFileInformationByHandle(stream.SafeFileHandle, 4, [1, 0, 0, 0], 4));
    public static string Digest(FileStream stream, Job job)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(262144);
        try
        {
            int n;
            while ((n = stream.Read(buffer)) > 0) { job.Check(); hash.AppendData(buffer, 0, n); }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }
}
