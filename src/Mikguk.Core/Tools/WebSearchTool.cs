// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mikguk.Core.Security;

namespace Mikguk.Core.Tools;

public sealed partial class WebSearchTool(IWebSearchProvider provider) : IToolHandler
{
    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "근처", "주변", "원룸촌", "환자가", "먹기", "먹을", "먹기좋은", "좋은",
        "부드러운", "따뜻한", "시원한", "가능한", "추천", "알려줘", "알아봐줘",
        "찾아줘", "있는", "곳", "좀", "수", "것", "같은", "해서", "때",
    };

    [GeneratedRegex(@"[,;\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiQuerySplitRegex();

    public string Name => "web_search";

    public static string ShortenQuery(string query)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('.', ',', '!', '?', '~', '\'', '"'))
            .Where(t => t.Length > 0)
            .ToList();

        if (tokens.Count <= 5)
            return string.Join(' ', tokens);

        var kept = tokens.Where(t => !Stopwords.Contains(t)).ToList();
        if (kept.Count < 2)
            kept = tokens;
        if (kept.Count > 4)
            kept = [kept[0], kept[1], kept[^2], kept[^1]];

        return string.Join(' ', kept);
    }

    public static string NormalizeQuery(string query)
    {
        var primary = MultiQuerySplitRegex().Split(query)
            .Select(s => s.Trim())
            .FirstOrDefault(s => s.Length > 0) ?? query.Trim();
        return ShortenQuery(primary);
    }

    public async Task<JsonObject> ExecuteAsync(JsonObject arguments, ToolExecutionContext context, CancellationToken ct = default)
    {
        var rawQuery = arguments["query"]?.GetValue<string>() ?? string.Empty;
        var cleanQuery = SecurityGuard.SanitizeText(rawQuery, 200).Trim();
        var normQuery = NormalizeQuery(cleanQuery);
        if (string.IsNullOrEmpty(normQuery))
            normQuery = cleanQuery;

        var res = await provider.SearchAsync(normQuery, 5, ct).ConfigureAwait(false);
        var arr = new JsonArray();
        foreach (var item in res.Results)
        {
            arr.Add((JsonNode)new JsonObject
            {
                ["title"] = item.Title,
                ["snippet"] = item.Snippet,
                ["url"] = item.Url,
            });
        }

        var payload = new JsonObject
        {
            ["query"] = res.Query,
            ["provider"] = provider.ProviderName,
            ["results"] = arr,
        };
        if (!string.IsNullOrEmpty(res.Error))
            payload["error"] = res.Error;
        if (arr.Count == 0 && string.IsNullOrEmpty(res.Error))
        {
            payload["notice"] = "검색 결과가 비어 있습니다. 추측해서 가게나 사실을 지어내지 말고, 못 찾았다고 솔직하게 말한 뒤 다른 키워드를 물어보세요.";
        }
        return payload;
    }
}
