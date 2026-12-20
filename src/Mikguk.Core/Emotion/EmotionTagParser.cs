// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;

namespace Mikguk.Core.Emotion;

/// <summary>
/// 미쿠 응답의 선행 감정 태그(`[태그]`) 파싱 및 챗봇 UI용 제거 유틸리티.
/// </summary>
public static partial class EmotionTagParser
{
    public static readonly IReadOnlyList<string> DefaultTags =
    [
        "기쁨", "장난", "부끄러움", "진지", "놀람",
        "응원", "위로", "평온", "삐짐", "걱정", "슬픔"
    ];

    [GeneratedRegex(@"^\s*\[([^\[\]]+)\]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingTagRegex();

    [GeneratedRegex(@"\s*\[([^\[\]]+)\]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex InlineTagRegex();

    [GeneratedRegex(@"[ \t]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    public static (string? Tag, string CleanText) Parse(
        string? text,
        IReadOnlyCollection<string>? allowedTags = null)
    {
        if (string.IsNullOrEmpty(text))
            return (null, text ?? string.Empty);

        var match = LeadingTagRegex().Match(text);
        if (!match.Success)
            return (null, text);

        var tag = match.Groups[1].Value.Trim();
        if (allowedTags is not null && !allowedTags.Contains(tag))
            return (null, text);

        var cleanText = text[match.Length..].TrimStart();
        if (allowedTags is { Count: > 0 })
        {
            var allowedSet = allowedTags as HashSet<string> ?? [.. allowedTags];
            cleanText = InlineTagRegex().Replace(cleanText, m =>
            {
                var inner = m.Groups[1].Value.Trim();
                return allowedSet.Contains(inner) ? " " : m.Value;
            });
            cleanText = MultiSpaceRegex().Replace(cleanText, " ").Trim();
        }

        return (tag, cleanText);
    }

    public static string Strip(
        string? text,
        IReadOnlyCollection<string>? allowedTags = null)
    {
        var (_, cleanText) = Parse(text, allowedTags);
        return cleanText;
    }
}
