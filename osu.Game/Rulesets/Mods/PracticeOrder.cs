// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: what to play and in which order, worked out from the player's own plays: a map they know to warm up, the Practice map, new ones from their level up to the harder ones they play,
    /// the Practice map again, ones they know, the longest not played first, the Practice map again, and so on.
    /// </summary>
    /// <remarks>
    /// In the record this is from, notes missed at the first try of a day were missed on a later day 15% of the time if that was all, 10% if they came again later that day, and 11% if they came three times or more.
    /// So what's missed in a map should come back once that day: the Practice map comes after every few maps, as it's made again from what was missed in them.
    /// That's few notes, so it isn't proven: 46, 13 and 7 of them were missed again. It's taken to be right until there's more to go by (2026-12-28).
    /// The order stays the same for a whole session: only plays from before it count.
    /// </remarks>
    public class PracticeOrder
    {
        /// <summary>
        /// After how long without playing the next play starts a new session.
        /// </summary>
        internal static readonly TimeSpan BREAK = TimeSpan.FromMinutes(30);

        /// <summary>
        /// How much harder a map feels when it's played faster: as if its stars went up by the speed to this power. Of those tried, it foretold best how fast a player held maps from their other
        /// maps' stars, in osu!, mania and taiko alike.
        /// </summary>
        private const double stars_with_speed = 1.3;

        /// <summary>
        /// How many newer maps make one count half for the player's level.
        /// </summary>
        private const double half_as_much_after = 5;

        /// <summary>
        /// How long the maps in the order are together, in seconds: as much as someone can play in a day (2026-12-28, the user's rule). Only the maps' own lengths count, not the Practice map and not
        /// the tries, so playing them takes longer than that and nobody runs out of maps.
        /// </summary>
        internal const double A_DAY = 8 * 60 * 60;

        /// <summary>
        /// How many different maps are what the player plays lately.
        /// </summary>
        private const int lately = 10;

        /// <summary>
        /// The fewest maps between two rounds of the Practice map.
        /// </summary>
        private const int fewest_at_once = 2;

        /// <summary>
        /// How many maps a day there are for someone who hasn't played on enough days to tell.
        /// </summary>
        private const int usual_day = 6;

        /// <summary>
        /// On how many days they have to have played to tell how much they play in one.
        /// </summary>
        private const int enough_days = 5;

        /// <summary>
        /// What's known about a map that can be put in order.
        /// </summary>
        /// <param name="Hash">The map's hash.</param>
        /// <param name="Stars">How hard it is in the mode that's played. Zero or less if that isn't known.</param>
        /// <param name="LastPlayed">When it was last played, with or without a rewind mod.</param>
        /// <param name="IsPractice">Whether it's the Practice map.</param>
        /// <param name="Keys">How many keys it's played with, in modes where that differs between maps.</param>
        /// <param name="Seconds">How long it is.</param>
        public record Map(string Hash, double Stars, DateTimeOffset? LastPlayed, bool IsPractice, int Keys = 0, double Seconds = 0);

        /// <summary>
        /// The id of the last play before this session. Empty if there's none.
        /// </summary>
        public string After { get; private init; } = string.Empty;

        /// <summary>
        /// When this session started. Null if it hasn't yet.
        /// </summary>
        public DateTime? Started { get; private init; }

        /// <summary>
        /// When it would be over, if nothing else is played.
        /// </summary>
        public DateTime? Ends { get; private init; }

        /// <summary>
        /// The stars of the maps the player holds at normal speed. Null before the first play.
        /// </summary>
        public double? Level { get; private init; }

        /// <summary>
        /// The stars of the harder maps they play lately: a quarter of them are harder. Not the hardest one, as that can be a map they only tried once.
        /// </summary>
        public double? Harder { get; private init; }

        /// <summary>
        /// How many maps come between two rounds of the Practice map: as many different ones as the player usually plays in a session, but not one alone, as what was missed in it would come back at once.
        /// </summary>
        public int MapsAtOnce { get; private init; } = fewest_at_once;

        /// <summary>
        /// The most different maps they've played in a day. That many go from their level to the harder ones they play, half of them new.
        /// </summary>
        public int MapsADay { get; private init; } = usual_day;

        private Dictionary<string, Known> known = new Dictionary<string, Known>();

        /// <summary>
        /// When every map was last played the first time it was asked for in this session, so playing one doesn't move it.
        /// </summary>
        private Dictionary<string, DateTimeOffset?> playedBefore = new Dictionary<string, DateTimeOffset?>();

        private double usualSeconds = double.PositiveInfinity;

        /// <summary>
        /// Maps last played after this were played in this session. Plays without a rewind mod aren't in the record.
        /// </summary>
        private DateTime playedAfter = DateTime.MaxValue;

        /// <summary>
        /// What earlier sessions say about a map: the last time it was played, the speed it was played at, and how long that took.
        /// </summary>
        private record Known(DateTime At, bool GotFar, double? Speed, double Seconds);

        /// <param name="lines">Everything recorded, in order.</param>
        /// <param name="ruleset">The mode's short name.</param>
        /// <param name="now">The time, in UTC.</param>
        /// <param name="last">The order before this one. If it's still the same session, it remembers which maps weren't played yet.</param>
        public static PracticeOrder Read(IEnumerable<string> lines, string ruleset, DateTime now, PracticeOrder? last = null)
        {
            var sessions = new List<List<PracticeHistory.PlayInOrder>>();
            DateTime? over = null;

            foreach (var play in PracticeHistory.PlaysInOrder(lines, ruleset))
            {
                if (over == null || play.At - over > BREAK)
                    sessions.Add(new List<PracticeHistory.PlayInOrder>());

                sessions[^1].Add(play);

                var end = play.At.AddSeconds(play.Seconds);
                over = over > end ? over : end;
            }

            bool playing = over != null && now - over <= BREAK;
            var before = playing ? sessions.SkipLast(1).ToList() : sessions;
            string after = before.LastOrDefault()?[^1].Id ?? string.Empty;

            // The other modes only say when the player was playing.
            var here = before.Select(s => s.Where(p => p.IsThisMode).ToList()).Where(s => s.Count > 0).ToList();
            var maps = here.SelectMany(s => s).Where(p => p.Places.Parts.Count == 0).ToList();

            var newestFirst = maps.Where(p => p.Stars > 0 && p.GotFar).Reverse().DistinctBy(p => p.Places.Map).ToList();
            double worth = 0, sum = 0;

            for (int i = 0; i < newestFirst.Count; i++)
            {
                double weight = Math.Pow(0.5, i / half_as_much_after);

                worth += weight;
                sum += weight * (Math.Log(newestFirst[i].Stars) + stars_with_speed * Math.Log(newestFirst[i].Speed ?? 1));
            }

            var days = maps.GroupBy(p => PracticeHistory.DayOf(p.At)).Select(d => d.Select(p => p.Places.Map).Distinct().Count()).ToList();

            return new PracticeOrder
            {
                After = after,
                Started = playing ? sessions[^1][0].At : null,
                Ends = playing ? over + BREAK : null,
                Level = worth > 0 ? Math.Exp(sum / worth) : null,
                Harder = quantileOf(newestFirst.Take(lately).Select(p => p.Stars), 0.75),
                MapsAtOnce = Math.Max(fewest_at_once, (int)Math.Round(middleOf(here.Select(s => (double)s.Where(p => p.Places.Parts.Count == 0).Select(p => p.Places.Map).Distinct().Count()).Where(n => n > 0)) ?? fewest_at_once)),
                MapsADay = Math.Max(days.DefaultIfEmpty(0).Max(), days.Count < enough_days ? usual_day : 1),
                playedAfter = (playing ? sessions[^1][0].At : now) - BREAK,
                playedBefore = last?.After == after ? last.playedBefore : new Dictionary<string, DateTimeOffset?>(),
                usualSeconds = middleOf(maps.Where(p => p.GotFar).Select(p => p.Seconds)) ?? double.PositiveInfinity,
                known = maps.GroupBy(p => p.Places.Map).ToDictionary(g => g.Key, g => new Known(g.Last().At, g.Any(p => p.GotFar), g.LastOrDefault(p => p.GotFar)?.Speed, g.Where(p => p.GotFar).Select(p => p.Seconds).DefaultIfEmpty(0).Max())),
            };
        }

        /// <summary>
        /// Puts maps in the order to play them in.
        /// </summary>
        /// <param name="maps">All there are to choose from.</param>
        /// <param name="about">What's known about each.</param>
        /// <param name="everything">Whether to go on after a day's worth, until no map is left.</param>
        /// <returns>Those to play, in order, a day's worth. The Practice map is there several times.</returns>
        public IReadOnlyList<T> Arrange<T>(IEnumerable<T> maps, Func<T, Map> about, bool everything = false)
        {
            var given = maps.Select(m => (item: m, map: asBefore(about(m)))).ToList();

            // A map can be there twice, under the same hash.
            var all = given.DistinctBy(m => m.map.Hash).ToList();

            var practice = all.Where(m => m.map.IsPractice).ToList();

            // One they gave up on early isn't known, and not new either.
            var others = all.Where(m => !m.map.IsPractice && known.GetValueOrDefault(m.map.Hash)?.GotFar != false).ToList();

            var knows = others.Where(m => isKnown(m.map)).OrderBy(m => lastPlayed(m.map)).ToList();

            // What they've played most lately. With other keys it's another game.
            int? keys = knows.Select(m => m.map).Where(m => known.ContainsKey(m.Hash)).Reverse().Take(lately).GroupBy(m => m.Keys).MaxBy(g => g.Count())?.Key;

            bool isTheirs(Map map) => map.Keys == (keys ?? map.Keys);

            var warmUp = warmUpOf(knows.Select(m => m.map).Where(isTheirs).ToList());
            var result = knows.Where(m => m.map == warmUp).ToList();

            // A day's worth of harder ones goes up in steps. By the next day there's another order.
            int roundsADay = (int)Math.Ceiling((double)MapsADay / MapsAtOnce);
            var harder = harderOf(others.Where(m => m.map != warmUp && isTheirs(m.map)).ToList(), (roundsADay + 1) / 2 * MapsAtOnce);
            var again = new Queue<(T item, Map map)>(knows.Except(result).Except(harder).Where(m => isTheirs(m.map)).ToList());

            // Then everything else there is: what's new, then what has other keys, then what they gave up on, each the closest to their level first.
            var chosen = result.Concat(harder).Concat(again).Select(m => m.map.Hash).ToHashSet();
            var fresh = new Queue<(T item, Map map)>(harder.Concat(all.Where(m => !m.map.IsPractice && m.map.Stars > 0 && !chosen.Contains(m.map.Hash))
                                                                      .OrderBy(m => known.GetValueOrDefault(m.map.Hash)?.GotFar == false)
                                                                      .ThenBy(m => !isTheirs(m.map))
                                                                      .ThenBy(m => Level is double level ? Math.Abs(Math.Log(m.map.Stars / level)) : m.map.Stars)
                                                                      .ThenBy(m => m.map.Hash, StringComparer.Ordinal)));

            double seconds = result.Sum(m => m.map.Seconds);

            result.AddRange(practice);

            // New maps and ones they know take turns, and the Practice map comes back after each round with what was missed in it.
            for (int round = 0; fresh.Count + again.Count > 0 && (everything || seconds < A_DAY); round++)
            {
                for (int i = 0; i < MapsAtOnce && fresh.Count + again.Count > 0; i++)
                {
                    var next = fresh.Count > 0 && (round % 2 == 0 || again.Count == 0) ? fresh.Dequeue() : again.Dequeue();

                    result.Add(next);
                    seconds += next.map.Seconds;
                }

                result.AddRange(practice);
            }

            // What can't be played here, and the same maps once more.
            if (everything)
                result.AddRange(given.Except(result).OrderBy(m => m.map.Hash, StringComparer.Ordinal).ToList());

            return result.Select(m => m.item).ToList();
        }

        private Map asBefore(Map map)
        {
            if (!playedBefore.TryGetValue(map.Hash, out var at))
                playedBefore[map.Hash] = at = map.LastPlayed;

            return map with { LastPlayed = at };
        }

        private bool isKnown(Map map) => known.ContainsKey(map.Hash) || map.LastPlayed?.UtcDateTime < playedAfter;

        private DateTime lastPlayed(Map map) => known.TryGetValue(map.Hash, out var plays) ? plays.At : map.LastPlayed?.UtcDateTime ?? default;

        /// <summary>
        /// The one they haven't played for longest of those they hold at full speed, and no longer than their maps usually take. If there's none, the one they hold fastest.
        /// </summary>
        /// <param name="knows">The maps they know, the longest not played first.</param>
        private Map? warmUpOf(IReadOnlyList<Map> knows)
            => knows.FirstOrDefault(m => known.GetValueOrDefault(m.Hash) is Known plays && plays.Speed >= 1 && plays.Seconds <= usualSeconds)
               ?? knows.Where(m => known.GetValueOrDefault(m.Hash)?.Speed != null).MaxBy(m => known[m.Hash].Speed);

        /// <summary>
        /// New maps in even steps, from the player's level up to the harder ones they play. The easiest there are, if nothing is known about the player.
        /// </summary>
        /// <param name="maps">What there is to choose from, with the maps they know.</param>
        /// <param name="count">How many are needed.</param>
        private List<(T item, Map map)> harderOf<T>(List<(T item, Map map)> maps, int count)
        {
            var fresh = maps.Where(m => !isKnown(m.map) && m.map.Stars > 0).OrderBy(m => m.map.Stars).ThenBy(m => m.map.Hash, StringComparer.Ordinal).ToList();

            if (Level is not double level)
                return fresh.Take(count).ToList();

            double top = Math.Max(level, Harder ?? level);
            var left = fresh.Where(m => m.map.Stars >= level && m.map.Stars <= top).ToList();
            var chosen = new List<(T item, Map map)>();

            for (int i = 1; i <= count && left.Count > 0; i++)
            {
                double wanted = level * Math.Pow(top / level, (double)i / count);
                var next = left.MinBy(m => Math.Abs(Math.Log(m.map.Stars / wanted)));

                chosen.Add(next);
                left.Remove(next);
            }

            // Without enough new ones, those they know that they can't hold at full speed yet, and then what's above those they play.
            chosen.AddRange(maps.Where(m => isKnown(m.map) && known.GetValueOrDefault(m.map.Hash)?.Speed < 1).OrderBy(m => lastPlayed(m.map)).Take(count - chosen.Count).ToList());
            chosen.AddRange(fresh.Where(m => m.map.Stars > top).Take(count - chosen.Count).ToList());

            return chosen.OrderBy(m => m.map.Stars).ToList();
        }

        private static double? middleOf(IEnumerable<double> values) => quantileOf(values, 0.5);

        private static double? quantileOf(IEnumerable<double> values, double share)
        {
            double[] sorted = values.Order().ToArray();

            if (sorted.Length == 0)
                return null;

            double at = share * (sorted.Length - 1);
            int below = (int)at;

            return sorted[below] + (at - below) * (sorted[Math.Min(below + 1, sorted.Length - 1)] - sorted[below]);
        }
    }
}
