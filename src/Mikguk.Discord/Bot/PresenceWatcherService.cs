// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mikguk.Core.Inference;
using Mikguk.Discord.Engine;
using Mikguk.Discord.Memory;
using Mikguk.Discord.Routing;
using NetCord;
using NetCord.Gateway;

namespace Mikguk.Discord.Bot;

/// <summary>
/// 원본 `bot.py` `_sync_presence` / `_presence_watcher`와 동일한 4단계 디스코드 상태메시지 동기화 워커.
/// - UNLOADED  (DND):    "휴식 중 💤 | 모델 언로드됨"
/// - CALL_ONLY (Idle):   "호출 대기 중 | @멘션·별명으로 불러주세요 ♪"
/// - ACTIVE    (Online): "활성 중 ♪ | 대화 참여 중"
/// - STANDBY   (Idle):   "대기 중 | @멘션으로 불러주세요 ♪"
/// </summary>
public sealed class PresenceWatcherService(
    GatewayClient gateway,
    DiscordMikgukEngine engine,
    ChannelSessionManager router,
    UserMemoryManager memory,
    LlamaRouterController llamaRouter,
    ILogger<PresenceWatcherService> logger) : BackgroundService
{
    private string? _lastState;
    private bool _llmUnloaded;
    private bool _ready;
    private int _tick;

    public bool IsLlmUnloaded => _llmUnloaded;

    public void RefreshWakewords() => LoadDynamicWakewords();

    public void MarkReady()
    {
        _ready = true;
        _lastState = null;
        LoadDynamicWakewords();
        _ = Task.Run(async () =>
        {
            await RefreshLlmOnlineAsync(CancellationToken.None);
            await SyncPresenceAsync(CancellationToken.None);
        });
    }

    public void TriggerSync(bool refreshLlm = false)
    {
        if (!_ready) return;
        _ = Task.Run(async () =>
        {
            if (refreshLlm)
                await RefreshLlmOnlineAsync(CancellationToken.None).ConfigureAwait(false);
            await SyncPresenceAsync(CancellationToken.None).ConfigureAwait(false);
        });
    }

    public async Task<bool> RefreshLlmOnlineNowAsync(CancellationToken ct = default)
    {
        await RefreshLlmOnlineAsync(ct).ConfigureAwait(false);
        if (_ready)
            await SyncPresenceAsync(ct).ConfigureAwait(false);
        return !_llmUnloaded;
    }

    private void LoadDynamicWakewords()
    {
        try
        {
            var selfLock = memory.GetSelfLock();
            selfLock.Wait();
            try
            {
                var imprinted = memory.GetImprintedGlobalNicknamesUnlocked();
                if (imprinted.Count > 0)
                    router.SetExtraWakewords(imprinted);
            }
            finally { selfLock.Release(); }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "동적 웨이크워드 로드 실패");
        }
    }

    private async Task RefreshLlmOnlineAsync(CancellationToken ct)
    {
        if (!engine.PoweredOn)
        {
            _llmUnloaded = true;
            return;
        }

        try
        {
            _llmUnloaded = !await llamaRouter.IsModelLoadedAsync(engine.ModelId, ct).ConfigureAwait(false);
        }
        catch
        {
            _llmUnloaded = true;
        }
    }

    private async Task SyncPresenceAsync(CancellationToken ct)
    {
        string targetState;
        if (!engine.PoweredOn || _llmUnloaded)
            targetState = "UNLOADED";
        else if (router.StrictCallOnly)
            targetState = "CALL_ONLY";
        else
            targetState = router.GetActiveChannelCount() > 0 ? "ACTIVE" : "STANDBY";

        if (targetState == _lastState)
            return;

        var (status, text) = targetState switch
        {
            "UNLOADED" => (UserStatusType.DoNotDisturb, "휴식 중 💤 | 모델 언로드됨"),
            "CALL_ONLY" => (UserStatusType.Idle, "호출 대기 중 | @멘션·별명으로 불러주세요 ♪"),
            "ACTIVE" => (UserStatusType.Online, "활성 중 ♪ | 대화 참여 중"),
            _ => (UserStatusType.Idle, "대기 중 | @멘션으로 불러주세요 ♪"),
        };

        try
        {
            var presence = new PresenceProperties(status)
            {
                Activities =
                [
                    new UserActivityProperties(text, UserActivityType.Custom) { State = text },
                ],
            };
            await gateway.UpdatePresenceAsync(presence, cancellationToken: ct).ConfigureAwait(false);
            _lastState = targetState;
            logger.LogInformation("상태메시지 갱신: [{State}] {Text}", targetState, text);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "상태메시지 갱신 실패 ({State})", targetState);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            if (!_ready) continue;
            _tick++;
            if (_tick % 6 == 0)
                await RefreshLlmOnlineAsync(stoppingToken).ConfigureAwait(false);
            await SyncPresenceAsync(stoppingToken).ConfigureAwait(false);
        }
    }
}
