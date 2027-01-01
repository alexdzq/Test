using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PhotoCleaner.Core.Data;

/// <summary>一份已通过校验的备份。</summary>
public sealed record BackupRecord(DeviceFile File, string LocalPath, string Sha256, bool Decodable);

/// <summary>备份文件夹里的索引：已校验的文件、分析缓存、删除日志。</summary>
public sealed class Library : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly Lock _lock = new();
    public string Root { get; }
    public string DataDir { get; }

    public Library(string root)
    {
        Root = Path.GetFullPath(root);
        DataDir = Path.Combine(Root, ".photocleaner");
        Directory.CreateDirectory(Path.Combine(DataDir, "thumbs"));
        _db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(DataDir, "library.db"),
            Pooling = false
        }.ToString());
        _db.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS backups(
              device TEXT NOT NULL, path TEXT NOT NULL, size INTEGER NOT NULL, created TEXT NOT NULL,
              local TEXT NOT NULL, sha TEXT NOT NULL, decodable INTEGER NOT NULL,
              PRIMARY KEY(device, path));
            CREATE TABLE IF NOT EXISTS features(sha TEXT PRIMARY KEY, version INTEGER NOT NULL, json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS deletions(
              at TEXT NOT NULL, device TEXT NOT NULL, path TEXT NOT NULL, size INTEGER NOT NULL,
              local TEXT NOT NULL, sha TEXT NOT NULL, reason TEXT NOT NULL);
            """);
    }

    private static string Iso(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private SqliteCommand Cmd(string sql, params (string, object)[] args)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (k, v) in args) c.Parameters.AddWithValue(k, v);
        return c;
    }

    private void Exec(string sql, params (string, object)[] args)
    {
        lock (_lock) { using var c = Cmd(sql, args); c.ExecuteNonQuery(); }
    }

    public string FullPath(BackupRecord r) => Path.Combine(Root, r.LocalPath.Replace('/', Path.DirectorySeparatorChar));
    public string ThumbPath(string sha) => Path.Combine(DataDir, "thumbs", sha + ".jpg");

    public Dictionary<string, BackupRecord> Backups(string device)
    {
        lock (_lock)
        {
            using var c = Cmd("SELECT path,size,created,local,sha,decodable FROM backups WHERE device=$d", ("$d", device));
            using var r = c.ExecuteReader();
            var map = new Dictionary<string, BackupRecord>(StringComparer.Ordinal);
            while (r.Read())
            {
                var f = new DeviceFile(r.GetString(0), r.GetInt64(1),
                    DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture));
                map[f.Path] = new BackupRecord(f, r.GetString(3), r.GetString(4), r.GetBoolean(5));
            }
            return map;
        }
    }

    public void SaveBackup(string device, BackupRecord b) => Exec(
        "INSERT OR REPLACE INTO backups VALUES($d,$p,$s,$c,$l,$h,$x)",
        ("$d", device), ("$p", b.File.Path), ("$s", b.File.Size), ("$c", Iso(b.File.Created)),
        ("$l", b.LocalPath), ("$h", b.Sha256), ("$x", b.Decodable));

    public string? GetFeatures(string sha, int version)
    {
        lock (_lock)
        {
            using var c = Cmd("SELECT json FROM features WHERE sha=$h AND version=$v", ("$h", sha), ("$v", version));
            return c.ExecuteScalar() as string;
        }
    }

    public void SaveFeatures(string sha, int version, string json) =>
        Exec("INSERT OR REPLACE INTO features VALUES($h,$v,$j)", ("$h", sha), ("$v", version), ("$j", json));

    public void LogDeletion(string device, BackupRecord b, string reason) => Exec(
        "INSERT INTO deletions VALUES($t,$d,$p,$s,$l,$h,$r)",
        ("$t", Iso(DateTime.Now)), ("$d", device), ("$p", b.File.Path), ("$s", b.File.Size),
        ("$l", b.LocalPath), ("$h", b.Sha256), ("$r", reason));

    public int DeletionCount()
    {
        lock (_lock) { using var c = Cmd("SELECT COUNT(*) FROM deletions"); return Convert.ToInt32(c.ExecuteScalar()); }
    }

    /// <summary>设备返回的时间精度不一，只比较到秒。</summary>
    public static bool SameFile(DeviceFile a, DeviceFile b) =>
        a.Path == b.Path && a.Size == b.Size && Math.Abs((a.Created - b.Created).TotalSeconds) < 2;

    public void Dispose() => _db.Dispose();
}
