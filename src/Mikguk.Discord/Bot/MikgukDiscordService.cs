// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Logging;
using Mikguk.Discord.Engine;
using Mikguk.Discord.Memory;
using Mikguk.Discord.Routing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;

namespace Mikguk.Discord.Bot;

/// <summary>
/// NetCord 게이트웨이 이벤트 연동(허용 채널·멘션 정제·디바운스·청크 분할·👍/👎 리액션 피드백).
/// </summary>
public sealed class MikgukDiscordService(
    DiscordMikgukEngine engine,
    ChannelSessionManager router,
    UserMemoryManager memory,
    BotRuntimeOptions options,
    ILogger<MikgukDiscordService> logger,
    HashSet<ulong>? allowedChannels = null,
    int debounceMs = 450,
    PresenceWatcherService? presenceWatcher = null)
{
    private sealed record PendingChannelMsg(Message Msg, string Text, string AuthorDisplay, bool IsDm, bool IsMaster, bool IsGuildOwner, string? GuildName);
    private readonly object _mapLock = new();
    private readonly Dictionary<ulong, List<PendingChannelMsg>> _channelPending = new();
    private readonly Dictionary<ulong, Task> _channelWorkers = new();
    private ulong _botId;

    public void SetBotId(ulong botId) => _botId = botId;

    private static string DisplayNameOf(NetCord.User user) =>
        (user as GuildUser)?.Nickname ?? user.GlobalName ?? user.Username;

    private bool IsMaster(ulong userId) =>
        !string.IsNullOrWhiteSpace(options.MasterDiscordId) &&
        userId.ToString() == options.MasterDiscordId;

    public async ValueTask HandleMessageCreateAsync(Message message, GatewayClient client)
    {
        if (message.Author.IsBot)
            return;

        var isDm = message.GuildId is null;
        if (!isDm && allowedChannels is { Count: > 0 } && !allowedChannels.Contains(message.ChannelId))
            return;

        var authorId = message.Author.Id.ToString();
        if (memory.IsIgnored(authorId))
            return;

        var botId = client.Id;
        if (_botId == 0) _botId = botId;
        var authorDisplay = DisplayNameOf(message.Author);
        var mentionMap = message.MentionedUsers.ToDictionary(u => u.Id, DisplayNameOf);
        var cleanText = DiscordMessageHelpers.CleanMessageMentions(message.Content, botId, mentionMap);

        var mentionsBot = message.MentionedUsers.Any(u => u.Id == botId);
        var mentionsOthers = message.MentionedUsers.Any(u => u.Id != botId);
        var repliesToBot = message.ReferencedMessage?.Author.Id == botId;
        var repliesToOther = message.ReferencedMessage is not null && !repliesToBot;

        if (string.IsNullOrWhiteSpace(cleanText))
        {
            if (mentionsBot || repliesToBot)
                cleanText = "안녕 미쿠, 지금 얘기할 수 있어?";
            else
                return;
        }

        var msgCtx = new MessageContext(
            ChannelId: message.ChannelId.ToString(),
            GuildId: message.GuildId?.ToString(),
            AuthorId: authorId,
            AuthorName: authorDisplay,
            Text: cleanText,
            IsDm: isDm,
            MentionsBot: mentionsBot,
            MentionsOtherUsers: mentionsOthers,
            RepliesToBot: repliesToBot,
            RepliesToOtherUser: repliesToOther);

        var decision = router.Evaluate(msgCtx);
        if (!decision.ShouldRespond)
        {
            if (decision.RecordPassive)
                engine.RecordPassiveMessage(msgCtx.ChannelId, msgCtx.GuildId, msgCtx.AuthorName, cleanText, msgCtx.AuthorId, IsMaster(message.Author.Id));
            return;
        }

        if (engine.ModelSwitching)
        {
            try
            {
                await message.ReplyAsync(new ReplyMessageProperties { Content = "지금 모델을 교체하는 중이에요! 잠시만 기다려 주세요 🔄" });
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "모델 교체 안내 메시지 전송 실패");
            }
            return;
        }

        if (!engine.PoweredOn)
        {
            try
            {
                await message.ReplyAsync(new ReplyMessageProperties { Content = "지금은 휴식 중이에요 💤 마스터가 `/미쿠전원 on`으로 깨워주시면 바로 대화할 수 있어요!" });
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "휴식 안내 메시지 전송 실패");
            }
            return;
        }

        if (presenceWatcher?.IsLlmUnloaded ?? false)
        {
            var onlineNow = await presenceWatcher.RefreshLlmOnlineNowAsync().ConfigureAwait(false);
            if (!onlineNow)
            {
                try
                {
                    await message.ReplyAsync(new ReplyMessageProperties { Content = "지금은 휴식 중이에요 💤 마스터가 `/미쿠전원 on`으로 깨워주시면 바로 대화할 수 있어요!" });
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "언로드 안내 메시지 전송 실패");
                }
                return;
            }
        }

        var isMaster = IsMaster(message.Author.Id);
        var isGuildOwner = false;
        string? guildName = null;
        if (message.GuildId.HasValue && client.Cache.Guilds.TryGetValue(message.GuildId.Value, out var guild))
        {
            isGuildOwner = guild.OwnerId == message.Author.Id;
            guildName = guild.Name;
        }

        // 채널별 순차 큐 적재 (원본 bot.py _process_channel_queue 동등)
        var channelId = message.ChannelId;
        var item = new PendingChannelMsg(message, cleanText, authorDisplay, isDm, isMaster, isGuildOwner, guildName);
        lock (_mapLock)
        {
            if (!_channelPending.TryGetValue(channelId, out var pending))
            {
                pending = [];
                _channelPending[channelId] = pending;
            }
            pending.Add(item);
            if (!_channelWorkers.TryGetValue(channelId, out var worker) || worker.IsCompleted)
            {
                _channelWorkers[channelId] = ProcessChannelQueueAsync(channelId, isDm, client);
            }
        }
    }

    private async Task ProcessChannelQueueAsync(ulong channelId, bool isDm, GatewayClient client)
    {
        try
        {
            while (true)
            {
                if (!isDm && debounceMs > 0)
                    await Task.Delay(debounceMs).ConfigureAwait(false);

                List<PendingChannelMsg> batch;
                lock (_mapLock)
                {
                    if (!_channelPending.TryGetValue(channelId, out var pending) || pending.Count == 0)
                        break;
                    batch = [.. pending];
                    pending.Clear();
                }

                var trigger = batch[^1];
                var guildIdStr = trigger.Msg.GuildId?.ToString();
                var channelIdStr = channelId.ToString();

                var mergedSameAuthor = new List<string>();
                for (var i = 0; i < batch.Count - 1; i++)
                {
                    var prev = batch[i];
                    if (prev.Msg.Author.Id == trigger.Msg.Author.Id)
                    {
                        mergedSameAuthor.Add(prev.Text);
                    }
                    else
                    {
                        engine.RecordPassiveMessage(channelIdStr, guildIdStr, prev.AuthorDisplay, prev.Text, prev.Msg.Author.Id.ToString(), IsMaster(prev.Msg.Author.Id));
                    }
                }
                mergedSameAuthor.Add(trigger.Text);
                var combinedText = string.Join('\n', mergedSameAuthor);

                IDisposable? typingScope = null;
                try
                {
                    presenceWatcher?.TriggerSync();
                    try
                    {
                        if (trigger.Msg.Channel is not null)
                            typingScope = await trigger.Msg.Channel.EnterTypingScopeAsync().ConfigureAwait(false);
                    }
                    catch { /* typing indicator best effort */ }

                    var reply = await engine.HandleTurnAsync(new DiscordTurnRequest(
                        UserId: trigger.Msg.Author.Id.ToString(),
                        UserName: trigger.AuthorDisplay,
                        ChannelId: channelIdStr,
                        GuildId: guildIdStr,
                        GuildName: trigger.GuildName,
                        UserText: combinedText,
                        IsMaster: trigger.IsMaster,
                        IsGuildOwner: trigger.IsGuildOwner,
                        IsDm: trigger.IsDm,
                        OnTimerRing: ringMsg =>
                        {
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    if (trigger.Msg.Channel is not null)
                                        await trigger.Msg.Channel.SendMessageAsync(new MessageProperties { Content = ringMsg });
                                    else
                                        await client.Rest.SendMessageAsync(channelId, new MessageProperties { Content = ringMsg });
                                }
                                catch { /* best effort */ }
                            });
                        })).ConfigureAwait(false);

                    var chunks = DiscordMessageHelpers.SplitDiscordChunks(reply.ReplyText);
                    if (chunks.Count == 0)
                        continue;

                    var sent = await trigger.Msg.ReplyAsync(new ReplyMessageProperties { Content = chunks[0] }).ConfigureAwait(false);
                    for (var i = 1; i < chunks.Count; i++)
                    {
                        sent = trigger.Msg.Channel is not null
                            ? await trigger.Msg.Channel.SendMessageAsync(new MessageProperties { Content = chunks[i] }).ConfigureAwait(false)
                            : await client.Rest.SendMessageAsync(channelId, new MessageProperties { Content = chunks[i] }).ConfigureAwait(false);
                    }

                    engine.RecordBotMessage(channelIdStr, sent.Id, reply.LogId);
                    presenceWatcher?.RefreshWakewords();
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "디스코드 응답 처리 실패 (channel={ChannelId})", channelIdStr);
                }
                finally
                {
                    typingScope?.Dispose();
                }
            }
        }
        finally
        {
            lock (_mapLock)
            {
                _channelWorkers.Remove(channelId);
                if (_channelPending.TryGetValue(channelId, out var pending) && pending.Count > 0)
                {
                    _channelWorkers[channelId] = ProcessChannelQueueAsync(channelId, isDm, client);
                }
            }
        }
    }

    public ValueTask HandleReactionAddAsync(MessageReactionAddEventArgs args)
    {
        if (_botId != 0 && args.UserId == _botId)
            return ValueTask.CompletedTask;
        if (!IsMaster(args.UserId))
            return ValueTask.CompletedTask;

        var emoji = args.Emoji.Name;
        if (emoji is not ("👍" or "👎"))
            return ValueTask.CompletedTask;

        if (!engine.TryGetLogIdByMessage(args.MessageId, out var logId))
            return ValueTask.CompletedTask;

        var flag = emoji == "👍" ? "good" : "bad";
        engine.AppendRlhfFeedback(logId, args.UserId.ToString(), flag, $"reaction:{emoji}", discordMessageId: args.MessageId.ToString(), source: "reaction");
        return ValueTask.CompletedTask;
    }
}
