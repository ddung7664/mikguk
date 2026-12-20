// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;
using Mikguk.Core.Config;
using Mikguk.Core.Serialization;

namespace Mikguk.Core.Tools;

public sealed record WebSearchItem
{
    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("snippet")]
    public string Snippet { get; init; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;
}

public sealed record WebSearchResult
{
    [JsonPropertyName("query")]
    public string Query { get; init; } = string.Empty;

    [JsonPropertyName("results")]
    public List<WebSearchItem> Results { get; init; } = [];

    [JsonPropertyName("error")]
    public string? Error { get; init; }
}

public sealed record SearXngResponse
{
    [JsonPropertyName("results")]
    public List<SearXngResultItem> Results { get; init; } = [];
}

public sealed record SearXngResultItem
{
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("content")]
    public string? Content { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }
}

public sealed record GoogleSearchResponse
{
    [JsonPropertyName("items")]
    public List<GoogleSearchItem>? Items { get; init; }
}

public sealed record GoogleSearchItem
{
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("snippet")]
    public string? Snippet { get; init; }

    [JsonPropertyName("link")]
    public string? Link { get; init; }
}

/// <summary>
/// 웹 검색 프로바이더 추상화 (`.env` `SEARCH_PROVIDER=searxng | google | none`).
/// </summary>
public interface IWebSearchProvider
{
    string ProviderName { get; }
    Task<WebSearchResult> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default);
}

public sealed class NullWebSearchProvider : IWebSearchProvider
{
    public string ProviderName => "none";

    public Task<WebSearchResult> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default) =>
        Task.FromResult(new WebSearchResult { Query = query, Results = [], Error = "웹 검색 프로바이더가 비활성화되어 있습니다." });
}

/// <summary>
/// 셀프호스팅 SearXNG (`format=json`) 메타검색 프로바이더.
/// </summary>
public sealed class SearXngSearchProvider : IWebSearchProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _baseUrl;

    public string ProviderName => "searxng";

    public SearXngSearchProvider(string baseUrl, HttpClient? httpClient = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
    }

    public async Task<WebSearchResult> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default)
    {
        try
        {
            var url = $"{_baseUrl}/search?q={Uri.EscapeDataString(query)}&format=json&language=ko";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize(body, MikgukJsonContext.Default.SearXngResponse);
            var items = (parsed?.Results ?? [])
                .Take(maxResults)
                .Select(r => new WebSearchItem
                {
                    Title = r.Title ?? string.Empty,
                    Snippet = r.Content ?? string.Empty,
                    Url = r.Url ?? string.Empty,
                })
                .ToList();
            return new WebSearchResult { Query = query, Results = items };
        }
        catch (Exception ex)
        {
            return new WebSearchResult { Query = query, Results = [], Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

/// <summary>
/// Google Custom Search JSON API 프로바이더 (선택, 일 100회 무료).
/// </summary>
public sealed class GoogleCustomSearchProvider : IWebSearchProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _apiKey;
    private readonly string _cx;

    public string ProviderName => "google";

    public GoogleCustomSearchProvider(string apiKey, string cx, HttpClient? httpClient = null)
    {
        _apiKey = apiKey;
        _cx = cx;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
    }

    public async Task<WebSearchResult> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default)
    {
        try
        {
            var num = Math.Clamp(maxResults, 1, 10);
            var url = $"https://www.googleapis.com/customsearch/v1?key={Uri.EscapeDataString(_apiKey)}&cx={Uri.EscapeDataString(_cx)}&q={Uri.EscapeDataString(query)}&num={num}&hl=ko";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize(body, MikgukJsonContext.Default.GoogleSearchResponse);
            var items = (parsed?.Items ?? [])
                .Take(maxResults)
                .Select(i => new WebSearchItem
                {
                    Title = i.Title ?? string.Empty,
                    Snippet = i.Snippet ?? string.Empty,
                    Url = i.Link ?? string.Empty,
                })
                .ToList();
            return new WebSearchResult { Query = query, Results = items };
        }
        catch (Exception ex)
        {
            return new WebSearchResult { Query = query, Results = [], Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

/// <summary>
/// 1차 검색 프로바이더 실패·빈 결과 시 2차 프로바이더로 자동 폴백한다.
/// </summary>
public sealed class FallbackWebSearchProvider(IWebSearchProvider primary, IWebSearchProvider fallback) : IWebSearchProvider
{
    public string ProviderName => $"{primary.ProviderName}->{fallback.ProviderName}";

    public async Task<WebSearchResult> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default)
    {
        var first = await primary.SearchAsync(query, maxResults, ct).ConfigureAwait(false);
        if (first.Results.Count > 0 && string.IsNullOrEmpty(first.Error))
            return first;

        var second = await fallback.SearchAsync(query, maxResults, ct).ConfigureAwait(false);
        return second.Results.Count > 0 ? second : first;
    }
}

public static class WebSearchProviderFactory
{
    public static IWebSearchProvider CreateFromEnv(IReadOnlyDictionary<string, string> env)
    {
        var provider = EnvLoader.Get(env, "SEARCH_PROVIDER", "none").Trim().ToLowerInvariant();
        var searxUrl = EnvLoader.Get(env, "SEARXNG_BASE_URL");
        var googleKey = EnvLoader.Get(env, "GOOGLE_SEARCH_API_KEY");
        var googleCx = EnvLoader.Get(env, "GOOGLE_SEARCH_CX");
        var hasGoogle = !string.IsNullOrWhiteSpace(googleKey) && !string.IsNullOrWhiteSpace(googleCx);

        return provider switch
        {
            "searxng" when !string.IsNullOrWhiteSpace(searxUrl) && hasGoogle =>
                new FallbackWebSearchProvider(
                    new SearXngSearchProvider(searxUrl),
                    new GoogleCustomSearchProvider(googleKey, googleCx)),
            "searxng" when !string.IsNullOrWhiteSpace(searxUrl) =>
                new SearXngSearchProvider(searxUrl),
            "google" when hasGoogle =>
                new GoogleCustomSearchProvider(googleKey, googleCx),
            _ => new NullWebSearchProvider(),
        };
    }
}
