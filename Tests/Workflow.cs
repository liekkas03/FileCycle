using FileCycle.Core;
using Xunit;
using System.Runtime.InteropServices;

public class Workflow : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("FileCycle-").FullName;
    string Inbox => Path.Combine(root, "临时");
    string Home => Path.Combine(root, "state");
    Store db;
    Catalog Index => new(db);
    Moves Moves => new(db);
    public Workflow()
    {
        Directory.CreateDirectory(Inbox);
        db = new(Home); db.Config.Roots.Add(Inbox); db.Save();
    }
    void Restart() { db.Dispose(); db = new(Home); Moves.Recover(new()); }
    string Add(string name = "样本.zip", string data = "alpha")
    {
        string path = Path.Combine(Inbox, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, data); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-10));
        return path;
    }
    Entry Discover()
    {
        var path = Add(); Index.Scan(new()); return db.Files[path];
    }
    [Fact]
    public void RulePriorityAndDiscovery()
    {
        var e = Discover(); var s = db.Config;
        Assert.Null(e.Evaluate(s).Due);
        s.Rules = [new("skip", "zip", 2, true, Min: 6), new("first", "ZIP", 3, true, true, "样", "临时", 5, 5), new("last", "", 7, true)];
        Assert.Equal(e.Mark.Modified.AddDays(3), e.Evaluate(s).Due);
        s.Rules.RemoveAt(1); Assert.Equal(e.Found.AddDays(7), e.Evaluate(s).Due);
        var extended = e.Extend(s, DateTime.UtcNow, 7);
        db.Apply([extended]); db.Save(); Restart(); Index.Scan(new());
        Assert.Equal(e.Found.AddDays(14), db.Files[e.Path].Evaluate(db.Config).Due);
        db.Apply([extended with { Pinned = true }]);
        Assert.Throws<IOException>(() => Moves.Preview(e, ActionKind.Archive, new()));
        db.Config.Excluded.Add(Paths.Key(e.Path)); db.Save(); Restart(); Index.Scan(new()); Assert.Empty(db.Files);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string name, string other, nint security);
    [Fact]
    public void DuplicateVerificationAndCache()
    {
        var a = Add(); Add("b"); Add("other", "bravo"); var x = Add("x");
        Assert.True(CreateHardLinkW(Path.Combine(Inbox, "hard"), x, 0));
        Index.Scan(new()); Assert.Equal(2, Assert.Single(Index.Duplicates(new())).Count);
        Restart(); Assert.NotNull(db.Files[a].Hash);
        File.WriteAllText(a, "gamma"); File.SetLastWriteTimeUtc(a, db.Files[a].Mark.Modified);
        Assert.Empty(Index.Duplicates(new())); Index.Scan(new()); Assert.Null(db.Files[a].Hash);
        Assert.Throws<OperationCanceledException>(() => Index.Duplicates(new(new CancellationToken(true))));
    }
    [Fact]
    public void PathsAndLocks()
    {
        var path = Add(); Add("test.crdownload");
        using (var f = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None)) { Index.Scan(new()); Assert.Empty(db.Files); }
        foreach (var bad in new[] { @"C:\", Home, Environment.SystemDirectory, @"\\server\share", Inbox + @"\..\state", Inbox + ":ads" })
            Assert.ThrowsAny<IOException>(() => Paths.Watch(bad, db));
        var deep = Add(new string('路', 130) + "\\" + new string('长', 130) + "\\示例.txt");
        Index.Scan(new()); Assert.Equal(2, db.Files.Count);
        var op = Moves.Preview(db.Files[deep], ActionKind.Archive, new()); Moves.Execute(op, new());
        Moves.Execute(Moves.Undo(db.History.Single(), new()), new()); Assert.True(File.Exists(deep));
    }
    [Fact]
    public void NeverOverwriteAndRetainOnFailure()
    {
        var e = Discover(); var p = Moves.Preview(e, ActionKind.Quarantine, new());
        File.WriteAllText(p.Target, "taken");
        Assert.Throws<IOException>(() => Moves.Execute(p, new()));
        Assert.Equal("taken", File.ReadAllText(p.Target)); Assert.True(File.Exists(e.Path));
        var p2 = Moves.Preview(e, ActionKind.Quarantine, new()); Assert.NotEqual(p.Target, p2.Target);
        Moves.Execute(p2, new()); Restart(); var done = db.History.Single(h => h.State == Phase.Complete);
        Add(data: "new");
        var undo = Moves.Undo(done, new()); Assert.NotEqual(e.Path, undo.Target); Moves.Execute(undo, new());
        Assert.Equal("new", File.ReadAllText(e.Path)); Assert.Equal("alpha", File.ReadAllText(undo.Target));
        Assert.False(Moves.Active(done));
    }
    [Fact]
    public void PinnedFileSurvivesRename()
    {
        var e=Discover();
        db.Apply([e with {Pinned=true}]);
        string path=Path.Combine(Inbox,"renamed.zip");
        File.Move(e.Path,path);Index.Scan(new());Restart();
        Assert.True(db.Files[path].Pinned);
        Assert.Equal(e.Found,db.Files[path].Found);
    }
    [Fact]
    public void DoNotMoveLastDuplicate()
    {
        string a = Add(), b = Add("keep.zip"); Index.Scan(new());
        var plan = Moves.Preview(db.Files[a], ActionKind.Quarantine, new(), db.Files[b]);
        File.WriteAllText(b, "other");
        Assert.Throws<IOException>(() => Moves.Execute(plan, new()));
        Assert.Equal("alpha", File.ReadAllText(a));
        Assert.False(File.Exists(plan.Target));
    }
    [Fact]
    public void ChangedAndReadOnly()
    {
        var e = Discover(); var p = Moves.Preview(e, ActionKind.Archive, new());
        File.WriteAllText(e.Path, "bravo"); File.SetLastWriteTimeUtc(e.Path, e.Mark.Modified);
        Assert.Throws<IOException>(() => Moves.Execute(p, new()));
        File.SetAttributes(e.Path, FileAttributes.ReadOnly);
        try { Index.Scan(new()); Assert.ThrowsAny<Exception>(() => Moves.Preview(db.Files[e.Path], ActionKind.Archive, new())); }
        finally { File.SetAttributes(e.Path, FileAttributes.Normal); }
    }
    [Fact]
    public async Task WatcherDebounceAndReconcile()
    {
        using var monitor = new MonitorSet();
        monitor.Reset([Inbox]); var path = Add();
        await Task.Delay(300);
        Assert.False(monitor.Take(out _));
        string[]? paths = null;
        for (int i = 0; i < 65; i++)
        {
            await Task.Delay(100);
            if (monitor.Take(out paths)) break;
        }
        Assert.Contains(path, paths!); Index.Scan(new Job(), paths);
        Assert.Single(db.Files); monitor.Force();
        Assert.True(monitor.Take(out var full)); Assert.Null(full);
    }
    [Fact]
    public void RecycleGuardRefusesNonRecyclable()
    {
        var guard = new RecycleGuard(() => throw new Exception("must not run"));
        Assert.Throws<COMException>(() => guard.PreDeleteItem(0, 0));
        Assert.False(guard.Recycled);
    }
    [Fact]
    public void RecycleGeneratedFixtureOnRequest()
    {
        if (Environment.GetEnvironmentVariable("FILECYCLE_TEST_RECYCLE") != "1") return;
        var e = Discover();
        Moves.Execute(Moves.Preview(e, ActionKind.Quarantine, new()), new());
        var staged = db.History.Single();
        Moves.Execute(Moves.Undo(staged, new(), true), new());
        Assert.False(File.Exists(staged.Target));
        Assert.Equal(Phase.Complete, db.History.Last().State);
    }
    [Fact]
    public void CrashAfterRenameAndAmbiguousCopy()
    {
        var e = Discover(); var p = Moves.Preview(e, ActionKind.Archive, new()); db.Log(p);
        File.Move(e.Path, p.Target); Restart();
        var complete = Assert.Single(db.History); Assert.Equal(Phase.Complete, complete.State);
        var undo = Moves.Undo(complete, new()); db.Log(undo with { State = Phase.Copying });
        File.Copy(undo.Source.Path, undo.Stage); Restart();
        Assert.Equal(Phase.Review, db.History.Last().State);
        Assert.True(File.Exists(undo.Source.Path)); Assert.True(File.Exists(undo.Stage));
    }
    [Fact]
    public void CrossVolumeFailureAndRoundtrip()
    {
        // Only use a second disk explicitly selected for generated test fixtures.
        var drive = Environment.GetEnvironmentVariable("FILECYCLE_TEST_DRIVE");
        if (string.IsNullOrEmpty(drive)) { InjectCopyFailure(); return; }
        Assert.NotEqual(Path.GetPathRoot(root), drive);
        var dir = Path.Combine(drive, "FileCycle-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            db.Config.Archive = dir;
            var e = Discover(); var p = Moves.Preview(e, ActionKind.Archive, new());
            File.WriteAllText(p.Stage, "conflict");
            Assert.Throws<IOException>(() => Moves.Execute(p, new()));
            Assert.Equal("alpha", File.ReadAllText(e.Path)); Assert.Equal("conflict", File.ReadAllText(p.Stage));
            var plan = Moves.Preview(e, ActionKind.Archive, new()); Moves.Execute(plan, new());
            Assert.False(File.Exists(e.Path)); Assert.Equal("alpha", File.ReadAllText(plan.Target));
            Moves.Execute(Moves.Undo(db.History.Last(), new()), new()); Assert.Equal("alpha", File.ReadAllText(e.Path));
        }
        finally { RemoveFixture(dir, drive, "FileCycle-test-"); }
    }
    void InjectCopyFailure()
    {
        var e = Discover(); var p = Moves.Preview(e, ActionKind.Archive, new());
        File.WriteAllText(p.Stage, "conflict");
        var copy = typeof(Moves).GetMethod("CopyChecked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Assert.IsType<IOException>(Assert.Throws<System.Reflection.TargetInvocationException>(() => copy.Invoke(null, [p, new Job()])).InnerException);
        Assert.Equal("alpha", File.ReadAllText(e.Path));
    }
    static void RemoveFixture(string path, string parent, string prefix)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) == Path.TrimEndingDirectorySeparator(parent) && Path.GetFileName(path).StartsWith(prefix))
            Directory.Delete(path, true);
    }
    public void Dispose() { db.Dispose(); RemoveFixture(root, Path.GetTempPath(), "FileCycle-"); }
}
