// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Mikguk.Core.Serialization;

namespace Mikguk.Core.Inference;

public sealed record RouterLoadResult(
    string Model,
    IReadOnlyList<string> Unloaded,
    bool AlreadyLoaded,
    bool EmbedLoaded);

public sealed record ModelSwitchResult(
    bool Success,
    string ActiveModel,
    string? PreviousModel,
    string Message,
    bool AlreadyLoaded = false,
    bool EmbedLoaded = false,
    IReadOnlyList<string>? PreviousModels = null,
    string? RolledBackModel = null);

/// <summary>
/// llama.cpp 라우터(`/v1/models`, `/models/load`, `/models/unload`) 제어 및 롤백·`active_model.json` 관리기.
/// Python `rocky:/opt/mikguk/discord-bot/bot.py`의 `LlamaRouterController`와 1:1 동등 동작.
/// </summary>
public sealed class LlamaRouterController : IDisposable
{
    private static readonly string[] EmbedKeywords = ["embed", "bge", "nomic", "kure"];

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly string _stateFilePath;
    private readonly string? _embedModelId;

    public LlamaRouterController(
        string baseUrl = "http://localhost:8080/v1",
        string apiKey = "",
        string? stateFilePath = null,
        string? embedModelId = null,
        HttpClient? httpClient = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey.Trim();
        _stateFilePath = stateFilePath ?? Path.Combine(AppContext.BaseDirectory, "active_model.json");
        _embedModelId = string.IsNullOrWhiteSpace(embedModelId) ? null : embedModelId.Trim();
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
    }

    public string? EmbedModelId => _embedModelId;

    private string RouterRootUrl =>
        _baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? _baseUrl[..^3]
            : _baseUrl;

    public static bool IsEmbeddingModel(string modelId)
    {
        foreach (var kw in EmbedKeywords)
        {
            if (modelId.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string NormalizeStatus(ModelItem item) =>
        !string.IsNullOrWhiteSpace(item.Status?.Value)
            ? item.Status.Value.Trim().ToLowerInvariant()
            : "loaded";

    public string? ReadActiveModelState()
    {
        if (!File.Exists(_stateFilePath))
            return null;
        try
        {
            var json = File.ReadAllText(_stateFilePath);
            var state = JsonSerializer.Deserialize(json, MikgukJsonContext.Default.ActiveModelState);
            return string.IsNullOrWhiteSpace(state?.ActiveModel) ? null : state.ActiveModel;
        }
        catch
        {
            return null;
        }
    }

    public void SaveActiveModelState(string modelId)
    {
        var dir = Path.GetDirectoryName(_stateFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var state = new ActiveModelState
        {
            ActiveModel = modelId,
            UpdatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
        };
        var json = JsonSerializer.Serialize(state, MikgukJsonContext.Default.ActiveModelState);
        File.WriteAllText(_stateFilePath, json, Encoding.UTF8);
    }

    public async Task<IReadOnlyList<ModelItem>> ListModelItemsAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/models");
        AddAuth(req);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var parsed = JsonSerializer.Deserialize(body, MikgukJsonContext.Default.ModelsResponse);
        return parsed?.Data ?? [];
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
    {
        var items = await ListModelItemsAsync(ct).ConfigureAwait(false);
        return items.Select(m => m.Id).Where(id => !string.IsNullOrEmpty(id)).ToList();
    }

    public async Task<bool> IsModelLoadedAsync(string modelId, CancellationToken ct = default)
    {
        var items = await ListModelItemsAsync(ct).ConfigureAwait(false);
        var match = items.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return false;
        return string.Equals(NormalizeStatus(match), "loaded", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<bool> LoadModelAsync(string modelId, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new RouterLoadRequest { Model = modelId }, MikgukJsonContext.Default.RouterLoadRequest);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{RouterRootUrl}/models/load")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        AddAuth(req);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> UnloadModelAsync(string modelId, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new RouterLoadRequest { Model = modelId }, MikgukJsonContext.Default.RouterLoadRequest);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{RouterRootUrl}/models/unload")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        AddAuth(req);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public async Task<RouterLoadResult> LoadModelWithEmbedAsync(string targetModel, CancellationToken ct = default)
    {
        var target = targetModel.Trim();
        var models = await ListModelItemsAsync(ct).ConfigureAwait(false);
        var unloaded = new List<string>();
        var alreadyLoaded = false;

        foreach (var m in models)
        {
            if (IsEmbeddingModel(m.Id))
                continue;

            var status = NormalizeStatus(m);
            if (string.Equals(m.Id, target, StringComparison.OrdinalIgnoreCase) && status == "loaded")
            {
                alreadyLoaded = true;
            }
            else if (!string.Equals(m.Id, target, StringComparison.OrdinalIgnoreCase) && status is "loaded" or "loading")
            {
                var unOk = await UnloadModelAsync(m.Id, ct).ConfigureAwait(false);
                if (!unOk)
                    throw new HttpRequestException($"POST /models/unload failed for {m.Id}");
                unloaded.Add(m.Id);
            }
        }

        if (!alreadyLoaded)
        {
            var loaded = await LoadModelAsync(target, ct).ConfigureAwait(false);
            if (!loaded)
                throw new HttpRequestException($"POST /models/load failed for {target}");
        }

        var embedLoaded = false;
        if (_embedModelId is not null)
        {
            var embedMatch = models.FirstOrDefault(m =>
                string.Equals(m.Id, _embedModelId, StringComparison.OrdinalIgnoreCase));
            if (embedMatch is not null && NormalizeStatus(embedMatch) != "loaded")
            {
                var embOk = await LoadModelAsync(_embedModelId, ct).ConfigureAwait(false);
                if (!embOk)
                    throw new HttpRequestException($"POST /models/load failed for {_embedModelId}");
                embedLoaded = true;
            }
        }

        return new RouterLoadResult(target, unloaded, alreadyLoaded, embedLoaded);
    }

    public async Task<IReadOnlyList<string>> UnloadChatModelsAsync(
        string? targetModel = null,
        bool includeEmbed = false,
        CancellationToken ct = default)
    {
        var models = await ListModelItemsAsync(ct).ConfigureAwait(false);
        var targets = models
            .Where(m =>
                !IsEmbeddingModel(m.Id) &&
                NormalizeStatus(m) is "loaded" or "loading" &&
                (string.IsNullOrWhiteSpace(targetModel) || string.Equals(m.Id, targetModel, StringComparison.OrdinalIgnoreCase)))
            .Select(m => m.Id)
            .ToList();

        if (includeEmbed && _embedModelId is not null)
        {
            foreach (var m in models)
            {
                if (string.Equals(m.Id, _embedModelId, StringComparison.OrdinalIgnoreCase) &&
                    NormalizeStatus(m) is "loaded" or "loading" &&
                    !targets.Contains(m.Id, StringComparer.OrdinalIgnoreCase))
                {
                    targets.Add(m.Id);
                }
            }
        }

        if (targets.Count == 0 &&
            !string.IsNullOrWhiteSpace(targetModel) &&
            !models.Any(m => string.Equals(m.Id, targetModel, StringComparison.OrdinalIgnoreCase)))
        {
            targets.Add(targetModel);
        }

        var unloaded = new List<string>();
        foreach (var mid in targets)
        {
            var unOk = await UnloadModelAsync(mid, ct).ConfigureAwait(false);
            if (!unOk)
                throw new HttpRequestException($"POST /models/unload failed for {mid}");
            unloaded.Add(mid);
        }
        return unloaded;
    }

    public async Task<string> FormatStatusAsync(CancellationToken ct = default)
    {
        var models = await ListModelItemsAsync(ct).ConfigureAwait(false);
        if (models.Count == 0)
            return "라우터에 등록된 모델이 없습니다.";

        var lines = models.Select(m =>
        {
            var kind = IsEmbeddingModel(m.Id) ? "임베딩" : "채팅";
            return $"- `{m.Id}` ({kind}): `{NormalizeStatus(m)}`";
        });
        return string.Join('\n', lines);
    }

    public async Task<bool> WaitUntilLoadedAsync(
        string modelId,
        TimeSpan? timeout = null,
        TimeSpan? poll = null,
        CancellationToken ct = default)
    {
        var waitLimit = timeout ?? TimeSpan.FromSeconds(150);
        var pollInterval = poll ?? TimeSpan.FromSeconds(2);
        var deadline = DateTime.UtcNow + (waitLimit > TimeSpan.Zero ? waitLimit : TimeSpan.Zero);

        while (true)
        {
            var models = await ListModelItemsAsync(ct).ConfigureAwait(false);
            foreach (var m in models)
            {
                if (!string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))
                    continue;
                var status = NormalizeStatus(m);
                if (status == "loaded")
                    return true;
                if (status is "failed" or "error")
                    return false;
            }

            if (DateTime.UtcNow >= deadline)
                return false;

            await Task.Delay(pollInterval, ct).ConfigureAwait(false);
        }
    }

    public async Task<ModelSwitchResult> SwitchModelAsync(
        string targetModel,
        string? currentModel = null,
        TimeSpan? waitTimeout = null,
        TimeSpan? pollInterval = null,
        CancellationToken ct = default)
    {
        var target = targetModel.Trim();
        var waitLimit = waitTimeout ?? TimeSpan.FromSeconds(150);
        var models = await ListModelItemsAsync(ct).ConfigureAwait(false);
        if (!models.Any(m => string.Equals(m.Id, target, StringComparison.OrdinalIgnoreCase)))
        {
            return new ModelSwitchResult(
                false,
                currentModel ?? string.Empty,
                currentModel,
                $"라우터에 `{target}` 모델이 등록되어 있지 않아요. alma의 /opt/llama-cpp/models.ini에 섹션을 추가하고 라우터를 재시작해 주세요.");
        }

        var previous = models
            .Where(m =>
                !IsEmbeddingModel(m.Id) &&
                !string.Equals(m.Id, target, StringComparison.OrdinalIgnoreCase) &&
                NormalizeStatus(m) is "loaded" or "loading")
            .Select(m => m.Id)
            .ToList();
        var prevFirst = previous.FirstOrDefault() ?? currentModel;

        try
        {
            var loadRes = await LoadModelWithEmbedAsync(target, ct).ConfigureAwait(false);
            var ready = await WaitUntilLoadedAsync(target, waitLimit, pollInterval, ct).ConfigureAwait(false);
            if (!ready)
                throw new TimeoutException($"'{target}' 적재 확인 시간 초과({(int)waitLimit.TotalSeconds}초)");

            if (loadRes.EmbedLoaded && _embedModelId is not null)
            {
                try
                {
                    await WaitUntilLoadedAsync(_embedModelId, TimeSpan.FromSeconds(30), pollInterval, ct).ConfigureAwait(false);
                }
                catch { /* best effort embed readiness check */ }
            }

            SaveActiveModelState(target);
            var embedTxt = loadRes.EmbedLoaded && _embedModelId is not null
                ? $" (+ 임베딩 `{_embedModelId}` 함께 적재)"
                : string.Empty;
            var msg = loadRes.AlreadyLoaded
                ? $"`{target}` 모델은 이미 적재되어 있어요.{embedTxt}"
                : $"모델을 `{target}`(으)로 전환했습니다.{embedTxt}";
            return new ModelSwitchResult(true, target, prevFirst, msg, loadRes.AlreadyLoaded, loadRes.EmbedLoaded, previous);
        }
        catch (Exception ex)
        {
            string? rolledBack = null;
            if (previous.Count > 0)
            {
                try
                {
                    await LoadModelWithEmbedAsync(previous[0], ct).ConfigureAwait(false);
                    if (await WaitUntilLoadedAsync(previous[0], waitLimit, pollInterval, ct).ConfigureAwait(false))
                        rolledBack = previous[0];
                }
                catch
                {
                    rolledBack = null;
                }
            }

            var rollbackMsg = rolledBack is not null
                ? $"모델 전환 오류({ex.Message}) — 이전 모델 `{rolledBack}`(으)로 롤백했습니다."
                : $"모델 전환 오류: {ex.Message}";
            return new ModelSwitchResult(
                false,
                rolledBack ?? string.Empty,
                prevFirst,
                rollbackMsg,
                PreviousModels: previous,
                RolledBackModel: rolledBack);
        }
    }

    private void AddAuth(HttpRequestMessage req)
    {
        if (!string.IsNullOrEmpty(_apiKey) && !string.Equals(_apiKey, "lm-studio", StringComparison.OrdinalIgnoreCase))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}