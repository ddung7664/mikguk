// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mikguk.Core.Inference;
using Mikguk.Core.Memory;
using Mikguk.Core.Summarization;
using Mikguk.Core.Tools;
using Mikguk.Discord.Memory;

namespace Mikguk.Discord.Workers;

public sealed record SummaryJob(
    string SessionId,
    string UserId,
    string? GuildId,
    string CallerLabel,
    bool IsGuildChannel,
    IReadOnlyList<TranscriptTurn> Transcript,
    int StartIdx);

public sealed record WeatherRefreshJob(
    string UserId,
    string? GuildId,
    bool Force = false);

/// <summary>
/// `Channel<T>` + `BackgroundService` 기반 비동기 요약/날씨 갱신 워커.
/// 종료 시 미처리 요약 작업을 플러시한다.
/// </summary>
public sealed class BackgroundJobsWorker(
    ILlmClient llm,
    UserMemoryManager memory,
    Func<string> modelIdProvider,
    ILogger<BackgroundJobsWorker> logger,
    SemaphoreSlim? llmLock = null,
    Func<int>? activeLiveTurnsProvider = null,
    PostTurnGatewayClient? postTurnGateway = null,
    PostTurnJobQueue? postTurnQueue = null,
    string? rlhfDir = null) : BackgroundService
{
    private readonly Channel<SummaryJob> _summaryChannel = Channel.CreateBounded<SummaryJob>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });

    private readonly Channel<WeatherRefreshJob> _weatherChannel = Channel.CreateBounded<WeatherRefreshJob>(
        new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest });

    private readonly SemaphoreSlim _postTurnSignal = new(0, int.MaxValue);
    private readonly object _dpoFileLock = new();

    public bool EnqueueSummary(SummaryJob job) => _summaryChannel.Writer.TryWrite(job);
    public bool EnqueueWeatherRefresh(WeatherRefreshJob job) => _weatherChannel.Writer.TryWrite(job);

    public bool EnqueuePostTurn(PostTurnJobPayload payload)
    {
        if (postTurnGateway is null || postTurnQueue is null)
            return false;

        try
        {
            postTurnQueue.Enqueue(payload);
            _postTurnSignal.Release();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Post-Turn 큐 적재 실패: {SessionId}", payload.SessionId);
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var summaryTask = ProcessSummariesAsync(stoppingToken);
        var weatherTask = ProcessWeatherAsync(stoppingToken);
        var postTurnTask = ProcessPostTurnsAsync(stoppingToken);
        await Task.WhenAll(summaryTask, weatherTask, postTurnTask).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _summaryChannel.Writer.TryComplete();
        _weatherChannel.Writer.TryComplete();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ProcessSummariesAsync(CancellationToken ct)
    {
        await foreach (var job in _summaryChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                // 실시간 호출 처리 중(live > 0)일 때는 백그라운드 요약이 CPU/추론 슬롯을 양보
                while (activeLiveTurnsProvider?.Invoke() > 0)
                    await Task.Delay(500, ct).ConfigureAwait(false);

                // 락 밖(단일 llmLock으로 직렬화)에서 LLM 요약 요청
                SummaryRequestOutcome outcome;
                if (llmLock is not null)
                    await llmLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    outcome = await SessionSummarizer.RequestSummaryAsync(
                        llm,
                        modelIdProvider(),
                        job.Transcript,
                        job.StartIdx,
                        job.CallerLabel,
                        job.IsGuildChannel,
                        ct).ConfigureAwait(false);
                }
                finally { llmLock?.Release(); }

                if (outcome.Parsed is null)
                    continue;

                // 고정 순서 락 획득 후 빠르게 DB 저장
                var selfLock = memory.GetSelfLock();
                var profileLock = memory.GetProfileLock(job.UserId);
                var guildLock = !string.IsNullOrWhiteSpace(job.GuildId) ? memory.GetGuildSharedLock(job.GuildId) : null;
                var spaceLock = memory.GetSpaceLock(job.UserId, job.GuildId);

                await selfLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await profileLock.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        if (guildLock is not null) await guildLock.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            await spaceLock.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                await SessionSummarizer.StoreSummaryAsync(
                                    db: memory.GetSpaceDb(job.UserId, job.GuildId),
                                    sessionId: job.SessionId,
                                    parsed: outcome.Parsed,
                                    masterCorpus: outcome.MasterCorpus,
                                    injectionDetected: outcome.InjectionDetected,
                                    nextIdx: outcome.NextIdx,
                                    profileDb: memory.GetProfileDb(job.UserId, job.SessionId),
                                    selfDb: memory.GetSelfDb(),
                                    guildSharedDb: !string.IsNullOrWhiteSpace(job.GuildId) ? memory.GetGuildSharedDb(job.GuildId) : null,
                                    isGuildChannel: job.IsGuildChannel,
                                    callerLabel: job.CallerLabel,
                                    ct: ct).ConfigureAwait(false);
                            }
                            finally { spaceLock.Release(); }
                        }
                        finally { guildLock?.Release(); }
                    }
                    finally { profileLock.Release(); }
                }
                finally { selfLock.Release(); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "요약 백그라운드 작업 실패: {SessionId}", job.SessionId);
            }
        }
    }

    private async Task ProcessWeatherAsync(CancellationToken ct)
    {
        using var weatherTool = new WeatherNewsTool();
        await foreach (var job in _weatherChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                string location;
                var spaceLock = memory.GetSpaceLock(job.UserId, job.GuildId);
                await spaceLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var db = memory.GetSpaceDb(job.UserId, job.GuildId);
                    if (!job.Force && db.GetAmbient("weather_summary", 60) is not null)
                        continue;
                    location = db.ExtractLocationHint("서울");
                }
                finally { spaceLock.Release(); }

                var res = await weatherTool.FetchWeatherAsync(location, ct).ConfigureAwait(false);
                var temp = res["temp_c"]?.GetValue<string>();
                if (string.IsNullOrEmpty(temp))
                    continue;

                var locName = res["location"]?.GetValue<string>() ?? location;
                var cond = res["condition"]?.GetValue<string>() ?? "보통";
                var summary = $"현재 {locName} 날씨는 {cond}, 기온은 {temp}°C예요.";

                await spaceLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    memory.GetSpaceDb(job.UserId, job.GuildId).SetAmbient("weather_summary", summary);
                }
                finally { spaceLock.Release(); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "날씨 갱신 백그라운드 작업 실패");
            }
        }
    }

    private async Task ProcessPostTurnsAsync(CancellationToken ct)
    {
        if (postTurnGateway is null || postTurnQueue is null)
            return;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                while (activeLiveTurnsProvider?.Invoke() > 0)
                    await Task.Delay(500, ct).ConfigureAwait(false);

                var queued = postTurnQueue.PeekNext();
                if (queued is null)
                {
                    await _postTurnSignal.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    continue;
                }

                var job = queued.Payload;
                var res = await postTurnGateway.EvaluateAsync(job.CallerLabel, job.UserText, job.AssistantText, ct).ConfigureAwait(false);
                if (res is null)
                {
                    postTurnQueue.MarkAttemptFailed(queued.Id);
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    continue;
                }

                if (!job.InjectionDetected)
                {
                    var profileLock = memory.GetProfileLock(job.UserId);
                    var spaceLock = memory.GetSpaceLock(job.UserId, job.GuildId);
                    await profileLock.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var profileDb = memory.GetProfileDb(job.UserId, job.SessionId);
                        profileDb.ApplyPostTurnEnumAppraisal(
                            res.UserTone,
                            res.Intensity,
                            res.MikuReaction,
                            suppressTrustGain: job.SuppressTrustGain,
                            sessionId: job.SessionId);

                        if (res.Memories is { Count: > 0 })
                        {
                            await spaceLock.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                var spaceDb = memory.GetSpaceDb(job.UserId, job.GuildId);
                                StorePostTurnMemories(spaceDb, profileDb, job, res.Memories);
                            }
                            finally { spaceLock.Release(); }
                        }
                    }
                    finally { profileLock.Release(); }
                }

                if (res.DpoSuspect && !string.IsNullOrWhiteSpace(rlhfDir))
                {
                    AppendDpoSuspect(rlhfDir, job, res);
                }

                postTurnQueue.Complete(queued.Id);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Post-Turn 백그라운드 작업 실패");
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
    }

    private static void StorePostTurnMemories(
        MemoryRepository spaceDb,
        MemoryRepository profileDb,
        PostTurnJobPayload job,
        IReadOnlyList<PostTurnMemoryItem> memories)
    {
        var baseName = job.CallerLabel.EndsWith("님", StringComparison.Ordinal)
            ? job.CallerLabel[..^1].Trim()
            : job.CallerLabel.Trim();

        foreach (var item in memories.Take(3))
        {
            if (item.Confidence < 0.85)
                continue;

            var rawKey = item.Key.Trim().ToLowerInvariant().Replace(' ', '_');
            var val = item.Value.Trim();
            if (string.IsNullOrEmpty(rawKey) || string.IsNullOrEmpty(val))
                continue;

            if (MemoryRepository.IsTemporaryFactText(val))
                continue;

            var cat = item.Type.Trim().ToLowerInvariant() switch
            {
                "profile" => "profile",
                "schedule" => "schedule",
                _ => "master_preference",
            };
            var prefix = cat == "master_preference" ? "master_preference" : cat;
            var key = rawKey.Contains(':', StringComparison.Ordinal) ? rawKey : $"{prefix}:{rawKey}";

            if (!job.IsMaster)
            {
                if (val.Contains("마스터", StringComparison.Ordinal))
                    continue;
                if (!string.IsNullOrEmpty(baseName) && !val.Contains(baseName, StringComparison.Ordinal))
                    val = $"{job.CallerLabel}은(는) {val}";
            }

            if (!SessionSummarizer.IsFactGroundedInMaster(val, job.UserText))
                continue;

            if (spaceDb.UpsertFact(key, cat, val, confidence: Math.Clamp(item.Confidence, 0.85, 1.0), sessionId: job.SessionId))
            {
                if (key.StartsWith("profile:location", StringComparison.Ordinal))
                    profileDb.UpsertFact(key, cat, val, confidence: Math.Clamp(item.Confidence, 0.85, 1.0), sessionId: job.SessionId);
            }
        }
    }

    private void AppendDpoSuspect(string dir, PostTurnJobPayload job, PostTurnGatewayResult res)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var obj = new JsonObject
            {
                ["ts"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                ["log_id"] = job.LogId,
                ["session_id"] = job.SessionId,
                ["user_id"] = job.UserId,
                ["caller_label"] = job.CallerLabel,
                ["user"] = job.UserText,
                ["assistant"] = job.AssistantText,
                ["dpo_reason"] = res.DpoReason ?? string.Empty,
                ["user_tone"] = res.UserTone,
                ["miku_reaction"] = res.MikuReaction,
            };
            var path = Path.Combine(dir, "dpo_suspects.jsonl");
            lock (_dpoFileLock)
            {
                File.AppendAllText(path, obj.ToJsonString() + "\n");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "DPO 의심 로그 기록 실패");
        }
    }
}
