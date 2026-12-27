using FileCycle.Core;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FileCycle;

public sealed record Row(Entry File, Rule? Rule, DateTime? Due, int Group = 0, long Savings = 0)
{
    public string Name => File.Name;
    public string Path => File.Path;
    public string Size => Format.Size(File.Mark.Length);
    public string Modified => File.Mark.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string Deadline => Due?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";
}
public enum Page { Home, Inbox, Due, Duplicates, Rules, History, Settings }

public sealed class ShellModel(string home) : INotifyPropertyChanged, IDisposable
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Refresh;
    public event Action<string>? Notify;
    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    Store? store;
    public Store Db => store ?? throw new InvalidOperationException();
    public Settings Settings => store?.Config ?? initial;
    readonly Settings initial = new();
    public Moves Moves => new(Db);
    public bool Ready => store != null;
    public Page Page { get; private set; }
    public string Search = "";
    public int Filter, Order, Offset;
    public const int Limit = 150;
    public Row[] Rows = [], Filtered = [], Upcoming = [], Duplicates = [];
    public long[] Categories = new long[6];
    public long Total, ExpiredBytes, Savings, ArchiveBytes, BinBytes;
    public int Expired; public TimeSpan ScanTime { get; private set; }
    public Operation[] History = [];
    readonly MonitorSet monitor = new();
    public bool Monitoring = true;
    public bool Busy { get; private set; }
    public bool IsIdle => !Busy && Ready;
    public bool Paused => current?.Paused == true;
    string status = "";
    public string Status { get => status; private set { status = value; Changed(); } }
    public string? Error { get; private set; }
    public string T(string zh, string en) => Settings.English ? en : zh;
    public string[] Types => Settings.English ? ["Installers", "Archives", "Images", "Documents", "Media", "Other"] : ["安装包", "压缩包", "图片", "文档", "影音", "其他"];
    public string[] Pages => Settings.English ? ["Overview", "Inbox", "Reminders", "Duplicates", "Rules", "Recovery & log", "Settings"] : ["总览", "文件收件箱", "到期提醒", "重复文件", "规则管理", "历史与恢复", "设置"];
    public string RuleName(string name) => Settings.English ? name switch { "安装包" => "Installers", "压缩包" => "Archives", "截图" => "Screenshots", "临时文档" => "Temporary documents", _ => name } : name;
    public string Kind(ActionKind action) => Settings.English ? action.ToString() : new[] { "归档", "移入清理区", "恢复", "送回收站" }[(int)action];
    public string State(Phase phase) => Settings.English ? phase.ToString() : new[] { "已准备", "复制中", "已写入", "已完成", "失败", "需核对" }[(int)phase];
    Job? current;
    CancellationTokenSource? stop;
    long lastReport;
    int skipped;
    string? warning;
    string? notified;
    DateTime nextReminder;
    bool refreshWatch;
    public Task Start() => Run(T("打开本地索引", "Opening index"), job =>
    {
        store = new(home);
        Moves.Recover(job);
        ResetWatcher();
        ScanFiles(job, null);
    });
    public void Pause() { if (current != null) { current.Paused = !current.Paused; Changed(nameof(Paused)); } }
    public void Cancel() => stop?.Cancel();
    public void ResetWatcher()
    {
        try { monitor.Reset(Monitoring ? Settings.Roots : []); refreshWatch = false; }
        catch (Exception ex) { warning = ex.Message; refreshWatch = true; }
    }
    public void ToggleWatch()
    {
        Monitoring = !Monitoring; ResetWatcher(); if (Monitoring) monitor.Force();
        Refresh?.Invoke();
    }
    public async Task Pulse()
    {
        if (!IsIdle) return;
        if (Monitoring && Settings.Roots.Count > 0 && monitor.Take(out var paths))
        {
            await Run(T("更新索引", "Indexing"), job => { if (refreshWatch) ResetWatcher(); ScanFiles(job, paths); });
        }
        else if (DateTime.UtcNow >= nextReminder)
            await Run(T("核对期限", "Checking deadlines"), job => { if (Monitoring) AutoArchive(job); });
    }
    public void Go(Page page)
    {
        if (!IsIdle) return;
        Page = page; Filter = Order = Offset = 0; Search = ""; FilterRows(); Refresh?.Invoke();
    }
    public void FilterRows()
    {
        IEnumerable<Row> query = Page switch { Page.Due => Upcoming, Page.Duplicates => Duplicates, _ => Rows };
        if (Search.Length != 0) query = query.Where(x => x.Path.Contains(Search, StringComparison.OrdinalIgnoreCase));
        if (Filter != 0) query = query.Where(x => x.File.Category == Filter - 1);
        query = Order switch
        {
            1 => query.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => query.OrderByDescending(x => x.File.Mark.Length),
            3 => query.OrderByDescending(x => x.File.Mark.Modified),
            4 => query.OrderBy(x => x.Due ?? DateTime.MaxValue),
            _ => query
        };
        Filtered = query.ToArray();
        if (Offset >= Filtered.Length) Offset = 0;
    }
    public Task Query() => Run(T("筛选", "Filtering"), _ => FilterRows(), false);
    public Task Save(Action update, bool scan = false) => Run(T("保存", "Saving"), job =>
    {
        update(); Db.Save(); if (scan) { ResetWatcher(); ScanFiles(job, null); }
    });
    public Task Scan() => Run(T("扫描文件", "Scanning"), job => ScanFiles(job, null));
    void ScanFiles(Job job, string[]? paths)
    {
        var catalog = new Catalog(Db);
        var timer = System.Diagnostics.Stopwatch.StartNew(); if (catalog.Scan(job, paths) > 0) { Duplicates = []; Savings = 0; }
        ScanTime = timer.Elapsed; skipped = catalog.Skipped; warning ??= catalog.LastError;
        if (Monitoring) AutoArchive(job);
    }
    void AutoArchive(Job job)
    {
        if (!Settings.Auto) return;
        foreach (var e in Db.Files.Values.ToArray())
        {
            var (rule, due) = e.Evaluate(Settings);
            if (rule?.AutoArchive != true || due > DateTime.UtcNow || due == null) continue;
            try
            {
                var op = Moves.Preview(e, ActionKind.Archive, job); Moves.Execute(op, job); Duplicates = []; Savings = 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { warning = ex.Message; break; }
        }
    }
    public Task FindDuplicates() => Run("SHA-256", job =>
    {
        var catalog = new Catalog(Db);
        var groups = catalog.Duplicates(job);
        Duplicates = groups.SelectMany((g, index) => g.Select(e => new Row(e, null, null, index + 1, (g.Count - 1) * e.Mark.Length))).ToArray();
        Savings = groups.Sum(g => (g.Count - 1) * g[0].Mark.Length);
        skipped = catalog.Skipped; warning = catalog.LastError;
    });
    public Task Decide(Row row, int choice) => Save(() =>
    {
        var e = Db.Files[row.Path];
        if (choice == 2) { Settings.Excluded.Add(Paths.Key(e.Path)); Db.Apply([], [e.Path]); Duplicates = []; Savings = 0; }
        else Db.Apply([choice == 0 ? e with { Pinned = !e.Pinned } : e.Extend(Settings, DateTime.UtcNow, 7)]);
    });
    public Task Execute(Operation op) => Run(Kind(op.Kind), job =>
    {
        Moves.Execute(op, job); Duplicates = []; Savings = 0;
    });
    void Snapshot()
    {
        DateTime now = DateTime.UtcNow;
        Rows = Db.Files.Values.Select(e => { var (rule, due) = e.Evaluate(Settings); return new Row(e, rule, due); })
            .OrderByDescending(x => x.File.Pinned).ThenByDescending(x => x.File.Found).ToArray();
        Upcoming = Rows.Where(x => x.Due <= now.AddDays(3)).OrderBy(x => x.Due).ToArray();
        Expired = Upcoming.Count(x => x.Due <= now);
        ExpiredBytes = Upcoming.Take(Expired).Sum(x => x.File.Mark.Length);
        Categories = new long[6];
        foreach (var x in Rows.DistinctBy(x => x.File.Mark.Id)) Categories[x.File.Category] += x.File.Mark.Length;
        Total = Categories.Sum();
        History = Db.History.OrderByDescending(o => o.Time).ToArray();
        var done = History.Where(o => o.Parent != null && o.State == Phase.Complete).Select(o => o.Parent).ToHashSet();
        ArchiveBytes = BinBytes = 0;
        foreach (var o in History.Where(o => o.Parent == null && o.State == Phase.Complete && !done.Contains(o.Id)))
        {
            try
            {
                var f = new FileInfo(o.Target);
                if (!f.Exists || f.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (o.Kind == ActionKind.Archive) ArchiveBytes += f.Length; else BinBytes += f.Length;
            }
            catch (IOException) { }
        }
        FilterRows();
        nextReminder = now.AddMinutes(1);
    }
    public async Task Run(string label, Action<Job> work, bool snapshot = true)
    {
        if (Busy) return;
        Busy = true; Error = null; skipped = 0; warning = null;
        Changed(nameof(Busy)); Changed(nameof(IsIdle)); Status = label;
        using var cancel = new CancellationTokenSource(); stop = cancel;
        var progress = new Progress<int>(n => { if (Busy && stop == cancel) Status = $"{label}   ·   {n:N0}"; });
        current = new(cancel.Token, n =>
        {
            var tick = Environment.TickCount64; if (tick - lastReport < 120) return;
            lastReport = tick; ((IProgress<int>)progress).Report(n);
        });
        try
        {
            await Task.Run(() => { work(current); if (snapshot) Snapshot(); });
            Status = warning ?? (skipped > 0 ? T($"已跳过 {skipped} 个文件", $"Skipped {skipped} files") : T("已同步", "Up to date"));
            if (snapshot)
            {
                string key = $"{DateTime.Today:d}/{Expired}/{Upcoming.Length}";
                if (Upcoming.Length > 0 && key != notified) { notified = key; Notify?.Invoke(T($"{Expired} 个已到期，{Upcoming.Length - Expired} 个即将到期", $"{Expired} expired, {Upcoming.Length - Expired} due soon")); }
            }
        }
        catch (OperationCanceledException)
        {
            Status = T("任务已取消", "Cancelled");
            if (Ready && snapshot) await Task.Run(Snapshot);
        }
        catch (Exception ex) { Status = Error = ex.Message; if (Ready) History = Db.History.OrderByDescending(o => o.Time).ToArray(); }
        finally
        {
            current = null; stop = null; Busy = false; Changed(nameof(Busy)); Changed(nameof(IsIdle)); Changed(nameof(Paused));
            if (snapshot) Refresh?.Invoke();
        }
    }
    public void Dispose() { monitor.Dispose(); store?.Dispose(); }
}

