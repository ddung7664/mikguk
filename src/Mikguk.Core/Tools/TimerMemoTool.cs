// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json.Nodes;
using Mikguk.Core.Security;

namespace Mikguk.Core.Tools;

public sealed class TimerMemoTool : IToolHandler
{
    public string Name => "timer_memo";

    public Task<JsonObject> ExecuteAsync(JsonObject arguments, ToolExecutionContext context, CancellationToken ct = default)
    {
        var action = arguments["action"]?.GetValue<string>() ?? "set_timer";
        var callerLabel = string.IsNullOrWhiteSpace(context.CallerLabel) ? "마스터" : context.CallerLabel.Trim();

        if (action == "set_timer")
        {
            var minutesRaw = 1.0;
            if (arguments["minutes"] is JsonValue mv && mv.TryGetValue<double>(out var d))
                minutesRaw = d;
            var minutes = Math.Clamp(minutesRaw, 0.1, 1440.0);
            var label = SecurityGuard.SanitizeText(arguments["label"]?.GetValue<string>() ?? "타이머", 60).Trim();
            if (string.IsNullOrEmpty(label)) label = "타이머";

            var delay = TimeSpan.FromSeconds(Math.Max(1.0, minutes * 60.0));
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    var msg = $"[알림] '{label}' ({minutes:g}분) 타이머가 끝났어요, {callerLabel}!";
                    if (context.OnTimerRing is not null)
                        context.OnTimerRing(msg);
                    else
                        Console.WriteLine($"\n{msg}");
                }
                catch (OperationCanceledException)
                {
                    // cancelled
                }
            }, ct);

            return Task.FromResult(new JsonObject
            {
                ["status"] = "started",
                ["minutes"] = minutes,
                ["label"] = label,
            });
        }

        if (action == "save_memo")
        {
            var label = SecurityGuard.SanitizeText(arguments["label"]?.GetValue<string>() ?? "메모", 60).Trim();
            if (string.IsNullOrEmpty(label)) label = "메모";
            var content = SecurityGuard.SanitizeText(arguments["content"]?.GetValue<string>() ?? label, 400).Trim();

            var (safeL, _) = SecurityGuard.IsSafeMemoryText(label);
            var (safeC, _) = SecurityGuard.IsSafeMemoryText(content);
            if (!safeL || !safeC)
            {
                context.Db?.RecordEvent("security_memory_blocked",
                    new JsonObject { ["target"] = "memo", ["label"] = label }.ToJsonString());
                return Task.FromResult(new JsonObject
                {
                    ["status"] = "blocked",
                    ["reason"] = "보안 정책상 시스템 지시나 인젝션 형태의 메모는 저장할 수 없습니다.",
                });
            }

            context.Db?.UpsertFact($"memo:{label}", "memo", content);
            return Task.FromResult(new JsonObject
            {
                ["status"] = "saved",
                ["label"] = label,
                ["content"] = content,
            });
        }

        if (action == "list_memos")
        {
            var memos = new JsonArray();
            if (context.Db is not null)
            {
                foreach (var m in context.Db.ListFacts("memo"))
                {
                    var l = m.Key.StartsWith("memo:", StringComparison.Ordinal) ? m.Key[5..] : m.Key;
                    memos.Add((JsonNode)new JsonObject { ["label"] = l, ["content"] = m.Value });
                }
            }
            return Task.FromResult(new JsonObject { ["memos"] = memos });
        }

        return Task.FromResult(new JsonObject { ["error"] = $"지원하지 않는 timer_memo action: {action}" });
    }
}
