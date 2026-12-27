using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FileCycle.Core;

public enum ActionKind { Archive, Quarantine, Restore, Recycle }
public enum Phase { Prepared, Copying, Published, Complete, Failed, Review }
public record Operation(string Id, ActionKind Kind, Entry Source, string Target, string Rule, string Digest, DateTime Time,
    string? Parent = null, Phase State = Phase.Prepared, string? Error = null, Stamp? Result = null, Entry? Keeper = null)
{
    public string Stage => Path.Combine(Path.GetDirectoryName(Target) ?? "", Id + ".filecycle.partial");
}

public sealed class Moves(Store db)
{
    public bool Active(Operation op) => op.State == Phase.Complete && op.Kind is ActionKind.Archive or ActionKind.Quarantine
        && !db.History.Any(o => o.Parent == op.Id && o.State == Phase.Complete);

    static string Unique(string path)
    {
        var original = path;
        for (int i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(Path.GetDirectoryName(original)!, $"{Path.GetFileNameWithoutExtension(original)} ({i}){Path.GetExtension(original)}");
        return path;
    }
    void Eligible(Entry e)
    {
        if (!db.Config.Roots.Any(root => Paths.Under(e.Path, root)) || Paths.Skip(e.Path, db) ||
            !db.Files.TryGetValue(e.Path, out var current) || current.Mark != e.Mark ||
            current.Pinned || db.Config.Excluded.Contains(Paths.Key(e.Path)))
            throw new IOException("Protected or out of scope / 已保护或不在监控范围");
    }
    public Operation Preview(Entry e, ActionKind kind, Job job, Entry? keeper = null)
    {
        Eligible(e);
        if (kind is not (ActionKind.Archive or ActionKind.Quarantine)) throw new ArgumentException();
        var dir = kind == ActionKind.Archive ? db.Archive : db.Bin;
        Paths.Destination(dir, db);
        var op = Prepare(e, kind, Unique(Path.Combine(dir, e.Name)), e.Evaluate(db.Config).Rule?.Name ?? "—", job) with { Keeper = keeper };
        using var check = HoldKeeper(op, job);
        return op;
    }
    static FileStream? HoldKeeper(Operation op, Job job)
    {
        if (op.Keeper is not Entry keep) return null;
        Paths.Check(keep.Path);
        var stream = Native.Open(keep.Path);
        try
        {
            Native.Expect(stream, keep.Mark);
            if (keep.Mark.Id == op.Source.Mark.Id || Native.Digest(stream, job) != op.Digest)
                throw new IOException("Kept copy changed / 保留副本已变化");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }
    public Operation Undo(Operation original, Job job, bool recycle = false)
    {
        if (!Active(original) || original.Result == null || recycle && original.Kind != ActionKind.Quarantine)
            throw new InvalidOperationException("No longer available / 已处理或不可恢复");
        var source = original.Source with { Path = original.Target, Mark = original.Result };
        var target = recycle ? "Windows Recycle Bin" : Unique(original.Source.Path);
        var op = Prepare(source, recycle ? ActionKind.Recycle : ActionKind.Restore, target, original.Rule, job, original.Id);
        if (op.Digest != original.Digest) throw new IOException("Checksum changed / 原校验不符");
        return op;
    }
    static Operation Prepare(Entry e, ActionKind kind, string target, string rule, Job job, string? parent = null)
    {
        Paths.Check(e.Path);
        using var stream = Native.Open(e.Path, true);
        Native.Expect(stream, e.Mark, true);
        if (e.Mark.Links > 1) throw new IOException("Multiple hard links / 多个硬链接");
        return new(Guid.NewGuid().ToString("N"), kind, e, target, rule, Native.Digest(stream, job), DateTime.UtcNow, parent);
    }

    public void Execute(Operation plan, Job job)
    {
        job.Check();
        if (plan.State != Phase.Prepared || db.History.Any(x => x.Id == plan.Id)) throw new InvalidOperationException();
        var op = plan;
        var e = op.Source;
        db.Log(op);
        bool published = false;
        try
        {
            using var keeper = HoldKeeper(op, job);
            if (op.Parent == null) Eligible(e);
            else if (!db.History.Any(o => o.Id == op.Parent && Active(o))) throw new InvalidOperationException();
            Paths.Check(e.Path);
            if (op.Kind == ActionKind.Recycle)
            {
                if (!Paths.Under(e.Path, db.Bin)) throw new IOException();
                using (var source = Verified(op, job)) { }
                RecycleBin.Send(e.Path, () => { using var checkedAgain = Verified(plan, job); });
                published = true;
            }
            else
            {
                string folder = Path.GetDirectoryName(op.Target)!;
                Paths.Destination(folder, db);
                if (File.Exists(op.Target) || Directory.Exists(op.Target)) throw new IOException("Destination occupied / 目标已存在，请重新预览");
                if (string.Equals(Path.GetPathRoot(e.Path), Path.GetPathRoot(op.Target), StringComparison.OrdinalIgnoreCase))
                {
                    using var source = Verified(op, job);
                    Paths.Check(folder);
                    Native.Rename(source, op.Target);
                    published = true;
                    op = op with { Result = Native.Read(source) };
                }
                else
                {
                    op = op with { State = Phase.Copying }; db.Log(op);
                    CopyChecked(op, job);
                    using var source = Verified(op, job);
                    Paths.Check(folder);
                    using var copy = Native.Open(op.Stage, true);
                    if (Native.Digest(copy, job) != op.Digest) throw new IOException("Copy mismatch / 副本校验失败");
                    Native.Rename(copy, op.Target);
                    published = true;
                    op = op with { State = Phase.Published, Result = Native.Read(copy) }; db.Log(op);
                    Native.Expect(source, e.Mark, true);
                    Native.RemoveVerifiedSource(source);
                }
            }
            if (op.Kind != ActionKind.Recycle)
            {
                using var dest = Native.Open(op.Target);
                var final = Native.Read(dest);
                if (final.Id != op.Result?.Id || File.Exists(e.Path)) throw new IOException("Check both paths / 请核对两处路径");
                op = op with { Result = final };
            }
            op = op with { State = Phase.Complete };
            UpdateCatalog(op);
            db.Log(op);
        }
        catch (Exception ex)
        {
            db.Log(op with { State = published || !File.Exists(e.Path) || File.Exists(op.Stage) ? Phase.Review : Phase.Failed, Error = ex.Message });
            throw;
        }
    }
    void UpdateCatalog(Operation op)
    {
        if (op.Parent == null) db.Apply([], [op.Source.Path]);
        else if (op.Kind == ActionKind.Restore && op.Result != null && db.Config.Roots.Any(r => Paths.Under(op.Target, r)))
            db.Apply([op.Source with { Path = op.Target, Mark = op.Result, Hash = op.Digest, ExtensionUntil = DateTime.UtcNow.AddDays(7) }]);
    }
    static FileStream Verified(Operation op, Job job)
    {
        var stream = Native.Open(op.Source.Path, true);
        try
        {
            Native.Expect(stream, op.Source.Mark, true);
            if (Native.Digest(stream, job) != op.Digest) throw new IOException("Changed after preview / 预览后内容变化");
            job.Check(); return stream;
        }
        catch { stream.Dispose(); throw; }
    }
    public void Recover(Job job)
    {
        foreach (var op in db.History.Where(h => h.State is Phase.Prepared or Phase.Copying or Phase.Published).ToArray())
        {
            var state = Phase.Review;
            string? error = "Interrupted, check both paths / 中断，请核对源与目标";
            var result = op.Result;
            try
            {
                job.Check();
                if (op.Kind != ActionKind.Recycle)
                {
                    Paths.Check(Path.GetDirectoryName(op.Source.Path)!);
                    Paths.Check(Path.GetDirectoryName(op.Target)!);
                    if (!File.Exists(op.Source.Path) && File.Exists(op.Target))
                    {
                        Paths.Check(op.Target);
                        using var stream = Native.Open(op.Target);
                        var stamp = Native.Read(stream);
                        if (stamp.Id == (op.Result ?? op.Source.Mark).Id && Native.Digest(stream, job) == op.Digest)
                        { result = stamp; state = Phase.Complete; error = null; }
                    }
                    else if (File.Exists(op.Source.Path) && !File.Exists(op.Target) && !File.Exists(op.Stage))
                        state = Phase.Failed;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }
            var updated = op with { State = state, Result = result, Error = error };
            if (state == Phase.Complete) UpdateCatalog(updated);
            db.Log(updated);
        }
    }

    delegate uint Callback(long total, long transferred, long size, long done, uint number, uint reason, nint source, nint dest, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CopyFileExW(string src, string dst, Callback callback, nint data, nint cancel, uint flags);
    // Windows copies NTFS named streams as well. Refuse destinations without NTFS stream support.
    static void CopyChecked(Operation op, Job job)
    {
        if (new DriveInfo(Path.GetPathRoot(op.Target)!).DriveFormat != "NTFS")
            throw new IOException("Cross-volume destination requires NTFS / 跨卷目标须为 NTFS");
        using var source = Native.Open(op.Source.Path);
        Native.Expect(source, op.Source.Mark, true);
        if (Native.Digest(source, job) != op.Digest) throw new IOException("Stale preview / 预览过期");
        uint Progress(long a, long b, long c, long d, uint i, uint r, nint s, nint t, nint p)
        {
            try { job.Check(); return 0; } catch (OperationCanceledException) { return 1; }
        }
        if (!CopyFileExW(@"\\?\" + op.Source.Path, @"\\?\" + op.Stage, Progress, 0, 0, 1))
        {
            var code = Marshal.GetLastWin32Error(); job.Check();
            throw new IOException(new Win32Exception(code).Message);
        }
        using var copy = new FileStream(op.Stage, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        copy.Flush(true);
        if (Native.Digest(copy, job) != op.Digest) throw new IOException("Copy verification failed / 副本校验失败");
        Native.Expect(source, op.Source.Mark, true);
    }
}
