// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Database;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Whether a Practice map should be made again in the middle of a play, at the end of a part (2026-12-24: "make it so the practice map can do a update if it find it that it needs one
    /// after the end of a section").
    /// </summary>
    /// <remarks>
    /// In the player's record the parts still ahead hardly ever went out of date. What the map didn't know was where they had just got stuck: in one play 47 of the first 52 parts were
    /// missed, and none of those came in the 52 after them. So that's what an update is for, and it's worth it once the parts it brings back are likelier missed than the ones ahead by
    /// more practice than the player loses waiting for it. Both come from the player: how long they take for a part, and how long making the map took on their computer.
    /// </remarks>
    public static class PracticeMapUpdate
    {
        /// <summary>
        /// What was played of a Practice map so far, in one ruleset.
        /// </summary>
        /// <param name="Ruleset">The short name of the ruleset.</param>
        /// <param name="Since">When it was started.</param>
        /// <param name="Seconds">How long it has been played, without pauses.</param>
        /// <param name="Reached">When the furthest note tried is.</param>
        /// <param name="Parts">The parts of the map in this ruleset.</param>
        /// <param name="Missed">When the notes missed at their first try in this play are.</param>
        /// <param name="StuckAt">Where a spot had to be repeated.</param>
        public record Played(string Ruleset, DateTime Since, double Seconds, double Reached, IReadOnlyList<PracticePart> Parts, IReadOnlyCollection<double> Missed, IReadOnlyCollection<double> StuckAt)
        {
            /// <summary>
            /// Whether an update would bring a part back: it was missed at the first try, and it's a spot the player got stuck at, now or before. A new part they missed and then
            /// passed isn't one yet (see <see cref="PracticeSpots"/>). The places for timing are judged by something else.
            /// </summary>
            public bool ComesBack(PracticePart part) => !part.Timing && !part.Foundation && Missed.Any(part.Contains) && (part.Chosen == null || StuckAt.Any(t => Parts.PartAt(t) == part));
        }

        /// <summary>
        /// The parts played so far, in the order they were played.
        /// </summary>
        /// <param name="modes">What was played in each ruleset of the map.</param>
        /// <param name="time">How far the map got.</param>
        public static IReadOnlyList<PracticePart> PartsUntil(IEnumerable<Played> modes, double time) => modes.SelectMany(m => m.Parts).Where(p => isOver(p, time)).OrderBy(p => p.At).ToList();

        private static bool isOver(PracticePart part, double time) => part.End + part.Shift <= time + 1;

        /// <summary>
        /// How much practice the player would gain by an update now, in seconds: how long they take for the parts ahead that would make room for ones likelier missed.
        /// They're expected to play as many parts more as they've played so far, which is all that a play tells about how long it goes on.
        /// </summary>
        /// <param name="modes">What was played in each ruleset of the map.</param>
        /// <param name="time">How far the map got: the end of a part.</param>
        /// <param name="prediction">How likely each part is missed.</param>
        /// <param name="now">When it is.</param>
        /// <param name="waits">Whether a part played in a ruleset doesn't come back before tomorrow (<see cref="SameDayTrial"/>).</param>
        public static double SecondsGained(IReadOnlyList<Played> modes, double time, PartPrediction prediction, DateTime now, Func<string, PracticePart, bool>? waits = null)
        {
            var parts = modes.SelectMany(m =>
            {
                var chances = prediction.After(m, now);
                return m.Parts.Select(part => (part, mode: m, chances));
            }).OrderBy(p => p.part.At).ToList();

            int played = parts.Count(p => isOver(p.part, time));
            var ahead = parts.Skip(played).Take(played).Where(p => !p.part.Timing && !p.part.Foundation).ToList();
            var back = new List<(PracticePart part, Played mode, PartPrediction.Chances chances)>();

            foreach (var p in parts.Take(played).Where(p => p.mode.ComesBack(p.part) && waits?.Invoke(p.mode.Ruleset, p.part) != true))
            {
                if (!ahead.Concat(back).Any(other => other.mode == p.mode && PartPrediction.IsMostlySame(other.part, p.part)))
                    back.Add(p);
            }

            if (ahead.Count == 0 || back.Count == 0)
                return 0;

            double[] chancesAhead = ahead.Select(p => p.chances.Of(p.part) ?? 0).ToArray();

            // Each as often as the new map would show it, as the ones ahead come more than once too.
            double[] chancesBack = back.Select(p => p.chances.Of(p.part) ?? 0)
                                       .SelectMany(chance => Enumerable.Repeat(chance, Math.Min(PracticeMapUpdater.TimesAgain(chance), ahead.Count))).ToArray();

            return PartsGained(chancesAhead, chancesBack) * modes.Max(m => m.Seconds) / played;
        }

        /// <summary>
        /// How many parts' worth of practice there is to gain, when the parts ahead can make room for ones that come back.
        /// </summary>
        /// <param name="ahead">How likely each part ahead is missed at its first try.</param>
        /// <param name="back">The same for each part that would come back.</param>
        public static double PartsGained(IReadOnlyCollection<double> ahead, IReadOnlyCollection<double> back)
        {
            var best = ahead.Concat(back).OrderDescending().Take(ahead.Count).ToList();
            double most = best.Sum();

            return most <= 0 ? 0 : (most - ahead.Sum()) / (most / best.Count);
        }
    }
}
