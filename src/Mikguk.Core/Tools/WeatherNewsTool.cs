// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json.Nodes;
using Mikguk.Core.Security;

namespace Mikguk.Core.Tools;

public sealed class WeatherNewsTool(IWebSearchProvider? searchProvider = null, HttpClient? httpClient = null) : IToolHandler, IDisposable
{
    private readonly HttpClient _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
    private readonly bool _ownsHttp = httpClient is null;

    public string Name => "weather_news";

    public async Task<JsonObject> FetchWeatherAsync(string location = "서울", CancellationToken ct = default)
    {
        var loc = string.IsNullOrWhiteSpace(location) ? "서울" : location.Trim();
        try
        {
            var url = $"https://wttr.in/{Uri.EscapeDataString(loc)}?format=j1&lang=ko";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var data = JsonNode.Parse(body) as JsonObject;
            var curr = (data?["current_condition"] as JsonArray)?[0] as JsonObject;
            var area = (data?["nearest_area"] as JsonArray)?[0] as JsonObject;
            var areaName = ((area?["areaName"] as JsonArray)?[0] as JsonObject)?["value"]?.GetValue<string>() ?? loc;
            var displayLocation = loc.Any(ch => ch is >= '가' and <= '힣') ? loc : areaName;
            var descArr = curr?["lang_ko"] as JsonArray ?? curr?["weatherDesc"] as JsonArray;
            var desc = TranslateConditionToKo((descArr?[0] as JsonObject)?["value"]?.GetValue<string>() ?? string.Empty);

            return new JsonObject
            {
                ["location"] = displayLocation,
                ["condition"] = desc,
                ["temp_c"] = curr?["temp_C"]?.GetValue<string>(),
                ["feels_like_c"] = curr?["FeelsLikeC"]?.GetValue<string>(),
                ["humidity"] = curr?["humidity"]?.GetValue<string>(),
            };
        }
        catch (Exception ex)
        {
            if (searchProvider is not null)
            {
                var tool = new WebSearchTool(searchProvider);
                return await tool.ExecuteAsync(new JsonObject { ["query"] = $"{loc} 오늘 날씨" }, new ToolExecutionContext(), ct).ConfigureAwait(false);
            }
            return new JsonObject { ["location"] = loc, ["error"] = ex.Message };
        }
    }

    public async Task<JsonObject> ExecuteAsync(JsonObject arguments, ToolExecutionContext context, CancellationToken ct = default)
    {
        var reqType = arguments["type"]?.GetValue<string>() ?? "weather";
        var location = SecurityGuard.SanitizeText(arguments["location"]?.GetValue<string>() ?? "서울", 60).Trim();
        var topic = SecurityGuard.SanitizeText(arguments["topic"]?.GetValue<string>() ?? string.Empty, 120).Trim();

        if (reqType == "weather")
            return await FetchWeatherAsync(string.IsNullOrEmpty(location) ? "서울" : location, ct).ConfigureAwait(false);

        var q = string.IsNullOrEmpty(topic) ? "오늘 한국 주요 뉴스" : $"{topic} 최신 뉴스";
        if (searchProvider is not null)
            return await new WebSearchTool(searchProvider).ExecuteAsync(new JsonObject { ["query"] = q }, context, ct).ConfigureAwait(false);

        return new JsonObject { ["query"] = q, ["results"] = new JsonArray(), ["error"] = "뉴스 검색 프로바이더가 설정되지 않았습니다." };
    }

    public static string TranslateConditionToKo(string raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
            return "정보 없음";
        if (text.Any(ch => ch is >= '가' and <= '힣'))
            return text;

        var lower = text.ToLowerInvariant();
        if (lower.Contains("thunder")) return "천둥번개";
        if (lower.Contains("heavy snow")) return "폭설/강한 눈";
        if (lower.Contains("moderate snow")) return "눈";
        if (lower.Contains("light snow") || lower.Contains("snow shower")) return "약한 눈";
        if (lower.Contains("snow")) return "눈";
        if (lower.Contains("light sleet")) return "약한 진눈깨비";
        if (lower.Contains("sleet")) return "진눈깨비";
        if (lower.Contains("freezing")) return "어는 비/진눈깨비";
        if (lower.Contains("heavy rain")) return "강한 비";
        if (lower.Contains("moderate rain")) return "비";
        if (lower.Contains("light rain") || lower.Contains("drizzle")) return "약한 비/이슬비";
        if (lower.Contains("patchy rain") || lower.Contains("rain shower")) return "곳곳에 비";
        if (lower.Contains("rain")) return "비";
        if (lower.Contains("overcast")) return "흐림";
        if (lower.Contains("partly cloudy")) return "구름 조금";
        if (lower.Contains("cloudy")) return "구름 많음";
        if (lower.Contains("mist") || lower.Contains("fog")) return "안개";
        if (lower.Contains("sunny") || lower.Contains("clear")) return "맑음";
        return text;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
