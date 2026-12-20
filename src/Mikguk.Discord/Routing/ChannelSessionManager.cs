// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;
using Mikguk.Discord.Memory;

namespace Mikguk.Discord.Routing;

public sealed record MessageContext(
    string ChannelId,
    string? GuildId,
    string AuthorId,
    string AuthorName,
    string Text,
    bool IsDm = false,
    bool MentionsBot = false,
    bool MentionsOtherUsers = false,
    bool RepliesToBot = false,
    bool RepliesToOtherUser = false);

public sealed record RouteDecision(
    bool ShouldRespond,
    bool RecordPassive,
    string ModeAfter,
    string Reason,
    double RemainingSec);

/// <summary>
/// (서버/DM × 채널)별 대화 참여/대기 상태 머신 (STANDBY ↔ ACTIVE ↔ CALL_ONLY).
/// </summary>
public sealed partial class ChannelSessionManager
{
    private static readonly string[] BaseWakewords = ["하츠네 미쿠", "미쿠", "믹국", "밐빵", "믹쿠"];
    private const string WakewordGreetingTail = @"(?:안녕|하이|반가|뭐\s*해|뭐해|뭐\s*하|자니|있어|있나|계세|일어나|봐|들려)";

    [GeneratedRegex(@"^[ㅋㅎㅇㄴㄷㅠㅜㅗㅁㅂㅈㅅㄱ?!.~…\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PassiveJamoRegex();

    [GeneratedRegex(
        @"^(?:앗|어|어어|아|아아|응|응응|네|넵|오|오오|헐|와|우와|헉|에|에이|엥|어라|아이고|글쎄|잠깐|잠만|그치|맞아|아니)[?!.~…\s]*$",
        RegexOptions.CultureInvariant)]
    private static partial Regex PassiveFillerRegex();

    private readonly object _lock = new();
    private readonly double _activeTimeoutSec;
    private readonly bool _allowWakewordInStandby;
    private readonly int _participantWindow;
    private readonly Dictionary<string, double> _lastMikuAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<(string AuthorId, string AuthorName)>> _recentAuthors = new(StringComparer.Ordinal);
    private readonly List<Regex> _baseWakewordPatterns;
    private string[] _extraWakewords = [];
    private Regex[] _extraWakewordPatterns = [];
    private bool _strictCallOnly;

    public ChannelSessionManager(
        double activeTimeoutSec = 180.0,
        bool allowWakewordInStandby = false,
        bool strictCallOnly = false,
        int participantWindow = 12)
    {
        _activeTimeoutSec = Math.Max(10.0, activeTimeoutSec);
        _allowWakewordInStandby = allowWakewordInStandby;
        _strictCallOnly = strictCallOnly;
        _participantWindow = Math.Max(4, participantWindow);
        _baseWakewordPatterns = BaseWakewords.Select(CompileWakewordPattern).ToList();
    }

    public bool StrictCallOnly
    {
        get { lock (_lock) return _strictCallOnly; }
    }

    public void SetStrictCallOnly(bool enabled)
    {
        lock (_lock)
        {
            _strictCallOnly = enabled;
            if (_strictCallOnly)
                _lastMikuAt.Clear();
        }
    }

    public void SetExtraWakewords(IEnumerable<string> aliases)
    {
        var seen = new HashSet<string>(BaseWakewords, StringComparer.Ordinal);
        var cleaned = new List<string>();
        foreach (var a in aliases)
        {
            var s = a?.Trim() ?? string.Empty;
            if (s.Length >= 2 && seen.Add(s))
                cleaned.Add(s);
        }
        var patterns = cleaned.Select(CompileWakewordPattern).ToArray();
        lock (_lock)
        {
            _extraWakewords = [.. cleaned];
            _extraWakewordPatterns = patterns;
        }
    }

    public IReadOnlyList<string> GetWakewords()
    {
        lock (_lock)
            return [.. BaseWakewords, .. _extraWakewords];
    }

    public int GetActiveChannelCount(double? nowSec = null)
    {
        var now = nowSec ?? MonotonicSeconds();
        lock (_lock)
        {
            if (_strictCallOnly)
                return 0;
            var expired = _lastMikuAt
                .Where(kv => (now - kv.Value) > _activeTimeoutSec)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in expired)
                _lastMikuAt.Remove(k);
            return _lastMikuAt.Count;
        }
    }

    public (string Mode, double RemainingSec) GetMode(string channelId, string? guildId = null, double? nowSec = null)
    {
        var now = nowSec ?? MonotonicSeconds();
        var chKey = $"{UserMemoryManager.SafeScopeKey(guildId)}:{channelId}";
        lock (_lock)
        {
            if (_strictCallOnly)
                return ("CALL_ONLY", 0.0);
            if (!_lastMikuAt.TryGetValue(chKey, out var last))
                return ("STANDBY", 0.0);
            var elapsed = now - last;
            if (elapsed > _activeTimeoutSec)
            {
                _lastMikuAt.Remove(chKey);
                return ("STANDBY", 0.0);
            }
            return ("ACTIVE", Math.Round(_activeTimeoutSec - elapsed, 1));
        }
    }

    public RouteDecision Evaluate(MessageContext ctx, double? nowSec = null)
    {
        var now = nowSec ?? MonotonicSeconds();
        var chKey = $"{UserMemoryManager.SafeScopeKey(ctx.GuildId)}:{ctx.ChannelId}";
        var text = (ctx.Text ?? string.Empty).Trim();

        lock (_lock)
        {
            var hasLast = _lastMikuAt.TryGetValue(chKey, out var last);
            var isActive = hasLast && (now - last) <= _activeTimeoutSec;
            if (hasLast && !isActive)
                _lastMikuAt.Remove(chKey);

            var callsByName = MatchesWakeword(text);
            var directToMiku = ctx.IsDm || ctx.MentionsBot || ctx.RepliesToBot;

            if (_strictCallOnly)
            {
                RememberAuthor(chKey, ctx.AuthorId, ctx.AuthorName);
                return directToMiku || callsByName
                    ? new RouteDecision(true, false, ctx.IsDm ? "DM" : "CALL_ONLY", "strict_call_matched", 0.0)
                    : new RouteDecision(false, true, "CALL_ONLY", "strict_call_ignored", 0.0);
            }

            if (directToMiku || (_allowWakewordInStandby && callsByName))
            {
                RememberAuthor(chKey, ctx.AuthorId, ctx.AuthorName);
                if (!ctx.IsDm)
                    _lastMikuAt[chKey] = now;
                return new RouteDecision(true, false, ctx.IsDm ? "DM" : "ACTIVE", "direct_to_miku", ctx.IsDm ? 0.0 : _activeTimeoutSec);
            }

            if (!isActive)
            {
                RememberAuthor(chKey, ctx.AuthorId, ctx.AuthorName);
                return new RouteDecision(false, false, "STANDBY", "standby_ignored", 0.0);
            }

            if (callsByName)
            {
                RememberAuthor(chKey, ctx.AuthorId, ctx.AuthorName);
                _lastMikuAt[chKey] = now;
                return new RouteDecision(true, false, "ACTIVE", "active_called_miku", _activeTimeoutSec);
            }

            var directedToOther = ctx.MentionsOtherUsers
                || ctx.RepliesToOtherUser
                || IsAddressingOtherMember(chKey, ctx.AuthorId, text);

            RememberAuthor(chKey, ctx.AuthorId, ctx.AuthorName);
            if (directedToOther)
            {
                var rem = Math.Max(0.0, Math.Round(_activeTimeoutSec - (now - last), 1));
                return new RouteDecision(false, true, "ACTIVE", "other_user_interaction_no_reset", rem);
            }

            if (IsPassiveInterjection(text))
            {
                var rem = Math.Max(0.0, Math.Round(_activeTimeoutSec - (now - last), 1));
                return new RouteDecision(false, true, "ACTIVE", "passive_interjection_no_reset", rem);
            }

            _lastMikuAt[chKey] = now;
            return new RouteDecision(true, false, "ACTIVE", "active_followup", _activeTimeoutSec);
        }
    }

    private bool MatchesWakeword(string text)
    {
        foreach (var pat in _baseWakewordPatterns)
        {
            if (pat.IsMatch(text))
                return true;
        }
        foreach (var pat in _extraWakewordPatterns)
        {
            if (pat.IsMatch(text))
                return true;
        }
        return false;
    }

    private bool IsAddressingOtherMember(string chKey, string authorId, string text)
    {
        if (!_recentAuthors.TryGetValue(chKey, out var queue))
            return false;

        var otherNames = queue
            .Where(x => x.AuthorId != authorId && x.AuthorName.Trim().Length >= 2)
            .Select(x => x.AuthorName.Trim())
            .Distinct(StringComparer.Ordinal);

        foreach (var name in otherNames)
        {
            var esc = Regex.Escape(name);
            if (Regex.IsMatch(text, $@"(?:^|\s)@?{esc}(?:야|아|님|씨|[!?,:\s]|$)", RegexOptions.CultureInvariant))
                return true;
        }
        return false;
    }

    private void RememberAuthor(string chKey, string authorId, string authorName)
    {
        if (!_recentAuthors.TryGetValue(chKey, out var queue))
        {
            queue = new Queue<(string, string)>(_participantWindow);
            _recentAuthors[chKey] = queue;
        }
        if (queue.Count >= _participantWindow)
            queue.Dequeue();
        queue.Enqueue((authorId, authorName));
    }

    private static bool IsPassiveInterjection(string text)
    {
        if (string.IsNullOrEmpty(text))
            return true;
        if (PassiveJamoRegex().IsMatch(text))
            return true;
        if (PassiveFillerRegex().IsMatch(text))
            return true;
        return text.Length <= 1 && text != "?";
    }

    private static Regex CompileWakewordPattern(string alias)
    {
        var esc = Regex.Escape(alias);
        var pattern = $@"(?:^|[\s""'(\[@,])@?{esc}(?:(?:야|아|님)(?=[?!.,~\s""'\)]|$)|이(?:(?=[?!.,~]|$)|(?=\s+{WakewordGreetingTail}))|(?=[?!.,~]|$)|(?=\s+{WakewordGreetingTail}))";
        return new Regex(pattern, RegexOptions.CultureInvariant);
    }

    private static double MonotonicSeconds() =>
        System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
}
