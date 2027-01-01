using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FakePlayer;

/// <summary>
/// Prevents the same bot from repeating an identical chat line every few seconds.
/// Message comparison is whitespace-insensitive and case-insensitive; punctuation
/// remains significant so genuinely different statements are not collapsed.
/// </summary>
internal static class BotSpeechGuard
{
    internal const long DuplicateSuppressionMilliseconds = 15 * 60 * 1000;
    internal const long MinimumMessageIntervalMilliseconds = 2500;
    private const int MaxRememberedMessagesPerBot = 512;

    private sealed class BotSpeechState
    {
        internal readonly Dictionary<string, long> RecentMessages =
            new(StringComparer.Ordinal);
        internal long LastSentAt = long.MinValue;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, BotSpeechState> States =
        new(StringComparer.OrdinalIgnoreCase);

    internal static bool TryAccept(string botName, string text)
        => TryAccept(botName, text, Environment.TickCount64);

    // The clock-injected overload keeps the policy deterministic and testable.
    internal static bool TryAccept(string botName, string text, long nowMilliseconds)
    {
        if (string.IsNullOrWhiteSpace(botName))
            return false;

        string key = Normalize(text);
        if (key.Length == 0)
            return false;

        lock (Gate)
        {
            if (!States.TryGetValue(botName.Trim(), out BotSpeechState? state))
            {
                state = new BotSpeechState();
                States.Add(botName.Trim(), state);
            }

            foreach (string expired in state.RecentMessages
                         .Where(pair => nowMilliseconds >= pair.Value &&
                             nowMilliseconds - pair.Value >= DuplicateSuppressionMilliseconds)
                         .Select(pair => pair.Key)
                         .ToArray())
            {
                state.RecentMessages.Remove(expired);
            }

            if (state.RecentMessages.TryGetValue(key, out long previous) &&
                nowMilliseconds >= previous &&
                nowMilliseconds - previous < DuplicateSuppressionMilliseconds)
                return false;

            if (state.LastSentAt != long.MinValue &&
                nowMilliseconds >= state.LastSentAt &&
                nowMilliseconds - state.LastSentAt < MinimumMessageIntervalMilliseconds)
                return false;

            if (state.RecentMessages.Count >= MaxRememberedMessagesPerBot)
            {
                string oldest = state.RecentMessages
                    .OrderBy(pair => pair.Value)
                    .First().Key;
                state.RecentMessages.Remove(oldest);
            }

            state.RecentMessages[key] = nowMilliseconds;
            state.LastSentAt = nowMilliseconds;
            return true;
        }
    }

    internal static void Reset()
    {
        lock (Gate)
            States.Clear();
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var result = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (char value in text.Trim())
        {
            if (char.IsWhiteSpace(value))
            {
                pendingSpace = result.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                result.Append(' ');
                pendingSpace = false;
            }
            result.Append(char.ToUpperInvariant(value));
        }

        return result.ToString();
    }
}
