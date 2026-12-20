// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Text.Json.Nodes;
using Mikguk.Core.Config;
using Mikguk.Core.Tools;

namespace Mikguk.Cli.Tools;

/// <summary>
/// `tools.yaml`의 `allowed_apps` 화이트리스트에 등록된 안전한 로컬 앱만 실행하는 도구.
/// </summary>
public sealed class LocalAppLaunchTool(ToolsPolicy policy) : IToolHandler
{
    public string Name => "whitelisted_app_launch";

    public Task<JsonObject> ExecuteAsync(JsonObject arguments, ToolExecutionContext context, CancellationToken ct = default)
    {
        var appName = arguments["app_name"]?.GetValue<string>()?.Trim() ?? string.Empty;
        if (!policy.AutoExecute.TryGetValue(Name, out var entry) ||
            !entry.AllowedApps.Contains(appName, StringComparer.OrdinalIgnoreCase))
        {
            return Task.FromResult(new JsonObject
            {
                ["status"] = "denied",
                ["reason"] = $"'{appName}'은(는) config/tools.yaml 허용 앱 목록(allowed_apps)에 등록되어 있지 않습니다.",
            });
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = appName, UseShellExecute = true });
            return Task.FromResult(new JsonObject { ["status"] = "launched", ["app"] = appName });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new JsonObject { ["status"] = "error", ["reason"] = $"{ex.GetType().Name}: {ex.Message}" });
        }
    }
}
