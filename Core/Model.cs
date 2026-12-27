using System.Text.Json.Serialization;

namespace FileCycle.Core;

public record Rule(string Name, string Extensions = "", int Days = 7, bool Enabled = false,
    bool Modified = false, string Keyword = "", string Folder = "", long Min = 0, long Max = long.MaxValue, bool AutoArchive = false)
{
    public bool Matches(Entry e) => Enabled && e.Mark.Length >= Min && e.Mark.Length <= Max
        && e.Name.Contains(Keyword, StringComparison.OrdinalIgnoreCase)
        && Path.GetDirectoryName(e.Path)!.Contains(Folder, StringComparison.OrdinalIgnoreCase)
        && (string.IsNullOrWhiteSpace(Extensions) || Extensions.Split([',', ';', ' ', '，'], StringSplitOptions.RemoveEmptyEntries)
          .Any(x => string.Equals(x.TrimStart('.'), e.Extension, StringComparison.OrdinalIgnoreCase)));
}

public sealed class Settings
{
    public List<string> Roots { get; set; } = [];
    public List<Rule> Rules { get; set; } = [
        new("安装包","exe msi msix appx",14),
        new("压缩包","zip rar 7z tar gz",30),
        new("截图","png jpg jpeg webp",7,Keyword:"截图"),
        new("临时文档","docx doc xlsx pptx pdf txt",14)];
    public bool English { get; set; }
    public bool Dark { get; set; }
    public bool Tray { get; set; } = true;
    public bool Auto { get; set; }
    public string Archive { get; set; } = "";
    public HashSet<string> Excluded { get; set; } = [];
}

public record Stamp(string Id, long Length, DateTime Modified, long Change, uint Links, DateTime Created);
public record Entry(string Path, Stamp Mark, DateTime Found, bool Pinned = false, DateTime? ExtensionUntil = null, string? Hash = null)
{
    [JsonIgnore] public string Name => System.IO.Path.GetFileName(Path);
    [JsonIgnore] public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToLowerInvariant();
    [JsonIgnore]
    public int Category => Extension switch
    {
        "exe" or "msi" or "msix" or "appx" => 0,
        "zip" or "rar" or "7z" or "tar" or "gz" => 1,
        "png" or "jpg" or "jpeg" or "bmp" or "gif" or "webp" or "heic" => 2,
        "docx" or "pdf" or "xlsx" or "doc" or "pptx" or "txt" or "csv" or "md" => 3,
        "mp4" or "mov" or "mp3" or "wav" or "mkv" => 4,
        _ => 5
    };
    public (Rule? Rule, DateTime? Due) Evaluate(Settings settings)
    {
        var rule = settings.Rules.FirstOrDefault(r => r.Matches(this));
        if (Pinned || settings.Excluded.Contains(Paths.Key(Path))) return (rule, null);
        DateTime? due = null;
        if(rule!=null){
            var start=rule.Modified ? Mark.Modified : Found;
            if(start<=DateTime.MaxValue.AddDays(-rule.Days))due=start.AddDays(rule.Days);
        }
        return (rule, due == null || ExtensionUntil > due ? ExtensionUntil : due);
    }
    public Entry Extend(Settings settings, DateTime now, int days)
    {
        var due = Evaluate(settings).Due;
        return this with { ExtensionUntil = (due > now ? due.Value : now).AddDays(days) };
    }
}

public sealed class Job(CancellationToken token = default, Action<int>? progress = null)
{
    public volatile bool Paused;
    public CancellationToken Token => token;
    public void Check(int? count = null)
    {
        while (Paused && !token.IsCancellationRequested) token.WaitHandle.WaitOne(80);
        token.ThrowIfCancellationRequested();
        if (count != null) progress?.Invoke(count.Value);
    }
}

public static class Format
{
    public static string Size(long bytes)
    {
        double n = bytes;
        int i = 0;
        while (n >= 1024 && i < 5) { n /= 1024; i++; }
        return $"{n:0.##} {new[] { "B", "KiB", "MiB", "GiB", "TiB", "PiB" }[i]}";
    }
}
