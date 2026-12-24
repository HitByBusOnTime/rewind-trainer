// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using osu.Game.Beatmaps;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Where the parts the player misses most come again in a Practice map: a few parts after they were played, not at its end (2026-12-24: "the practice maps can be made out of 100 parts and so
    /// most dont reach the end so where it apears you decide using the data").
    /// </summary>
    /// <remarks>
    /// In the record this was made on, the maps had 60 to 200 parts, half of the plays got through 3 or fewer, and the first part that came again was usually the 20th to 100th.
    /// </remarks>
    public static class MissedPartsReturn
    {
        /// <summary>
        /// How many fewer notes of a part were missed at the first try when it came back after it was missed, by how long that took: from 214 of them (2026-12-24). In the first minute it went the
        /// same way again, all 53 times. It went best after 3 to 8 minutes, and a day later there was nothing left of it.
        /// </summary>
        private static readonly (double seconds, double gain)[] gains = { (0, 0), (60, 0.48), (180, 0.85), (480, 0.72), (1200, 0.59), (3600, 0.38), (43200, 0) };

        /// <summary>
        /// What that comes to for the player it was measured on, for a player there are no plays of yet.
        /// </summary>
        public const int USUAL = 4;

        /// <summary>
        /// The most there can be between.
        /// </summary>
        private const int most = 30;

        /// <summary>
        /// How many of the latest plays count.
        /// </summary>
        private const int plays_recent = 30;

        /// <summary>
        /// How many parts later one comes again, so that the most is learnt in a play: soon enough that the player still gets there, but not before it does any good. It comes from how long they take for
        /// a part, and from how many they get through before they stop.
        /// </summary>
        /// <param name="lines">What was recorded, of every ruleset.</param>
        public static int After(IEnumerable<string> lines)
        {
            var played = practised(lines).TakeLast(plays_recent).ToList();

            if (played.Count == 0 || played.Sum(p => p.seconds) <= 0)
                return USUAL;

            double secondsOfPart = played.Sum(p => p.seconds) / played.Sum(p => p.parts);

            // Every part that has this many after it in the play came again in it.
            double gained(int after) => gains.Last(g => after * secondsOfPart >= g.seconds).gain * played.Sum(p => Math.Max(0, p.parts - after));

            int best = Enumerable.Range(1, most).MaxBy(gained);
            return gained(best) > 0 ? best : USUAL;
        }

        /// <summary>
        /// How long the plays of Practice maps took and how many parts they got through. A map of several modes is recorded as one play of each.
        /// </summary>
        private static IEnumerable<(double seconds, int parts)> practised(IEnumerable<string> lines)
        {
            var started = new Dictionary<string, (JArray parts, (string map, int time) play)>();
            var times = new Dictionary<(string map, string ruleset), int>();
            var plays = new Dictionary<(string map, int time), (double seconds, int parts)>();
            var order = new List<(string map, int time)>();

            foreach (string line in lines)
            {
                if (line.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal))
                {
                    if (PracticeHistory.Parse(line) is not JObject play || play["parts"] is not JArray parts || (string?)play["map"] is not string map)
                        continue;

                    // Each mode's share is named "<map>-<mode>".
                    var key = (map: map.Split('-')[0], ruleset: (string?)play["ruleset"] ?? string.Empty);
                    times[key] = times.GetValueOrDefault(key) + 1;
                    started[PracticeHistory.IdOf(line)] = (parts, (key.map, times[key]));
                }
                else if (line.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal) && started.TryGetValue(PracticeHistory.IdOf(line), out var of) && PracticeHistory.Parse(line) is JObject end)
                {
                    double reached = (double?)end["reached"] ?? double.NegativeInfinity;
                    int done = of.parts.OfType<JObject>().Count(p => (double?)p["at"] + (double?)p["end"] - (double?)p["start"] <= reached + 1);

                    if (!plays.TryGetValue(of.play, out var before))
                        order.Add(of.play);

                    plays[of.play] = (Math.Max(before.seconds, (double?)end["real"] ?? 0), before.parts + done);
                }
            }

            return order.Select(o => plays[o]).Where(p => p.parts > 0);
        }

        /// <summary>
        /// Puts the parts that come more than once in a map where they do the most good. The others keep their order.
        /// </summary>
        /// <param name="parts">The parts of the map, in order.</param>
        /// <param name="after">How many parts later one comes again (<see cref="After"/>), at the least.</param>
        /// <param name="spotOf">Which part it is.</param>
        /// <param name="justPlayed">What was played right before this map, in order. That comes again too, so the part played last is never the first.</param>
        /// <returns>The same parts: in turns one that's new and one that comes again, the likeliest to be missed once more first.</returns>
        public static IReadOnlyList<T> Arrange<T>(IReadOnlyList<T> parts, int after, Func<T, PracticeSpots.Spot> spotOf, IReadOnlyList<PracticePart>? justPlayed = null)
        {
            var firsts = new Queue<T>();
            var copies = new Dictionary<(string map, double start), Queue<T>>();
            var played = new Dictionary<(string map, double start), (int last, int times, double chance, bool timing)>();

            foreach (var part in parts)
            {
                var spot = spotOf(part);

                if (!copies.ContainsKey(keyOf(part)) && justPlayed != null)
                {
                    int last = justPlayed.ToList().FindLastIndex(p => PartPrediction.IsMostlySame(p, spot.Map, spot.Start, spot.End));

                    if (last >= 0)
                    {
                        played[keyOf(part)] = (last - justPlayed.Count, 1, chanceOf(spot), spot.Timing);
                        copies[keyOf(part)] = new Queue<T>();
                    }
                }

                if (copies.TryGetValue(keyOf(part), out var more))
                    more.Enqueue(part);
                else
                {
                    copies[keyOf(part)] = new Queue<T>();
                    firsts.Enqueue(part);
                }
            }

            var result = new List<T>();
            bool wasAgain = false;

            while (result.Count < parts.Count)
            {
                var waiting = played.Where(p => copies[p.Key].Count > 0).ToList();
                var due = waiting.Where(p => result.Count - p.Value.last >= after).ToList();
                bool again = firsts.Count == 0 || (!wasAgain && due.Count > 0);
                T next;

                if (!again)
                    next = firsts.Dequeue();
                else if (due.Count > 0)
                {
                    string? lastMap = result.Count == 0 ? null : spotOf(result[^1]).Map;

                    // One that was missed before may have been learnt since. The places for timing aren't missed.
                    next = copies[due.OrderBy(p => p.Value.timing).ThenBy(p => p.Key.map == lastMap).ThenByDescending(p => Math.Pow(p.Value.chance, p.Value.times)).ThenBy(p => p.Value.last).First().Key].Dequeue();
                }
                else
                    next = copies[waiting.MinBy(p => p.Value.last).Key].Dequeue();

                var spot = spotOf(next);
                played[keyOf(next)] = (result.Count, played.GetValueOrDefault(keyOf(next)).times + 1, chanceOf(spot), spot.Timing);
                result.Add(next);
                wasAgain = again;
            }

            return result;

            (string map, double start) keyOf(T part) => (spotOf(part).Map, spotOf(part).Start);
        }

        /// <summary>
        /// How likely a part is missed: as predicted, or by how it went before.
        /// </summary>
        private static double chanceOf(PracticeSpots.Spot spot) => spot.Predicted ?? 1 - (spot.Passed + 1d) / (spot.Tries + 2);
    }
}
