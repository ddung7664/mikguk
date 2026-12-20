// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Mikguk.Core.Serialization;

namespace Mikguk.Core.Inference;

public interface ILlmClient
{
    Task<ChatCompletionResult> ChatAsync(ChatCompletionRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default);
}

public sealed record ChatCompletionResult(
    string Text,
    string? ModelId,
    int LatencyMs,
    int? PromptTokens,
    int? CompletionTokens,
    IReadOnlyList<ChatToolCall> ToolCalls,
    ChatCompletionResponse Raw);

/// <summary>
/// OpenAI 호환 `/v1/chat/completions` HTTP 클라이언트 (AOT 호환 JSON 소스 생성기 사용).
/// </summary>
public sealed class LlmClient : ILlmClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _baseUrl;
    private readonly string _apiKey;

    public LlmClient(
        string baseUrl = "http://localhost:1234/v1",
        string apiKey = "lm-studio",
        TimeSpan? timeout = null,
        HttpClient? httpClient = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(120) };
    }

    public async Task<ChatCompletionResult> ChatAsync(ChatCompletionRequest request, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(request, MikgukJsonContext.Default.ChatCompletionRequest);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(_apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        var sw = Stopwatch.StartNew();
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        sw.Stop();

        var parsed = JsonSerializer.Deserialize(body, MikgukJsonContext.Default.ChatCompletionResponse)
            ?? new ChatCompletionResponse();

        var firstMsg = parsed.FirstMessage;
        var toolCalls = firstMsg?.ToolCalls ?? [];

        return new ChatCompletionResult(
            Text: parsed.FirstText.Trim(),
            ModelId: parsed.Model ?? request.Model,
            LatencyMs: (int)sw.ElapsedMilliseconds,
            PromptTokens: parsed.Usage?.PromptTokens,
            CompletionTokens: parsed.Usage?.CompletionTokens,
            ToolCalls: toolCalls,
            Raw: parsed);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/models");
        if (!string.IsNullOrEmpty(_apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var parsed = JsonSerializer.Deserialize(body, MikgukJsonContext.Default.ModelsResponse);
        return parsed?.Data.Select(m => m.Id).Where(id => !string.IsNullOrEmpty(id)).ToList() ?? [];
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
