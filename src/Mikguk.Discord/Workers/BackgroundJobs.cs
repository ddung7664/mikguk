// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Mikguk.Core.Inference;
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
    SemaphoreSlim? llmLock = null) : BackgroundService
{
    private readonly Channel<SummaryJob> _summaryChannel = Channel.CreateBounded<SummaryJob>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });

    private readonly Channel<WeatherRefreshJob> _weatherChannel = Channel.CreateBounded<WeatherRefreshJob>(
        new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest });

    public bool EnqueueSummary(SummaryJob job) => _summaryChannel.Writer.TryWrite(job);
    public bool EnqueueWeatherRefresh(WeatherRefreshJob job) => _weatherChannel.Writer.TryWrite(job);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var summaryTask = ProcessSummariesAsync(stoppingToken);
        var weatherTask = ProcessWeatherAsync(stoppingToken);
        await Task.WhenAll(summaryTask, weatherTask).ConfigureAwait(false);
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
}
