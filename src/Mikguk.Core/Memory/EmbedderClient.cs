// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Net.Http.Headers;
using System.Numerics.Tensors;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mikguk.Core.Serialization;

namespace Mikguk.Core.Memory;

public sealed record EmbeddingRequest
{
    [JsonPropertyName("model")]
    public string Model { get; init; } = string.Empty;

    [JsonPropertyName("input")]
    public string Input { get; init; } = string.Empty;
}

public sealed record EmbeddingResponse
{
    [JsonPropertyName("data")]
    public List<EmbeddingItem> Data { get; init; } = [];
}

public sealed record EmbeddingItem
{
    [JsonPropertyName("embedding")]
    public float[] Embedding { get; init; } = [];
}

public interface IEmbedderClient
{
    Task<float[]?> EmbedAsync(string text, CancellationToken ct = default);
    void ResetDiscovery();
}

/// <summary>
/// OpenAI 호환 `/v1/embeddings` 클라이언트 (embed/bge/nomic/kure 자동 탐색, 오프라인 시 null 반환).
/// </summary>
public sealed class EmbedderClient : IEmbedderClient, IDisposable
{
    private static readonly string[] ModelKeywords = ["embed", "bge", "nomic", "kure"];

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly string _configuredModel;
    private string? _resolvedModel;
    private DateTime _nextRetryUtc = DateTime.MinValue;

    public EmbedderClient(
        string baseUrl = "http://localhost:1234/v1",
        string apiKey = "lm-studio",
        string model = "",
        TimeSpan? timeout = null,
        HttpClient? httpClient = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _configuredModel = model.Trim();
        _resolvedModel = null;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(5) };
    }

    public void ResetDiscovery()
    {
        _resolvedModel = null;
        _nextRetryUtc = DateTime.MinValue;
    }

    private async Task<string?> DiscoverModelAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_resolvedModel))
            return _resolvedModel;
        if (DateTime.UtcNow < _nextRetryUtc)
            return null;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/models");
            if (!string.IsNullOrEmpty(_apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var models = JsonSerializer.Deserialize(body, MikgukJsonContext.Default.ModelsResponse);
            if (models is not null)
            {
                if (!string.IsNullOrEmpty(_configuredModel))
                {
                    var match = models.Data.FirstOrDefault(m =>
                        string.Equals(m.Id, _configuredModel, StringComparison.OrdinalIgnoreCase));
                    if (match is not null && string.Equals(match.Status?.Value, "unloaded", StringComparison.OrdinalIgnoreCase))
                    {
                        _nextRetryUtc = DateTime.UtcNow.AddSeconds(30);
                        return null;
                    }
                    _resolvedModel = _configuredModel;
                    return _resolvedModel;
                }

                foreach (var item in models.Data)
                {
                    if (ModelKeywords.Any(k => item.Id.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (string.Equals(item.Status?.Value, "unloaded", StringComparison.OrdinalIgnoreCase))
                            continue;
                        _resolvedModel = item.Id;
                        return _resolvedModel;
                    }
                }
            }
        }
        catch
        {
            // 오프라인 시 30초 후 재시도 (FTS5 검색으로 자동 폴백)
        }

        _nextRetryUtc = DateTime.UtcNow.AddSeconds(30);
        return null;
    }

    public async Task<float[]?> EmbedAsync(string text, CancellationToken ct = default)
    {
        var cleaned = text.Trim();
        if (string.IsNullOrEmpty(cleaned) || DateTime.UtcNow < _nextRetryUtc)
            return null;

        var modelId = await DiscoverModelAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(modelId))
            return null;

        try
        {
            var payload = JsonSerializer.Serialize(
                new EmbeddingRequest { Model = modelId, Input = cleaned },
                MikgukJsonContext.Default.EmbeddingRequest);

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/embeddings")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            if (!string.IsNullOrEmpty(_apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize(body, MikgukJsonContext.Default.EmbeddingResponse);
            if (parsed is null || parsed.Data.Count == 0 || parsed.Data[0].Embedding.Length == 0)
                return null;

            var vec = parsed.Data[0].Embedding;
            var norm = TensorPrimitives.Norm(vec);
            if (norm > 0f)
                TensorPrimitives.Divide(vec, norm, vec);
            return vec;
        }
        catch
        {
            _resolvedModel = null;
            _nextRetryUtc = DateTime.UtcNow.AddSeconds(30);
            return null;
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
