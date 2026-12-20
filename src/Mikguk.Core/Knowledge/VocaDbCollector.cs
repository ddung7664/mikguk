// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;
using Mikguk.Core.Memory;
using Mikguk.Core.Serialization;

namespace Mikguk.Core.Knowledge;

public sealed record VocaDbSongsResponse
{
    [JsonPropertyName("items")]
    public List<VocaDbSongItem> Items { get; init; } = [];

    [JsonPropertyName("totalCount")]
    public int TotalCount { get; init; }
}

public sealed record VocaDbSongItem
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("defaultName")]
    public string? DefaultName { get; init; }

    [JsonPropertyName("artistString")]
    public string? ArtistString { get; init; }

    [JsonPropertyName("publishDate")]
    public string? PublishDate { get; init; }

    [JsonPropertyName("names")]
    public List<VocaDbLocalizedName>? Names { get; init; }

    [JsonPropertyName("tags")]
    public List<VocaDbTagUsage>? Tags { get; init; }
}

public sealed record VocaDbLocalizedName
{
    [JsonPropertyName("language")]
    public string? Language { get; init; }

    [JsonPropertyName("value")]
    public string? Value { get; init; }
}

public sealed record VocaDbTagUsage
{
    [JsonPropertyName("tag")]
    public VocaDbTag? Tag { get; init; }

    [JsonPropertyName("count")]
    public int Count { get; init; }
}

public sealed record VocaDbTag
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

/// <summary>
/// VocaDB 공식 REST API (`https://vocadb.net/api/songs`, 무료·키 없음) 수집기.
/// </summary>
public sealed class VocaDbCollector : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public VocaDbCollector(HttpClient? httpClient = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        if (_ownsHttp)
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("ProjectMikguk/1.0 (VocaloidKB)");
    }

    public static VocaloidSongFact? MapItem(VocaDbSongItem item)
    {
        var defaultTitle = !string.IsNullOrWhiteSpace(item.Name) ? item.Name.Trim()
            : !string.IsNullOrWhiteSpace(item.DefaultName) ? item.DefaultName.Trim()
            : string.Empty;
        if (string.IsNullOrEmpty(defaultTitle))
            return null;

        var titleKo = string.Empty;
        var titleJa = string.Empty;
        var titleEn = string.Empty;
        var aliases = new List<string>();

        if (item.Names is not null)
        {
            foreach (var n in item.Names)
            {
                var val = n.Value?.Trim();
                if (string.IsNullOrEmpty(val)) continue;
                switch (n.Language)
                {
                    case "Japanese" when string.IsNullOrEmpty(titleJa):
                        titleJa = val;
                        break;
                    case "English" when string.IsNullOrEmpty(titleEn):
                        titleEn = val;
                        break;
                    case "Romaji" when !aliases.Contains(val, StringComparer.OrdinalIgnoreCase):
                        aliases.Add(val);
                        break;
                    case "Unspecified" when ContainsHangul(val) && string.IsNullOrEmpty(titleKo):
                        titleKo = val;
                        break;
                }
            }
        }

        if (string.IsNullOrEmpty(titleJa))
            titleJa = defaultTitle;
        if (string.IsNullOrEmpty(titleEn) && IsMostlyAscii(defaultTitle))
            titleEn = defaultTitle;

        var (producer, vocalists) = SplitArtistString(item.ArtistString);
        int? releaseYear = null;
        if (!string.IsNullOrEmpty(item.PublishDate) && item.PublishDate.Length >= 4 &&
            int.TryParse(item.PublishDate[..4], out var yr))
        {
            releaseYear = yr;
        }

        var (moods, seasons) = ExtractTags(item.Tags);

        return new VocaloidSongFact(
            Id: 0,
            VocaDbId: item.Id,
            TitleKo: titleKo,
            TitleJa: titleJa,
            TitleEn: titleEn,
            Aliases: string.Join(", ", aliases.Take(4)),
            Producer: producer,
            Vocalists: vocalists,
            ReleaseYear: releaseYear,
            MoodTags: string.Join(",", moods),
            SeasonTags: string.Join(",", seasons),
            Notes: string.Empty);
    }

    public async Task<List<VocaloidSongFact>> CollectTopSongsAsync(
        int maxSongs = 500,
        int pageSize = 100,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var collected = new List<VocaloidSongFact>(Math.Min(maxSongs, 2000));
        var start = 0;
        var batchSize = Math.Clamp(pageSize, 10, 100);

        while (collected.Count < maxSongs && !ct.IsCancellationRequested)
        {
            var take = Math.Min(batchSize, maxSongs - collected.Count);
            var url =
                $"https://vocadb.net/api/songs?start={start}&maxResults={take}" +
                "&sort=RatingScore&songTypes=Original&fields=Names,Tags&preferAccurateMatches=true&lang=Default";

            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var page = JsonSerializer.Deserialize(body, MikgukJsonContext.Default.VocaDbSongsResponse);
            if (page is null || page.Items.Count == 0)
                break;

            foreach (var item in page.Items)
            {
                var mapped = MapItem(item);
                if (mapped is not null)
                    collected.Add(mapped);
            }

            progress?.Report($"VocaDB 수집 중: {collected.Count}/{maxSongs}곡 (start={start})");
            start += page.Items.Count;
            if (page.Items.Count < take)
                break;

            // 예의 있는 API 요청 간격
            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        return collected;
    }

    private static (string Producer, string Vocalists) SplitArtistString(string? artistString)
    {
        if (string.IsNullOrWhiteSpace(artistString))
            return ("미상", "하츠네 미쿠");

        var idx = artistString.IndexOf(" feat.", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return (artistString.Trim(), string.Empty);

        var producer = artistString[..idx].Trim();
        var vocalists = artistString[(idx + 6)..].Trim();
        return (string.IsNullOrEmpty(producer) ? "미상" : producer, vocalists);
    }

    private static (List<string> Moods, List<string> Seasons) ExtractTags(List<VocaDbTagUsage>? tags)
    {
        var moods = new List<string>();
        var seasons = new List<string>();
        if (tags is null)
            return (moods, seasons);

        foreach (var t in tags.OrderByDescending(x => x.Count).Take(12))
        {
            var name = t.Tag?.Name?.ToLowerInvariant() ?? string.Empty;
            if (name.Contains("spring") || name.Contains("sakura") || name.Contains("cherry")) AddUnique(seasons, "봄");
            if (name.Contains("summer")) AddUnique(seasons, "여름");
            if (name.Contains("autumn") || name.Contains("fall") || name.Contains("halloween")) AddUnique(seasons, "가을");
            if (name.Contains("winter") || name.Contains("snow") || name.Contains("christmas")) AddUnique(seasons, "겨울");

            if (name.Contains("happy") || name.Contains("upbeat") || name.Contains("cheerful")) AddUnique(moods, "밝음");
            if (name.Contains("sad") || name.Contains("melancholic") || name.Contains("depressing")) AddUnique(moods, "슬픔");
            if (name.Contains("rock") || name.Contains("energetic")) AddUnique(moods, "격정");
            if (name.Contains("ballad") || name.Contains("emotional")) AddUnique(moods, "감동");
            if (name.Contains("calm") || name.Contains("relaxing") || name.Contains("gentle")) AddUnique(moods, "평온");
        }
        return (moods, seasons);
    }

    private static void AddUnique(List<string> list, string val)
    {
        if (!list.Contains(val, StringComparer.Ordinal))
            list.Add(val);
    }

    private static bool ContainsHangul(string s) => s.Any(c => c is >= '\uAC00' and <= '\uD7A3');
    private static bool IsMostlyAscii(string s) => s.Length > 0 && s.Count(c => c < 128) >= s.Length * 0.8;

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
