// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Mikguk.Core.Inference;

namespace Mikguk.Discord.Memory;

public sealed record ChannelBufferItem(
    string Role,
    string AuthorName,
    string Text,
    DateTime Timestamp,
    string? UserId = null);

/// <summary>
/// 채널별 최근 대화(패시브 관찰 포함)를 유지하고 오래된 맥락을 자동 정리하는 버퍼.
/// </summary>
public sealed class ChannelContextBuffer(int maxLen = 16, double staleTimeoutSec = 14400.0)
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (List<ChannelBufferItem> Items, DateTime LastAt)> _buffers = new(StringComparer.Ordinal);
    private readonly int _maxLen = Math.Max(4, maxLen);
    private readonly TimeSpan _staleTimeout = TimeSpan.FromSeconds(Math.Max(60.0, staleTimeoutSec));

    private static string Key(string channelId, string? guildId) =>
        $"{UserMemoryManager.SafeScopeKey(guildId)}:{channelId}";

    private void PruneIfStaleUnlocked(string key, DateTime now)
    {
        if (_buffers.TryGetValue(key, out var entry) && (now - entry.LastAt) > _staleTimeout)
            _buffers.Remove(key);
    }

    public void Append(
        string channelId,
        string? guildId,
        string role,
        string authorName,
        string text,
        string? userId = null,
        DateTime? now = null)
    {
        var ts = now ?? DateTime.UtcNow;
        var key = Key(channelId, guildId);
        lock (_lock)
        {
            PruneIfStaleUnlocked(key, ts);
            if (!_buffers.TryGetValue(key, out var entry))
            {
                entry = (new List<ChannelBufferItem>(_maxLen), ts);
                _buffers[key] = entry;
            }
            entry.Items.Add(new ChannelBufferItem(role, authorName, text, ts, userId));
            if (entry.Items.Count > _maxLen)
                entry.Items.RemoveRange(0, entry.Items.Count - _maxLen);
            _buffers[key] = (entry.Items, ts);
        }
    }

    public List<ChatMessage> BuildMessages(string channelId, string? guildId, DateTime? now = null)
    {
        var ts = now ?? DateTime.UtcNow;
        var key = Key(channelId, guildId);
        List<ChannelBufferItem> snapshot;
        lock (_lock)
        {
            PruneIfStaleUnlocked(key, ts);
            if (!_buffers.TryGetValue(key, out var entry))
                return [];
            snapshot = [.. entry.Items];
        }

        var messages = new List<ChatMessage>(snapshot.Count);
        foreach (var item in snapshot)
        {
            messages.Add(item.Role == "assistant"
                ? ChatMessage.Text("assistant", item.Text)
                : ChatMessage.Text("user", $"[{item.AuthorName}]: {item.Text}"));
        }
        return messages;
    }

    public void ClearUser(string userId, string? guildId = null)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return;

        var prefix = guildId is null ? null : $"{UserMemoryManager.SafeScopeKey(guildId)}:";
        lock (_lock)
        {
            foreach (var (key, entry) in _buffers)
            {
                if (prefix is not null && !key.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                entry.Items.RemoveAll(item => string.Equals(item.UserId, userId, StringComparison.Ordinal));
            }
        }
    }

    public List<ChannelBufferItem> GetRecentItems(string channelId, string? guildId, int limit = 12, DateTime? now = null)
    {
        var ts = now ?? DateTime.UtcNow;
        var key = Key(channelId, guildId);
        lock (_lock)
        {
            PruneIfStaleUnlocked(key, ts);
            if (!_buffers.TryGetValue(key, out var entry))
                return [];
            return entry.Items.TakeLast(limit).ToList();
        }
    }
}

public sealed record RateLimitResult(bool Allowed, string Reason, double RetryAfterSec);

/// <summary>
/// 유저별 분당 호출 제한(슬라이딩 윈도우) + 채널별 최소 쿨다운 레이트리미터.
/// </summary>
public sealed class UserRateLimiter(int maxPerMinute = 6, double channelCooldownSec = 1.0)
{
    private readonly object _lock = new();
    private readonly int _maxPerMinute = Math.Max(1, maxPerMinute);
    private readonly double _channelCooldownSec = Math.Max(0.0, channelCooldownSec);
    private readonly Dictionary<string, Queue<double>> _userHits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _channelLastAt = new(StringComparer.Ordinal);

    public RateLimitResult CheckAndRecord(string userId, string channelId, double? nowSec = null)
    {
        var now = nowSec ?? MonotonicSeconds();
        lock (_lock)
        {
            if (_channelCooldownSec > 0 && _channelLastAt.TryGetValue(channelId, out var chLast))
            {
                var elapsed = now - chLast;
                if (elapsed < _channelCooldownSec)
                {
                    return new RateLimitResult(false, "channel_cooldown", Math.Round(_channelCooldownSec - elapsed, 2));
                }
            }

            if (!_userHits.TryGetValue(userId, out var queue))
            {
                queue = new Queue<double>();
                _userHits[userId] = queue;
            }
            while (queue.Count > 0 && (now - queue.Peek()) >= 60.0)
                queue.Dequeue();

            if (queue.Count >= _maxPerMinute)
            {
                var retry = Math.Max(0.1, 60.0 - (now - queue.Peek()));
                return new RateLimitResult(false, "user_rate_limit", Math.Round(retry, 1));
            }

            queue.Enqueue(now);
            _channelLastAt[channelId] = now;
            return new RateLimitResult(true, "ok", 0.0);
        }
    }

    private static double MonotonicSeconds() =>
        System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
}
