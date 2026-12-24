// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using Mikguk.Core.Inference;
using Mikguk.Core.Memory;
using Mikguk.Discord.Engine;
using Mikguk.Discord.Memory;
using Mikguk.Discord.Routing;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace Mikguk.Discord.Bot;

public sealed record BotRuntimeOptions(string MasterDiscordId);

/// <summary>
/// `rocky` 실운영본 기준 슬래시 명령어 9종 (전부 Ephemeral + 장기 작업 Defer 처리):
/// /미쿠상태·/미쿠기억조회는 일반 멤버도 본인 한정 조회 가능, 나머지는 마스터 전용
/// </summary>
public sealed class MikgukSlashCommands(
    DiscordMikgukEngine engine,
    ChannelSessionManager router,
    UserMemoryManager memory,
    LlamaRouterController llamaRouter,
    PresenceWatcherService presenceWatcher,
    IEmbedderClient embedder,
    BotRuntimeOptions options) : ApplicationCommandModule<ApplicationCommandContext>
{
    private bool IsMaster() =>
        !string.IsNullOrWhiteSpace(options.MasterDiscordId) &&
        Context.User.Id.ToString() == options.MasterDiscordId;

    private string? CurrentGuildId =>
        Context.Interaction.GuildId?.ToString() ?? Context.Guild?.Id.ToString();

    private string CurrentScopeName =>
        Context.Guild?.Name ?? (CurrentGuildId is { } gid ? $"서버({gid})" : "DM");

    private Task ReplyEphemeralAsync(string content) =>
        RespondAsync(InteractionCallback.Message(new InteractionMessageProperties
        {
            Content = Truncate(content),
            Flags = MessageFlags.Ephemeral,
        }));

    private Task DeferEphemeralAsync() =>
        RespondAsync(InteractionCallback.DeferredMessage(MessageFlags.Ephemeral));

    private Task ModifyEphemeralAsync(string content) =>
        ModifyResponseAsync(m => m.Content = Truncate(content));

    private Task DenyNotMasterAsync() =>
        ReplyEphemeralAsync("이 명령어는 마스터만 사용할 수 있어요!");

    private static string Truncate(string s, int max = 1940) =>
        s.Length > max ? s[..max] + "\n…" : s;

    private static string DisplayNameOf(User user) =>
        (user as GuildUser)?.Nickname ?? user.GlobalName ?? user.Username;

    [SlashCommand("미쿠상태", "미쿠의 채널 상태와 감정·신뢰도·기억 통계를 조회합니다. (본인 조회 가능 / 타인은 마스터 전용)")]
    public async Task Status([SlashCommandParameter(Description = "조회할 멤버 (생략 시 본인, 타인은 마스터 전용)")] User? member = null)
    {
        var isMaster = IsMaster();
        var target = member ?? Context.User;
        if (!isMaster && target.Id != Context.User.Id)
        {
            await ReplyEphemeralAsync("다른 멤버의 상태는 마스터만 조회할 수 있어요. 본인 정보는 `member`를 비우고 조회해 주세요.");
            return;
        }
        await DeferEphemeralAsync();

        var targetId = target.Id.ToString();
        var guildId = CurrentGuildId;
        var (mode, rem) = router.GetMode(Context.Channel.Id.ToString(), guildId);
        var (profile, stats) = await engine.GetUserStatusSummaryAsync(targetId, guildId);

        var adminLine = isMaster ? $"- 차단 유저: `{memory.ListIgnoredUsers().Count}명`\n" : string.Empty;
        await ModifyEphemeralAsync(
            $"**[{CurrentScopeName}] 미쿠 상태**\n" +
            $"- 전원: {(engine.PoweredOn ? "ON" : "OFF")} | 모델: `{engine.ModelId}`\n" +
            $"- 채널 모드: `{mode}` (전역 호출전용: `{(router.StrictCallOnly ? "ON" : "OFF")}`, 남은 활성: `{rem:0.0}초`, 활성 채널: `{router.GetActiveChannelCount()}`)\n" +
            adminLine +
            $"**[대상 {DisplayNameOf(target)} (`{targetId}`) 관계·기억]**\n" +
            $"- 신뢰도: `{profile.TrustScore:0.0}` | 기분: `{profile.MoodState}` / `{profile.EmotionLabel}` (PAD `{profile.PadValence:0.00}, {profile.PadArousal:0.00}, {profile.PadDominance:0.00}` | EWL `{profile.Energy:0.00}, {profile.Warmth:0.00}, {profile.Playfulness:0.00}` | 단기 `{profile.ShortEmotionLabel}` `{profile.ShortEmotionV:+0.00;-0.00;0.00}`)\n" +
            $"- 에피소드: `{stats.EpisodicMemories}건` | 사실/메모: `{stats.SemanticFacts}건` | 로그: `{stats.RawLogs}건`");
    }

    [SlashCommand("미쿠기억조회", "최근 에피소드·사실 기억 내역을 조회합니다. (본인 조회 가능 / 타인은 마스터 전용)")]
    public async Task Memories(
        [SlashCommandParameter(Description = "조회할 멤버 (생략 시 본인, 타인은 마스터 전용)")] User? member = null,
        [SlashCommandParameter(Description = "표시 개수 (1~15, 기본 5)")] int limit = 5,
        [SlashCommandParameter(Description = "서버 공용 기억 포함 여부 (마스터 전용)")] bool includeShared = true)
    {
        var isMaster = IsMaster();
        var target = member ?? Context.User;
        if (!isMaster && target.Id != Context.User.Id)
        {
            await ReplyEphemeralAsync("다른 멤버의 기억은 마스터만 조회할 수 있어요. 본인 기억은 `member`를 비우고 조회해 주세요.");
            return;
        }
        await DeferEphemeralAsync();

        var effectiveIncludeShared = isMaster && includeShared;
        var targetId = target.Id.ToString();
        var guildId = CurrentGuildId;
        var scope = CurrentScopeName;
        var (episodes, facts, shared) = await engine.GetUserMemoriesDetailAsync(
            targetId, guildId, limit, effectiveIncludeShared);

        var lines = new List<string> { $"**[{scope}] {DisplayNameOf(target)} (`{targetId}`) 기억 조회**" };
        lines.Add($"\n**📖 최근 에피소드 ({episodes.Count}건)**");
        lines.AddRange(episodes.Count > 0
            ? episodes.Select(e => $"- `#{e.Id}` [{(e.CreatedAt.Length >= 16 ? e.CreatedAt[..16].Replace('T', ' ') : e.CreatedAt)} | {e.EmotionTag}] {e.Summary}")
            : ["- 없음"]);

        lines.Add($"\n**📌 저장된 사실·메모 ({facts.Count}건)**");
        lines.AddRange(facts.Count > 0
            ? facts.Select(f => $"- `{f.Category}/{f.Key}`: {f.Value}")
            : ["- 없음"]);

        if (effectiveIncludeShared && guildId is not null)
        {
            lines.Add($"\n**🌐 서버 공용 기억 ({shared.Count}건)**");
            lines.AddRange(shared.Count > 0
                ? shared.Select(s => $"- `#{s.Id}` [{(s.CreatedAt.Length >= 10 ? s.CreatedAt[..10] : s.CreatedAt)}] {s.Summary}")
                : ["- 없음"]);
        }

        await ModifyEphemeralAsync(string.Join('\n', lines));
    }

    [SlashCommand("미쿠기억초기화", "특정 멤버(또는 본인)의 기억 DB를 초기화합니다. (마스터 전용)")]
    public async Task ResetMemory(
        [SlashCommandParameter(Description = "초기화할 대상 멤버 (생략 시 본인)")] User? member = null,
        [SlashCommandParameter(Description = "전역 관계·별명까지 초기화 여부")] bool includeGlobal = false)
    {
        if (!IsMaster()) { await DenyNotMasterAsync(); return; }
        await DeferEphemeralAsync();
        var target = member ?? Context.User;
        var removed = await engine.ResetUserMemoryAsync(target.Id.ToString(), CurrentGuildId, includeGlobal);
        if (removed)
        {
            var extra = includeGlobal ? " (전역 관계·별명 포함)" : "";
            await ModifyEphemeralAsync($"**[{CurrentScopeName}]** {DisplayNameOf(target)} (`{target.Id}`)의 기억 DB{extra}를 초기화했어요.");
        }
        else
        {
            await ModifyEphemeralAsync($"**[{CurrentScopeName}]** {DisplayNameOf(target)} (`{target.Id}`) 공간에는 아직 저장된 기억이 없어요.");
        }
    }

    [SlashCommand("미쿠피드백", "미쿠 응답에 RLHF/DPO 학습용 피드백을 기록합니다. (마스터 전용)")]
    public async Task Feedback(
        [SlashCommandParameter(Description = "good 또는 bad")] string flag,
        [SlashCommandParameter(Description = "메모 (선택)")] string note = "",
        [SlashCommandParameter(Description = "교정 답변 (선택)")] string chosen = "",
        [SlashCommandParameter(Description = "대상 메시지 ID 또는 로그 ID (생략 시 직전 응답)")] string messageId = "")
    {
        if (!IsMaster()) { await DenyNotMasterAsync(); return; }
        var normFlag = flag.Trim().ToLowerInvariant();
        if (normFlag is not ("good" or "bad"))
        {
            await ReplyEphemeralAsync("flag는 `good` 또는 `bad`만 가능합니다.");
            return;
        }

        long logId = -1;
        string? discordMsgId = null;
        var rawTarget = messageId.Trim();
        if (string.IsNullOrEmpty(rawTarget))
        {
            if (engine.TryGetLastBotMessage(Context.Channel.Id.ToString(), out var lastMsgId, out var lastLogId))
            {
                discordMsgId = lastMsgId.ToString();
                logId = lastLogId;
            }
        }
        else if (ulong.TryParse(rawTarget, out var parsedMsgId) && engine.TryGetLogIdByMessage(parsedMsgId, out var mappedLogId))
        {
            discordMsgId = rawTarget;
            logId = mappedLogId;
        }
        else if (long.TryParse(rawTarget, out var rawLogId))
        {
            logId = rawLogId;
        }

        if (logId <= 0)
        {
            await ReplyEphemeralAsync("이 채널에서 최근 미쿠 응답을 찾지 못했어요. `messageId`를 직접 지정해 주세요.");
            return;
        }

        engine.AppendRlhfFeedback(logId, Context.User.Id.ToString(), normFlag, note, chosen, discordMsgId);
        var msgLabel = discordMsgId is not null ? $"메시지 `{discordMsgId}` (로그 `{logId}`)" : $"로그 `{logId}`";
        await ReplyEphemeralAsync($"{msgLabel}에 `{normFlag}` 피드백을 기록했어요.");
    }

    [SlashCommand("미쿠차단", "특정 멤버를 무시(차단)하거나 차단을 해제합니다. (마스터 전용)")]
    public async Task Ignore(
        [SlashCommandParameter(Description = "add, remove, list")] string action = "list",
        [SlashCommandParameter(Description = "대상 멤버 (add/remove 시 지정)")] User? member = null)
    {
        if (!IsMaster()) { await DenyNotMasterAsync(); return; }
        var act = action.Trim().ToLowerInvariant();
        if (act == "add" && member is not null && member.Id.ToString() == options.MasterDiscordId)
        {
            await ReplyEphemeralAsync("마스터 본인은 차단할 수 없어요.");
            return;
        }
        var msg = act switch
        {
            "add" when member is not null =>
                memory.IgnoreUser(member.Id.ToString())
                    ? $"{DisplayNameOf(member)} (`{member.Id}`)를 차단했어요."
                    : $"{DisplayNameOf(member)} (`{member.Id}`)는 이미 차단 상태예요.",
            "remove" when member is not null =>
                memory.UnignoreUser(member.Id.ToString())
                    ? $"{DisplayNameOf(member)} (`{member.Id}`) 차단을 해제했어요."
                    : $"{DisplayNameOf(member)} (`{member.Id}`)는 차단 목록에 없어요.",
            _ => "차단 유저 목록: " + (memory.ListIgnoredUsers() is { Count: > 0 } list ? string.Join(", ", list) : "없음"),
        };
        await ReplyEphemeralAsync(msg);
    }

    private async Task<ModelSwitchResult> ActivateModelAsync(string targetModel)
    {
        engine.ModelSwitching = true;
        await engine.LlmLock.WaitAsync();
        try
        {
            var res = await llamaRouter.SwitchModelAsync(targetModel, engine.ModelId);
            if (res.Success)
            {
                engine.ModelId = res.ActiveModel;
                engine.PoweredOn = true;
                embedder.ResetDiscovery();
            }
            else if (!string.IsNullOrEmpty(res.RolledBackModel))
            {
                engine.ModelId = res.RolledBackModel;
                engine.PoweredOn = true;
            }
            else
            {
                engine.PoweredOn = false;
            }
            return res;
        }
        finally
        {
            engine.LlmLock.Release();
            engine.ModelSwitching = false;
            await presenceWatcher.RefreshLlmOnlineNowAsync();
        }
    }

    [SlashCommand("미쿠전원", "추론 서버(alma)의 미쿠 모델을 적재·언로드하거나 상태를 조회합니다. (마스터 전용)")]
    public async Task Power(
        [SlashCommandParameter(Description = "on, off, 또는 status")] string state = "status",
        [SlashCommandParameter(Description = "적재할 모델 ID (켜기 시 생략하면 현재 설정 모델 사용)")] string model = "")
    {
        if (!IsMaster()) { await DenyNotMasterAsync(); return; }
        var cmd = state.Trim().ToLowerInvariant();
        if (cmd is not ("status" or "상태") && engine.ModelSwitching)
        {
            await ReplyEphemeralAsync("이미 모델 교체가 진행 중이에요. 잠시 후 다시 시도해 주세요.");
            return;
        }
        await DeferEphemeralAsync();

        try
        {
            if (cmd is "status" or "상태")
            {
                var statusBody = await llamaRouter.FormatStatusAsync();
                var stateTxt = engine.PoweredOn ? "활성 가능" : "언로드됨(휴식 중)";
                await ModifyEphemeralAsync($"**현재 봇 대상 모델**: `{engine.ModelId}` ({stateTxt})\n{statusBody}");
                return;
            }

            if (cmd is "on" or "켜기")
            {
                var targetModel = string.IsNullOrWhiteSpace(model) ? engine.ModelId : model.Trim();
                var res = await ActivateModelAsync(targetModel);
                if (!res.Success)
                {
                    await ModifyEphemeralAsync(res.Message);
                    return;
                }

                var unloadedTxt = res.PreviousModels is { Count: > 0 }
                    ? $" (기존 {string.Join(", ", res.PreviousModels.Select(m => $"`{m}`"))} 언로드)"
                    : string.Empty;
                var embedTxt = res.EmbedLoaded && llamaRouter.EmbedModelId is not null
                    ? $" (+ 임베딩 `{llamaRouter.EmbedModelId}` 함께 적재)"
                    : string.Empty;
                var msg = res.AlreadyLoaded
                    ? $"`{res.ActiveModel}` 모델은 이미 적재되어 있어요.{embedTxt} 대화 가능 상태로 전환했습니다!"
                    : $"`{res.ActiveModel}` 모델 적재 완료{unloadedTxt}{embedTxt}! 이제 대화할 수 있어요.";
                await ModifyEphemeralAsync(msg);
                return;
            }

            await engine.LlmLock.WaitAsync();
            try
            {
                var unloaded = await llamaRouter.UnloadChatModelsAsync(includeEmbed: true);
                engine.PoweredOn = false;
                embedder.ResetDiscovery();
                await presenceWatcher.RefreshLlmOnlineNowAsync();
                var msg = unloaded.Count > 0
                    ? $"모델({string.Join(", ", unloaded.Select(m => $"`{m}`"))})을 언로드하고 휴식 상태로 전환했어요."
                    : "이미 적재된 모델이 없어 휴식 상태로 전환했어요.";
                await ModifyEphemeralAsync(msg);
            }
            finally { engine.LlmLock.Release(); }
        }
        catch (Exception ex)
        {
            await ModifyEphemeralAsync($"모델 전원 제어 중 오류가 발생했습니다: `{ex.Message}`");
        }
    }

    [SlashCommand("미쿠모델", "추론 서버의 채팅 모델을 전환하거나 현재 상태를 조회합니다. (마스터 전용)")]
    public async Task SwitchModel([SlashCommandParameter(Description = "pulse, e4b, toggle, 모델 ID 또는 status")] string modelId = "status")
    {
        if (!IsMaster()) { await DenyNotMasterAsync(); return; }
        var raw = modelId.Trim();
        var isStatus = string.IsNullOrEmpty(raw) || raw.Equals("status", StringComparison.OrdinalIgnoreCase);
        if (!isStatus && engine.ModelSwitching)
        {
            await ReplyEphemeralAsync("이미 모델 교체가 진행 중이에요. 잠시 후 다시 시도해 주세요.");
            return;
        }
        await DeferEphemeralAsync();

        try
        {
            if (isStatus)
            {
                var statusBody = await llamaRouter.FormatStatusAsync();
                var stateTxt = engine.PoweredOn ? "활성" : "휴식 중(언로드)";
                await ModifyEphemeralAsync(
                    $"**현재 모델**: `{engine.ModelId}` ({stateTxt})\n" +
                    "**전환 프리셋**: `pulse` → `mikguk-pulse-v3-cream` | `e4b` → `mikguk-e4b-v1-ivory` | `toggle`\n" +
                    "**라우터 상태**\n" + statusBody);
                return;
            }

            const string PulseId = "mikguk-pulse-v3-cream";
            const string E4bId = "mikguk-e4b-v1-ivory";
            var target = raw.ToLowerInvariant() switch
            {
                "pulse" => PulseId,
                "e4b" => E4bId,
                "toggle" => string.Equals(engine.ModelId, PulseId, StringComparison.OrdinalIgnoreCase) ? E4bId : PulseId,
                _ => raw,
            };

            if (string.Equals(target, engine.ModelId, StringComparison.OrdinalIgnoreCase) && engine.PoweredOn)
            {
                await ModifyEphemeralAsync($"이미 `{engine.ModelId}` 모델로 동작 중이에요.");
                return;
            }

            var sw = Stopwatch.StartNew();
            var res = await ActivateModelAsync(target);
            sw.Stop();
            if (!res.Success)
            {
                await ModifyEphemeralAsync(res.Message);
                return;
            }

            var prevTxt = res.PreviousModels is { Count: > 0 }
                ? $" (언로드: {string.Join(", ", res.PreviousModels.Select(m => $"`{m}`"))})"
                : string.Empty;
            var embedTxt = res.EmbedLoaded && llamaRouter.EmbedModelId is not null
                ? $" (+ 임베딩 `{llamaRouter.EmbedModelId}` 함께 적재)"
                : string.Empty;
            await ModifyEphemeralAsync($"`{res.ActiveModel}` 모델 전환 완료 ({(int)sw.Elapsed.TotalSeconds}초){prevTxt}{embedTxt}");
        }
        catch (Exception ex)
        {
            await ModifyEphemeralAsync($"모델 전환 중 오류가 발생했습니다: `{ex.Message}`");
        }
    }

    [SlashCommand("미쿠호출모드", "부를 때(@멘션·답장·이름/별명 호명)만 대답하는 호출 전용 모드를 켜고 끕니다. (마스터 전용)")]
    public async Task CallMode(
        [SlashCommandParameter(Description = "on(호출전용), off(자유참여), 또는 status(현재 상태·별명 확인)")] string mode = "status")
    {
        if (!IsMaster()) { await DenyNotMasterAsync(); return; }
        var m = mode.Trim().ToLowerInvariant();
        if (m is "on" or "true" or "켜기")
        {
            router.SetStrictCallOnly(true);
            presenceWatcher.TriggerSync();
            var wakeTxt = string.Join(", ", router.GetWakewords().Select(w => $"`{w}`"));
            await ReplyEphemeralAsync($"**호출 전용 모드 ON**: 이제 `@멘션`, 미쿠 답장, DM, 또는 호명({wakeTxt})일 때만 대답해요!");
            return;
        }
        if (m is "off" or "false" or "끄기")
        {
            router.SetStrictCallOnly(false);
            presenceWatcher.TriggerSync();
            await ReplyEphemeralAsync("**호출 전용 모드 OFF (자유 참여)**: 한 번 부르면 채널 대화에 함께 참여해요.");
            return;
        }
        var wakes = string.Join(", ", router.GetWakewords().Select(w => $"`{w}`"));
        var curTxt = router.StrictCallOnly ? "ON (부를 때만 대답)" : "OFF (활성 후 자유 참여)";
        await ReplyEphemeralAsync($"**현재 대답 모드**: `{curTxt}`\n**인식 중인 이름/별명**: {wakes}");
    }

    [SlashCommand("미쿠도움말", "미쿠 사용법과 마스터 전용 슬래시 명령어를 안내합니다. (마스터 전용)")]
    public Task Help()
    {
        if (!IsMaster()) return DenyNotMasterAsync();
        return ReplyEphemeralAsync(
            "**미쿠 마스터 명령어 (9종)**\n" +
            "- `/미쿠상태` : 채널 상태 + 멤버 감정·신뢰도·기억 통계 (본인 한정 일반 멤버 가능)\n" +
            "- `/미쿠기억조회` : 최근 에피소드·사실/메모 조회 (본인 한정 일반 멤버 가능, 공용 기억은 마스터 전용)\n" +
            "- `/미쿠기억초기화` : 유저 기억 DB 초기화\n" +
            "- `/미쿠피드백` : RLHF `good`/`bad` 기록\n" +
            "- `/미쿠차단` : 유저 차단/해제/목록\n" +
            "- `/미쿠전원` : `alma` 모델 실제 적재/언로드/상태\n" +
            "- `/미쿠모델` : `alma` 모델 목록 조회·전환 및 롤백\n" +
            "- `/미쿠호출모드` : `CALL_ONLY` 토글\n" +
            "- `/미쿠도움말` : 본 안내");
    }
}
