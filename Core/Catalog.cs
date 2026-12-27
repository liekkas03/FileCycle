using System.Collections.Concurrent;

namespace FileCycle.Core;

public sealed class Catalog(Store db)
{
    public int Skipped { get; private set; }
    public string? LastError { get; private set; }
    static readonly HashSet<string> Partial = new(StringComparer.OrdinalIgnoreCase)
        {".part",".partial",".download",".crdownload",".tmp",".opdownload",".aria2",".filepart",".!ut",".bc!"};
    void Skip(Exception ex) { Skipped++; LastError = ex.Message; }
    static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException;
    public int Scan(Job job, string[]? delta = null)
    {
        Skipped = 0; LastError = null;
        var changed = new List<Entry>();
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (delta == null) removed.UnionWith(db.Files.Keys);
        var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        void Visit(string path)
        {
            job.Check(++count);
            if (!checkedPaths.Add(path) || Paths.Skip(path, db) || Partial.Contains(Path.GetExtension(path)) ||
                Path.GetFileName(path).StartsWith("~$") || db.Config.Excluded.Contains(Paths.Key(path))) return;
            try
            {
                using var stream = Native.Open(path);
                var mark = Native.Read(stream);
                if (mark.Modified > DateTime.UtcNow.AddSeconds(-2) && mark.Modified < DateTime.UtcNow.AddSeconds(1)) { Skipped++; return; }
                removed.Remove(path);
                if (db.Files.TryGetValue(path, out var old) && old.Mark.Id == mark.Id && old.Mark.Created == mark.Created)
                {
                    if (old.Mark != mark || old.Path != path) changed.Add(old with { Path = path, Mark = mark, Hash = null });
                }
                else changed.Add(new(path, mark, DateTime.UtcNow));
            }
            catch (Exception ex) when (Expected(ex)) { Skip(ex); }
        }
        void Walk(string root)
        {
            var stack = new Stack<string>(); stack.Push(root);
            while (stack.TryPop(out var dir))
            {
                job.Check();
                try
                {
                    Paths.Check(dir);
                    foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        if ((item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Offline)) != 0) continue;
                        if (item is DirectoryInfo)
                        {
                            if (!Paths.Skip(item.FullName, db)) stack.Push(item.FullName);
                        }
                        else Visit(item.FullName);
                    }
                }
                catch (Exception ex) when (Expected(ex)) { Skip(ex); }
            }
        }
        if (delta == null)
        {
            foreach (var root in db.Config.Roots)
                try { Walk(Paths.Watch(root, db)); } catch (Exception ex) when (Expected(ex)) { Skip(ex); }
        }
        else foreach (string path in delta)
        {
            if (!db.Config.Roots.Any(root => Paths.Under(path, root)) || Paths.Skip(path, db)) continue;
            removed.Add(path);
            try
            {
                Paths.Check(path);
                if (Directory.Exists(path)) Walk(path); else Visit(path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (Expected(ex)) { Skip(ex); }
        }
        // Keep previous discovery and protection metadata across transient locks and unavailable volumes.
        foreach (var path in removed.ToArray())
            if (db.Config.Roots.Any(root => Paths.Under(path, root)) && !db.Config.Excluded.Contains(Paths.Key(path)) &&
               (File.Exists(path) || !Directory.Exists(Path.GetPathRoot(path)))) removed.Remove(path);
        // Carry retention across a rename only when the old directory entry disappeared.
        if (removed.Count>0 && changed.Count>0)
        {
            var previous=new Dictionary<(string,DateTime),Entry>();
            foreach(var path in removed)
                if (db.Files.TryGetValue(path,out var e) && e.Mark.Links==1)
                    previous[(e.Mark.Id,e.Mark.Created)]=e;
            for(int i=0;i<changed.Count;i++){
                var e=changed[i];
                if(e.Mark.Links==1 && previous.TryGetValue((e.Mark.Id,e.Mark.Created),out var old))
                    changed[i]=old with {Path=e.Path,Mark=e.Mark,Hash=null};
            }
        }
        job.Check();
        db.Apply(changed, removed);
        return changed.Count + removed.Count;
    }
    public List<List<Entry>> Duplicates(Job job)
    {
        Skipped = 0; LastError = null;
        var updated = new List<Entry>();
        var results = new List<List<Entry>>();
        int count = 0;
        var a = new byte[131072]; var b = new byte[131072];
        bool Equal(Entry x, Entry y)
        {
            Paths.Check(x.Path); Paths.Check(y.Path);
            using var first = Native.Open(x.Path); using var second = Native.Open(y.Path);
            Native.Expect(first, x.Mark); Native.Expect(second, y.Mark);
            int n;
            while ((n = first.Read(a)) > 0)
            {
                job.Check();
                second.ReadExactly(b.AsSpan(0, n));
                if (!a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) return false;
            }
            return second.ReadByte() == -1;
        }
        job.Check();
        foreach (var size in db.Files.Values.Where(e => e.Mark.Length > 0 && e.Mark.Links == 1 && !db.Config.Excluded.Contains(Paths.Key(e.Path)))
            .GroupBy(e => e.Mark.Length).Where(g => g.Count() > 1))
        {
            var groups = new Dictionary<string, List<Entry>>();
            foreach (var file in size.DistinctBy(e => e.Mark.Id))
            {
                job.Check(++count);
                try
                {
                    Paths.Check(file.Path);
                    using var stream = Native.Open(file.Path);
                    Native.Expect(stream, file.Mark);
                    var e = file;
                    if (e.Hash == null)
                    {
                        e = e with { Hash = Native.Digest(stream, job) };
                        Native.Expect(stream, e.Mark); updated.Add(e);
                    }
                    if (!groups.TryGetValue(e.Hash, out var group)) groups[e.Hash] = [e];
                    else if (Equal(group[0], e)) group.Add(e);
                }
                catch (Exception ex) when (Expected(ex)) { Skip(ex); }
            }
            results.AddRange(groups.Values.Where(g => g.Count > 1));
        }
        job.Check(); db.Apply(updated);
        return results.OrderByDescending(g => (g.Count - 1) * g[0].Mark.Length).ToList();
    }
}

public sealed class MonitorSet : IDisposable
{
    readonly List<FileSystemWatcher> watchers = [];
    readonly ConcurrentDictionary<string, long> pending = new(StringComparer.OrdinalIgnoreCase);
    long next = Environment.TickCount64 + 300000;
    int overflow;
    public void Reset(IEnumerable<string> roots)
    {
        Dispose();
        foreach (var root in roots)
        {
            Paths.Check(root);
            var w = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 32768,
                NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes
            };
            w.Created += Queue; w.Changed += Queue;
            w.Deleted += (_, _) => Force();
            w.Renamed += (_, _) => Force();
            w.Error += (_, _) => Force();
            watchers.Add(w); w.EnableRaisingEvents = true;
        }
    }
    public void Queue(object sender, FileSystemEventArgs args)
    {
        if (pending.Count > 2048) Force();
        else pending[args.FullPath] = Environment.TickCount64 + 3000;
    }
    public void Force() => Interlocked.Exchange(ref overflow, 1);
    public bool Take(out string[]? delta)
    {
        long now = Environment.TickCount64;
        if (Interlocked.Exchange(ref overflow, 0) != 0 || now >= next)
        {
            next = now + 300000; delta = null; pending.Clear(); return true;
        }
        delta = pending.Where(p => p.Value <= now && pending.TryRemove(p)).Select(p => p.Key).ToArray();
        return delta.Length > 0;
    }
    public void Dispose() { foreach (var w in watchers) w.Dispose(); watchers.Clear(); pending.Clear(); }
}
