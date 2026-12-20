// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;

namespace Mikguk.Core.Localization;

public sealed record NicknameInfo(
    string Alias,
    int CallCount,
    int Stage,
    string Stance,
    string Reason,
    string AttitudeNote,
    string? LastCalledAt = null,
    int DistinctDays = 0,
    string? LastCalledDate = null);

/// <summary>
/// 한국어 조사 치환, 2계층 별명 태도 프롬프트, 시간대 표현 유틸리티.
/// </summary>
public static partial class KoreanLocalizer
{
    private static readonly (string NoBatchim, string WithBatchim)[] MasterParticlePairs =
    [
        ("께서는", "께서는"),
        ("께서", "께서"),
        ("에게는", "에게는"),
        ("한테는", "한테는"),
        ("에게", "에게"),
        ("한테", "한테"),
        ("으로", "으로"),
        ("로서", "으로서"),
        ("로", "으로"),
        ("라고", "이라고"),
        ("라면", "이라면"),
        ("라는", "이라는"),
        ("라도", "이라도"),
        ("란", "이란"),
        ("라서", "이라서"),
        ("예요", "이에요"),
        ("에요", "이에요"),
        ("시네요", "이시네요"),
        ("잖아요", "이잖아요"),
        ("인가요", "인가요"),
        ("이니까", "이니까"),
        ("니까", "이니까"),
        ("여서", "이어서"),
        ("네요", "이네요"),
        ("죠", "이죠"),
        ("든", "이든"),
        ("야", ""),
        ("는", "은"),
        ("가", "이"),
        ("를", "을"),
        ("와", "과"),
        ("랑", "이랑"),
        ("의", "의"),
        ("도", "도"),
        ("만", "만"),
        ("까지", "까지"),
        ("조차", "조차"),
        ("처럼", "처럼"),
        ("보다", "보다"),
        ("에", "에"),
        ("지", "이지"),
        ("고", "이고"),
        ("면", "이면"),
    ];

    private static readonly Dictionary<string, string> MasterParticleMap =
        MasterParticlePairs.ToDictionary(p => p.NoBatchim, p => p.WithBatchim, StringComparer.Ordinal);

    [GeneratedRegex(
        @"(?:(?<=^)|(?<=[\s""'‘“(,:!?.\[\]~]))마스터(께서는|께서|에게는|한테는|에게|한테|으로|로서|로|라고|라면|라는|라도|란|라서|예요|에요|시네요|잖아요|인가요|이니까|니까|여서|네요|죠|든|야|는|가|를|와|랑|의|도|만|까지|조차|처럼|보다|에|지|고|면)?",
        RegexOptions.CultureInvariant)]
    private static partial Regex MasterParticleRegex();

    [GeneratedRegex(
        @"(?:에서|으로|에게|한테|처럼|보다|까지|부터|마저|조차|이랑|랑|하고|이라|야|아|이|가|을|를|은|는|의|에|로|와|과|도|만)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex KoParticlesRegex();

    [GeneratedRegex(@"[가-힣a-zA-Z0-9_+#]+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    public static bool HasHangulBatchim(string? label)
    {
        if (string.IsNullOrEmpty(label))
            return false;
        var code = label[^1];
        if (code is >= '\uAC00' and <= '\uD7A3')
            return ((code - 0xAC00) % 28) != 0;
        return false;
    }

    public static string LocalizeMasterText(string? text, string? callerLabel = "마스터")
    {
        var label = string.IsNullOrWhiteSpace(callerLabel) ? "마스터" : callerLabel.Trim();
        if (string.IsNullOrEmpty(text) || label == "마스터")
            return text ?? string.Empty;

        var hasBatchim = HasHangulBatchim(label);
        return MasterParticleRegex().Replace(text, m =>
        {
            var suffix = m.Groups[1].Value;
            if (string.IsNullOrEmpty(suffix))
                return label;
            var mapped = hasBatchim && MasterParticleMap.TryGetValue(suffix, out var b) ? b : suffix;
            return $"{label}{mapped}";
        });
    }

    public static string BuildTwoTierNicknameNote(
        string alias,
        NicknameInfo? userNick,
        NicknameInfo? globalNick,
        string callerLabel = "마스터")
    {
        if (userNick is not null && (userNick.CallCount >= 2 || userNick.Stage >= 2))
            return LocalizeMasterText(userNick.AttitudeNote, callerLabel);

        if (globalNick is not null && (globalNick.CallCount >= 2 || globalNick.Stage >= 2))
        {
            if (globalNick.Stance == "dislike")
            {
                return $"'{alias}'는 미쿠가 싫어하는 별명이에요. {callerLabel}까지 그렇게 부르니 [삐짐] 또는 [진지]로 그만 불러달라고 분명히 말하세요.";
            }

            return LocalizeMasterText(
                $"'{alias}'는 미쿠가 이미 알고 있는 별명이에요. 다만 마스터가 이렇게 부르는 건 처음(또는 아직 드문 편)이라 살짝 어색하고 낯설어요. " +
                "절대 모르는 척('그게 뭐예요?') 하지 말고, 별명을 이미 안다는 전제로 '어, 그 별명 어떻게 아셨어요?' 또는 " +
                "'그렇게 부르시니까 좀 어색하네요'처럼 자연스럽게 반응하세요. (단, 누가 처음 지어줬는지 타인 이름은 함부로 발설하지 마세요.)",
                callerLabel);
        }

        return userNick is not null ? LocalizeMasterText(userNick.AttitudeNote, callerLabel) : string.Empty;
    }

    public static string GetCoarseTimePeriod(int hour) => hour switch
    {
        >= 0 and < 5 => "새벽",
        >= 5 and < 7 => "이른 아침",
        >= 7 and < 10 => "아침",
        >= 10 and < 12 => "늦은 오전",
        >= 12 and < 14 => "점심 무렵",
        >= 14 and < 17 => "오후",
        >= 17 and < 19 => "늦은 오후(저녁 무렵)",
        >= 19 and < 22 => "저녁",
        _ => "밤",
    };

    public static string GetWeekdayKo(DayOfWeek dayOfWeek) => dayOfWeek switch
    {
        DayOfWeek.Monday => "월요일",
        DayOfWeek.Tuesday => "화요일",
        DayOfWeek.Wednesday => "수요일",
        DayOfWeek.Thursday => "목요일",
        DayOfWeek.Friday => "금요일",
        DayOfWeek.Saturday => "토요일",
        DayOfWeek.Sunday => "일요일",
        _ => "월요일",
    };

    public static List<string> ExtractSearchTokens(string? query, int maxTokens = 8)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var matches = TokenRegex().Matches(query.Trim());
        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in matches)
        {
            var tok = match.Value;
            var stripped = KoParticlesRegex().Replace(tok, string.Empty);

            if (!string.IsNullOrEmpty(stripped) && stripped != tok && stripped.Length >= 2)
            {
                if (seen.Add(stripped))
                {
                    tokens.Add(stripped);
                    if (tokens.Count >= maxTokens) break;
                }
            }

            if (tok.Length >= 2 && seen.Add(tok))
            {
                tokens.Add(tok);
                if (tokens.Count >= maxTokens) break;
            }
        }

        return tokens;
    }
}
