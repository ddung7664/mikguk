// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json.Nodes;
using Mikguk.Core.Config;
using Mikguk.Core.Memory;

namespace Mikguk.Core.Tools;

public sealed record ToolExecutionContext(
    MemoryRepository? Db = null,
    string CallerLabel = "마스터",
    Action<string>? OnTimerRing = null);

public interface IToolHandler
{
    string Name { get; }
    Task<JsonObject> ExecuteAsync(JsonObject arguments, ToolExecutionContext context, CancellationToken ct = default);
}

/// <summary>
/// `tools.yaml` / `tools_discord.yaml` 화이트리스트 정책 기반 도구 실행 라우터.
/// </summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, IToolHandler> _handlers = new(StringComparer.Ordinal);
    private readonly ToolsPolicy _policy;

    public ToolRegistry(ToolsPolicy policy, IEnumerable<IToolHandler>? handlers = null)
    {
        _policy = policy;
        if (handlers is not null)
        {
            foreach (var h in handlers)
                Register(h);
        }
    }

    public void Register(IToolHandler handler) => _handlers[handler.Name] = handler;

    public async Task<string> ExecuteAsync(
        string name,
        string? rawArgumentsJson,
        ToolExecutionContext context,
        CancellationToken ct = default)
    {
        if (_policy.RequiresApproval(name))
        {
            return new JsonObject
            {
                ["status"] = "approval_required",
                ["tool"] = name,
                ["reason"] = "보안 정책상 허용되지 않아 실행할 수 없는 민감 작업입니다.",
            }.ToJsonString();
        }

        if (!_policy.IsEnabled(name))
        {
            return new JsonObject
            {
                ["status"] = "disabled",
                ["tool"] = name,
                ["reason"] = "허용되지 않았거나 비활성화된 도구입니다.",
            }.ToJsonString();
        }

        if (!_handlers.TryGetValue(name, out var handler))
        {
            return new JsonObject { ["error"] = $"알 수 없는 도구: {name}" }.ToJsonString();
        }

        JsonObject args;
        try
        {
            args = string.IsNullOrWhiteSpace(rawArgumentsJson)
                ? new JsonObject()
                : JsonNode.Parse(rawArgumentsJson) as JsonObject ?? new JsonObject();
        }
        catch
        {
            args = new JsonObject();
        }

        var result = await handler.ExecuteAsync(args, context, ct).ConfigureAwait(false);
        if (name is "web_search" or "weather_news")
            result = Security.SecurityGuard.SanitizeToolOutput(name, result);

        return result.ToJsonString();
    }
}
