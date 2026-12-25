using Microsoft.Data.Sqlite;
using ParvazDM.Core.Engine;
using ParvazDM.Core.Models;

namespace ParvazDM.Core.Persistence;

/// <summary>SQLite store for downloads, their segments and key/value settings. Safe to call from any thread.</summary>
public sealed class DownloadRepository : IDownloadStore, IAsyncDisposable
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private SqliteConnection? _connection;

    public DownloadRepository(string databasePath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        }.ToString();
    }

    /// <summary>Default location: %LOCALAPPDATA%\ParvazDM\parvaz.db</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParvazDM", "parvaz.db");

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_connection is not null) return;
            var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await ExecAsync(conn, "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;", ct).ConfigureAwait(false);
            await ExecAsync(conn, """
                CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS downloads (
                    id TEXT PRIMARY KEY,
                    url TEXT NOT NULL,
                    referrer TEXT,
                    file_name TEXT NOT NULL,
                    directory TEXT NOT NULL,
                    use_category_folder INTEGER NOT NULL,
                    is_resolved INTEGER NOT NULL,
                    total_bytes INTEGER NOT NULL,
                    downloaded_bytes INTEGER NOT NULL,
                    status INTEGER NOT NULL,
                    priority INTEGER NOT NULL,
                    queue_order INTEGER NOT NULL,
                    category INTEGER NOT NULL,
                    connections INTEGER NOT NULL,
                    supports_range INTEGER NOT NULL,
                    etag TEXT,
                    last_modified TEXT,
                    url_replaced INTEGER NOT NULL,
                    notice INTEGER NOT NULL,
                    created_at INTEGER NOT NULL,
                    completed_at INTEGER,
                    error_kind INTEGER NOT NULL,
                    error_message TEXT,
                    http_status INTEGER,
                    hash_kind INTEGER NOT NULL,
                    expected_hash TEXT,
                    actual_hash TEXT,
                    kind INTEGER NOT NULL DEFAULT 0,
                    media_format TEXT,
                    media_audio TEXT,
                    media_subs TEXT,
                    media_title TEXT,
                    thumbnail TEXT
                );
                CREATE INDEX IF NOT EXISTS ix_downloads_queue ON downloads(status, priority DESC, queue_order);
                CREATE TABLE IF NOT EXISTS segments (
                    download_id TEXT NOT NULL REFERENCES downloads(id) ON DELETE CASCADE,
                    idx INTEGER NOT NULL,
                    start INTEGER NOT NULL,
                    end_pos INTEGER NOT NULL,
                    committed INTEGER NOT NULL,
                    PRIMARY KEY (download_id, idx)
                );
                CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                """, ct).ConfigureAwait(false);

            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "INSERT INTO meta(key, value) VALUES('schema', $v) ON CONFLICT(key) DO NOTHING;";
                cmd.Parameters.AddWithValue("$v", SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            _connection = conn;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task SaveAsync(DownloadItem item, IReadOnlyList<SegmentSnapshot> segments, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var conn = Connection;
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO downloads(id, url, referrer, file_name, directory, use_category_folder, is_resolved, total_bytes,
                        downloaded_bytes, status, priority, queue_order, category, connections, supports_range, etag, last_modified,
                        url_replaced, notice, created_at, completed_at, error_kind, error_message, http_status, hash_kind, expected_hash, actual_hash,
                        kind, media_format, media_audio, media_subs, media_title, thumbnail)
                    VALUES($id, $url, $ref, $fn, $dir, $ucf, $res, $tb, $db, $st, $pr, $qo, $cat, $con, $sr, $et, $lm, $ur, $no, $ca, $co, $ek, $em, $hs, $hk, $eh, $ah, $kind, $mf, $ma, $ms, $mt, $th)
                    ON CONFLICT(id) DO UPDATE SET url=$url, referrer=$ref, file_name=$fn, directory=$dir, use_category_folder=$ucf,
                        is_resolved=$res, total_bytes=$tb, downloaded_bytes=$db, status=$st, priority=$pr, queue_order=$qo, category=$cat,
                        connections=$con, supports_range=$sr, etag=$et, last_modified=$lm, url_replaced=$ur, notice=$no, completed_at=$co,
                        error_kind=$ek, error_message=$em, http_status=$hs, hash_kind=$hk, expected_hash=$eh, actual_hash=$ah,
                        media_format=$mf, media_audio=$ma, media_subs=$ms, media_title=$mt, thumbnail=$th;
                    """;
                var p = cmd.Parameters;
                p.AddWithValue("$id", item.Id.ToString("N"));
                p.AddWithValue("$url", item.Url);
                p.AddWithValue("$ref", (object?)item.Referrer ?? DBNull.Value);
                p.AddWithValue("$fn", item.FileName);
                p.AddWithValue("$dir", item.Directory);
                p.AddWithValue("$ucf", item.UseCategoryFolder ? 1 : 0);
                p.AddWithValue("$res", item.IsResolved ? 1 : 0);
                p.AddWithValue("$tb", item.TotalBytes);
                p.AddWithValue("$db", segments.Count > 0 ? segments.Sum(s => s.Committed) : item.DownloadedBytes);
                p.AddWithValue("$st", (int)item.Status);
                p.AddWithValue("$pr", (int)item.Priority);
                p.AddWithValue("$qo", item.QueueOrder);
                p.AddWithValue("$cat", (int)item.Category);
                p.AddWithValue("$con", item.Connections);
                p.AddWithValue("$sr", item.SupportsRange ? 1 : 0);
                p.AddWithValue("$et", (object?)item.ETag ?? DBNull.Value);
                p.AddWithValue("$lm", (object?)item.LastModified ?? DBNull.Value);
                p.AddWithValue("$ur", item.UrlReplaced ? 1 : 0);
                p.AddWithValue("$no", (int)item.Notice);
                p.AddWithValue("$ca", item.CreatedAt.ToUnixTimeMilliseconds());
                p.AddWithValue("$co", item.CompletedAt is { } c ? c.ToUnixTimeMilliseconds() : DBNull.Value);
                p.AddWithValue("$ek", (int)item.ErrorKind);
                p.AddWithValue("$em", (object?)item.ErrorMessage ?? DBNull.Value);
                p.AddWithValue("$hs", (object?)item.HttpStatusCode ?? DBNull.Value);
                p.AddWithValue("$hk", (int)item.HashKind);
                p.AddWithValue("$eh", (object?)item.ExpectedHash ?? DBNull.Value);
                p.AddWithValue("$ah", (object?)item.ActualHash ?? DBNull.Value);
                p.AddWithValue("$kind", (int)item.Kind);
                p.AddWithValue("$mf", (object?)item.MediaFormat ?? DBNull.Value);
                p.AddWithValue("$ma", (object?)item.MediaAudioFormat ?? DBNull.Value);
                p.AddWithValue("$ms", (object?)item.MediaSubtitles ?? DBNull.Value);
                p.AddWithValue("$mt", (object?)item.MediaTitle ?? DBNull.Value);
                p.AddWithValue("$th", (object?)item.ThumbnailUrl ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM segments WHERE download_id = $id;";
                del.Parameters.AddWithValue("$id", item.Id.ToString("N"));
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (segments.Count > 0)
            {
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO segments(download_id, idx, start, end_pos, committed) VALUES($id, $i, $s, $e, $c);";
                var pid = ins.Parameters.Add("$id", SqliteType.Text);
                var pi = ins.Parameters.Add("$i", SqliteType.Integer);
                var ps = ins.Parameters.Add("$s", SqliteType.Integer);
                var pe = ins.Parameters.Add("$e", SqliteType.Integer);
                var pc = ins.Parameters.Add("$c", SqliteType.Integer);
                pid.Value = item.Id.ToString("N");
                foreach (var s in segments)
                {
                    pi.Value = s.Index;
                    ps.Value = s.Start;
                    pe.Value = s.End;
                    pc.Value = s.Committed;
                    await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task SaveAsync(DownloadItem item, CancellationToken ct = default) => SaveAsync(item, item.SnapshotSegments(), ct);

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var cmd = Connection.CreateCommand();
            cmd.CommandText = "DELETE FROM downloads WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id.ToString("N"));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<List<DownloadItem>> LoadAllAsync(CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var conn = Connection;
            var items = new Dictionary<string, DownloadItem>(StringComparer.Ordinal);
            var order = new List<DownloadItem>();

            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM downloads ORDER BY queue_order;";
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    var item = new DownloadItem
                    {
                        Id = Guid.ParseExact(r.GetString(r.GetOrdinal("id")), "N"),
                        Url = r.GetString(r.GetOrdinal("url")),
                        Referrer = NullableString(r, "referrer"),
                        FileName = r.GetString(r.GetOrdinal("file_name")),
                        Directory = r.GetString(r.GetOrdinal("directory")),
                        UseCategoryFolder = r.GetInt64(r.GetOrdinal("use_category_folder")) != 0,
                        IsResolved = r.GetInt64(r.GetOrdinal("is_resolved")) != 0,
                        TotalBytes = r.GetInt64(r.GetOrdinal("total_bytes")),
                        DownloadedBytes = r.GetInt64(r.GetOrdinal("downloaded_bytes")),
                        Status = (DownloadStatus)r.GetInt32(r.GetOrdinal("status")),
                        Priority = (DownloadPriority)r.GetInt32(r.GetOrdinal("priority")),
                        QueueOrder = r.GetInt64(r.GetOrdinal("queue_order")),
                        Category = (FileCategory)r.GetInt32(r.GetOrdinal("category")),
                        Connections = r.GetInt32(r.GetOrdinal("connections")),
                        SupportsRange = r.GetInt64(r.GetOrdinal("supports_range")) != 0,
                        ETag = NullableString(r, "etag"),
                        LastModified = NullableString(r, "last_modified"),
                        UrlReplaced = r.GetInt64(r.GetOrdinal("url_replaced")) != 0,
                        Notice = (DownloadNotice)r.GetInt32(r.GetOrdinal("notice")),
                        CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("created_at"))),
                        CompletedAt = r.IsDBNull(r.GetOrdinal("completed_at")) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("completed_at"))),
                        ErrorKind = (DownloadErrorKind)r.GetInt32(r.GetOrdinal("error_kind")),
                        ErrorMessage = NullableString(r, "error_message"),
                        HttpStatusCode = r.IsDBNull(r.GetOrdinal("http_status")) ? null : r.GetInt32(r.GetOrdinal("http_status")),
                        HashKind = (HashKind)r.GetInt32(r.GetOrdinal("hash_kind")),
                        ExpectedHash = NullableString(r, "expected_hash"),
                        ActualHash = NullableString(r, "actual_hash"),
                        Kind = (DownloadKind)r.GetInt32(r.GetOrdinal("kind")),
                        MediaFormat = NullableString(r, "media_format"),
                        MediaAudioFormat = NullableString(r, "media_audio"),
                        MediaSubtitles = NullableString(r, "media_subs"),
                        MediaTitle = NullableString(r, "media_title"),
                        ThumbnailUrl = NullableString(r, "thumbnail"),
                    };
                    items[r.GetString(r.GetOrdinal("id"))] = item;
                    order.Add(item);
                }
            }

            var segs = new Dictionary<string, List<Segment>>(StringComparer.Ordinal);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT download_id, idx, start, end_pos, committed FROM segments;";
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    string id = r.GetString(0);
                    if (!segs.TryGetValue(id, out var list)) segs[id] = list = [];
                    list.Add(new Segment(r.GetInt32(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
                }
            }
            foreach (var (id, list) in segs)
                if (items.TryGetValue(id, out var item)) item.SetSegments(list);

            return order;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<string?> GetSettingAsync(string key, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var cmd = Connection.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $k;";
            cmd.Parameters.AddWithValue("$k", key);
            return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task SetSettingAsync(string key, string value, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var cmd = Connection.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v;";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private SqliteConnection Connection => _connection ?? throw new InvalidOperationException("Call InitializeAsync first.");

    private static string? NullableString(SqliteDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    private static async Task ExecAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is not null)
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
                _connection = null;
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }
}
