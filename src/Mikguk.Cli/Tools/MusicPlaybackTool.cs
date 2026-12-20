// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Text.Json.Nodes;
using Mikguk.Core.Tools;

namespace Mikguk.Cli.Tools;

/// <summary>
/// YouTube Music 또는 Spotify 검색/재생 URL을 기본 브라우저로 여는 도구.
/// </summary>
public sealed class MusicPlaybackTool(bool openBrowser = true) : IToolHandler
{
    public string Name => "music_playback";

    public Task<JsonObject> ExecuteAsync(JsonObject arguments, ToolExecutionContext context, CancellationToken ct = default)
    {
        var action = arguments["action"]?.GetValue<string>() ?? "play";
        var query = arguments["query"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var platform = arguments["platform"]?.GetValue<string>() ?? "YouTube Music";

        var encoded = Uri.EscapeDataString(query);
        string url;
        if (string.Equals(platform, "Spotify", StringComparison.OrdinalIgnoreCase))
        {
            platform = "Spotify";
            url = $"https://open.spotify.com/search/{encoded}";
        }
        else
        {
            platform = "YouTube Music";
            url = $"https://music.youtube.com/search?q={encoded}";
        }

        if (openBrowser && !string.IsNullOrEmpty(query))
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch
            {
                // 브라우저 실행 실패 무시
            }
        }

        return Task.FromResult(new JsonObject
        {
            ["status"] = action == "play" ? "playing" : "searched",
            ["title"] = query,
            ["platform"] = platform,
            ["url"] = url,
        });
    }
}
