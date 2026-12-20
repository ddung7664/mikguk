// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;

namespace Mikguk.Discord.Bot;

/// <summary>
/// 디스코드 메시지 전처리·분할·채널 화이트리스트 유틸리티.
/// </summary>
public static partial class DiscordMessageHelpers
{
    [GeneratedRegex(@"<@!?(\d+)>", RegexOptions.CultureInvariant)]
    private static partial Regex MentionRegex();

    [GeneratedRegex(@"[ \t]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    /// <summary>
    /// 봇 멘션만 제거하고 다른 멤버 멘션은 @닉네임으로 보존한다.
    /// </summary>
    public static string CleanMessageMentions(
        string? rawContent,
        ulong botUserId,
        IReadOnlyDictionary<ulong, string>? mentionMap = null)
    {
        if (string.IsNullOrEmpty(rawContent))
            return string.Empty;

        var cleaned = MentionRegex().Replace(rawContent, match =>
        {
            if (!ulong.TryParse(match.Groups[1].Value, out var uid))
                return string.Empty;
            if (uid == botUserId)
                return string.Empty;
            return mentionMap is not null && mentionMap.TryGetValue(uid, out var name) && !string.IsNullOrWhiteSpace(name)
                ? $"@{name.Trim()}"
                : string.Empty;
        });

        return MultiSpaceRegex().Replace(cleaned, " ").Trim();
    }

    public static HashSet<ulong> ParseAllowedChannels(string? raw)
    {
        var set = new HashSet<ulong>();
        if (string.IsNullOrWhiteSpace(raw))
            return set;

        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ulong.TryParse(part, out var id))
                set.Add(id);
        }
        return set;
    }

    public static List<string> SplitDiscordChunks(string? text, int limit = 1950)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        if (text.Length <= limit)
            return [text];

        var chunks = new List<string>();
        var cur = text;
        while (cur.Length > 0)
        {
            if (cur.Length <= limit)
            {
                chunks.Add(cur);
                break;
            }
            var cut = cur.LastIndexOf('\n', limit - 1, Math.Min(limit, cur.Length));
            if (cut < limit / 2)
                cut = limit;
            chunks.Add(cur[..cut].TrimEnd());
            cur = cur[cut..].TrimStart();
        }
        return chunks;
    }
}
