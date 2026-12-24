// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Mikguk.Core.Serialization;

namespace Mikguk.Core.Memory;

public sealed record PostTurnJobPayload
{
    [JsonPropertyName("log_id")]
    public long LogId { get; init; }

    [JsonPropertyName("session_id")]
    public string SessionId { get; init; } = string.Empty;

    [JsonPropertyName("user_id")]
    public string UserId { get; init; } = string.Empty;

    [JsonPropertyName("guild_id")]
    public string? GuildId { get; init; }

    [JsonPropertyName("caller_label")]
    public string CallerLabel { get; init; } = "마스터";

    [JsonPropertyName("is_master")]
    public bool IsMaster { get; init; }

    [JsonPropertyName("is_guild_channel")]
    public bool IsGuildChannel { get; init; }

    [JsonPropertyName("suppress_trust_gain")]
    public bool SuppressTrustGain { get; init; }

    [JsonPropertyName("injection_detected")]
    public bool InjectionDetected { get; init; }

    [JsonPropertyName("user_text")]
    public string UserText { get; init; } = string.Empty;

    [JsonPropertyName("assistant_text")]
    public string AssistantText { get; init; } = string.Empty;

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; init; } = string.Empty;
}

public sealed record QueuedPostTurnJob(long Id, int Attempts, PostTurnJobPayload Payload);

/// <summary>
/// 재시작 시에도 후처리(기억 추출·6축 감정 반영·DPO 의심 태깅)가 유실되지 않도록 보장하는 SQLite 경량 영속 큐.
/// </summary>
public sealed class PostTurnJobQueue : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _sync = new();

    public PostTurnJobQueue(string dbPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        _conn = new SqliteConnection(csb.ToString());
        _conn.Open();

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA busy_timeout = 5000;
            CREATE TABLE IF NOT EXISTS post_turn_jobs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                created_at TEXT NOT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                payload_json TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public long Enqueue(PostTurnJobPayload payload)
    {
        var json = JsonSerializer.Serialize(payload, MikgukJsonContext.Default.PostTurnJobPayload);
        var ts = string.IsNullOrWhiteSpace(payload.CreatedAt)
            ? DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss")
            : payload.CreatedAt;

        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO post_turn_jobs (created_at, attempts, payload_json)
                VALUES ($ts, 0, $json);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$ts", ts);
            cmd.Parameters.AddWithValue("$json", json);
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }

    public QueuedPostTurnJob? PeekNext(int maxAttempts = 3)
    {
        lock (_sync)
        {
            using (var purge = _conn.CreateCommand())
            {
                purge.CommandText = "DELETE FROM post_turn_jobs WHERE attempts >= $max";
                purge.Parameters.AddWithValue("$max", maxAttempts);
                purge.ExecuteNonQuery();
            }

            while (true)
            {
                long id;
                int attempts;
                string json;
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT id, attempts, payload_json FROM post_turn_jobs ORDER BY id ASC LIMIT 1";
                    using var r = cmd.ExecuteReader();
                    if (!r.Read())
                        return null;
                    id = r.GetInt64(0);
                    attempts = r.GetInt32(1);
                    json = r.GetString(2);
                }

                try
                {
                    var payload = JsonSerializer.Deserialize(json, MikgukJsonContext.Default.PostTurnJobPayload);
                    if (payload is not null)
                        return new QueuedPostTurnJob(id, attempts, payload);
                }
                catch
                {
                    // 손상된 행은 즉시 제거하고 다음 작업 조회
                }

                using var del = _conn.CreateCommand();
                del.CommandText = "DELETE FROM post_turn_jobs WHERE id = $id";
                del.Parameters.AddWithValue("$id", id);
                del.ExecuteNonQuery();
            }
        }
    }

    public void MarkAttemptFailed(long id, int maxAttempts = 3)
    {
        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                UPDATE post_turn_jobs SET attempts = attempts + 1 WHERE id = $id;
                DELETE FROM post_turn_jobs WHERE id = $id AND attempts >= $max;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$max", maxAttempts);
            cmd.ExecuteNonQuery();
        }
    }

    public void Complete(long id)
    {
        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM post_turn_jobs WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public int CountPending()
    {
        lock (_sync)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM post_turn_jobs";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _conn.Close();
            SqliteConnection.ClearPool(_conn);
            _conn.Dispose();
        }
    }
}
