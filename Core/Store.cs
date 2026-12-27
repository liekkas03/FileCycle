using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace FileCycle.Core;

// One connection, owned by the serial worker. No writes to the disk index during a cancelled walk.
public sealed class Store : IDisposable
{
    static Store() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
    readonly SqliteConnection db;
    public readonly string Home;
    public string Bin => Path.Combine(Home, "Recovery");
    public string Archive => Config.Archive.Length == 0 ? Path.Combine(Home, "Archive") : Config.Archive;
    public Settings Config { get; }
    public Dictionary<string, Entry> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Operation> History { get; } = [];
    public Store(string home)
    {
        Home = Path.GetFullPath(home);
        Paths.Make(Home);
        db = new(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Home, "cycle.db"), Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
        PRAGMA journal_mode=WAL;
        PRAGMA synchronous=FULL;
        CREATE TABLE IF NOT EXISTS records(kind TEXT, k TEXT, v TEXT, PRIMARY KEY(kind,k));
        """;
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT kind,v FROM records ORDER BY rowid";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string v = reader.GetString(1);
            switch (reader.GetString(0))
            {
                case "settings": Config = JsonSerializer.Deserialize<Settings>(v)!; break;
                case "entry": var e = JsonSerializer.Deserialize<Entry>(v)!; Files[e.Path] = e; break;
                case "operation": History.Add(JsonSerializer.Deserialize<Operation>(v)!); break;
            }
        }
        Config ??= new();
    }

    void Write(string kind, string key, object? item)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = item == null ? "DELETE FROM records WHERE kind=$kind AND k=$k" :
            "INSERT OR REPLACE INTO records VALUES ($kind,$k,$v)";
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$k", key);
        if (item != null) cmd.Parameters.AddWithValue("$v", JsonSerializer.Serialize(item));
        cmd.ExecuteNonQuery();
    }
    public void Save() => Write("settings", "main", Config);
    public void Log(Operation op)
    {
        Write("operation", op.Id, op);
        History.RemoveAll(h => h.Id == op.Id);
        History.Add(op);
    }
    public void Apply(IEnumerable<Entry> changed, IEnumerable<string>? removed = null)
    {
        var updates = changed.ToArray();
        var gone = removed?.ToArray() ?? [];
        if (gone.Length + updates.Length == 0) return;
        using var tx = db.BeginTransaction();
        foreach (var path in gone) Write("entry", Paths.Key(path), null);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO records VALUES ('entry',$k,$v)";
        var k = cmd.Parameters.Add("$k", SqliteType.Text);
        var v = cmd.Parameters.Add("$v", SqliteType.Text);
        foreach (var e in updates)
        {
            k.Value = Paths.Key(e.Path); v.Value = JsonSerializer.Serialize(e);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        foreach (var path in gone) Files.Remove(path);
        foreach (var e in updates) Files[e.Path] = e;
    }
    public void Dispose() => db.Dispose();
}
