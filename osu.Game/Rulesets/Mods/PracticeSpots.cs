// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Scoring;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Finds what the player still has to learn, from everything recorded about their plays: the parts of maps they keep failing at, and the shapes of notes
    /// they miss more than others (<see cref="ShapeCatalog"/>). Both go into the Practice map (see <see cref="PracticeMapBuilder"/>), and leave it once they're learnt.
    /// </summary>
    /// <remarks>
    /// Only the first try in each play counts, as it shows what stayed from before. It doesn't matter whether that was in the map itself or in the Practice map.
    /// </remarks>
    public class PracticeSpots
    {
        /// <summary>
        /// Misses closer together than this are at one spot.
        /// </summary>
        private const double same_spot = 1000;

        /// <summary>
        /// How unlikely it has to be that a spot was only passed by luck, going by how often it was passed before, until it's learnt.
        /// </summary>
        private const double luck = 0.25;

        /// <summary>
        /// Passing it once can always be luck.
        /// </summary>
        private const int least_passes = 2;

        /// <summary>
        /// A pass at less than this share of the speed it was missed at doesn't show that it can be played now.
        /// </summary>
        private const double as_fast = 0.95;

        /// <summary>
        /// How many notes before the first one that was missed belong to a spot, when the record doesn't say where it starts.
        /// </summary>
        private const int run_up = 4;

        /// <summary>
        /// How many of the latest plays tell what the player plays now: how hard, how many stars, how long.
        /// </summary>
        private const int plays_recent = 30;

        /// <summary>
        /// All the plays there are: the catalog of shapes knows more the more it has (2026-12-18: the last 30 had 5 osu! maps; all of them 14, and twice as good at telling misses).
        /// </summary>
        private const int plays_for_shapes = int.MaxValue;

        /// <summary>
        /// How many tries a spot is expected to have had already, that went like those at all the others, so a single one doesn't say too much.
        /// </summary>
        private const int usual_tries = 2;

        /// <param name="Map">The hash of the map.</param>
        /// <param name="Start">When its first note starts.</param>
        /// <param name="End">When its last note starts.</param>
        /// <param name="LastTried">When it was last played.</param>
        /// <param name="Tries">How many plays got to it since it was learnt the last time, with the ones before it became a spot.</param>
        /// <param name="Passed">In how many of them it was played without a miss on the first try, at any speed.</param>
        /// <param name="Chosen">If it isn't a spot the player got stuck at but a part chosen by the shapes of its notes (<see cref="ShapeCatalog"/>): the code of its shape most missed.</param>
        /// <param name="Random">Where the mod Random had put its notes in the play it became a spot in. Null if they were where they were made to be.</param>
        /// <param name="LastDay">The day of its last try that counted (<see cref="PracticeHistory.DayOf"/>).</param>
        /// <param name="PassedOnLastDay">Whether that first try of the day was passed.</param>
        /// <param name="Predicted">The chance it's missed at the first try the next time, if that was predicted (<see cref="Beatmaps.PracticePart.Predicted"/>).</param>
        /// <param name="Timing">Whether it's chosen for the player's timing there, not for misses (<see cref="Beatmaps.PracticePart.Timing"/>).</param>
        /// <param name="UsualNotBest">For one chosen for timing, the player's usual share of hits that aren't the best (<see cref="Beatmaps.PracticePart.UsualNotBest"/>).</param>
        /// <param name="NewLayout">Whether its notes are put in new places for the practice map, not where they were played.</param>
        /// <param name="Jumps">If its jumps were made faster, to the speed the player's hand is late at: that, in radii per second (<see cref="Beatmaps.PracticePart.Jumps"/>).</param>
        /// <param name="Foundation">Whether it's an easy part that others are built on (<see cref="Foundations"/>).</param>
        /// <param name="Sliders">Whether it's chosen for sliders with the next note right after them (<see cref="SliderPart"/>).</param>
        /// <param name="Hidden">Whether it's played with the mod Hidden (<see cref="Beatmaps.PracticePart.Hidden"/>).</param>
        /// <param name="Leaving">Whether it's chosen for jumps the player's hand leaves too late for (<see cref="LeavingPart"/>).</param>
        /// <param name="Yesterday">Whether the player got stuck at it the last day they played: true if it comes first for that, false if not (<see cref="StuckYesterday"/>).</param>
        /// <param name="TimesOnLastDay">How many plays got to it on that day.</param>
        /// <param name="SameDay">Whether it comes back the same day when it was missed at the first try, or waits for the next one (<see cref="SameDayTrial"/>). Null if nothing was drawn for it.</param>
        /// <param name="Due">Whether it was missed today, comes back today, and hasn't yet (<see cref="SameDayTrial"/>).</param>
        /// <param name="AccurateAfterMiss">Whether <paramref name="Accuracy"/> is for getting past what was missed (<see cref="Beatmaps.PracticePart.AccurateAfterMiss"/>).</param>
        /// <param name="Notes">How many notes it has, with those hit together as one. 0 if they weren't counted.</param>
        /// <param name="Rests">If others would teach more in its place (<see cref="WithRests"/>): whether it's left out of today's Practice maps for that, or is where it would have been. Null for all the others.</param>
        /// <param name="Place">The chance of the one whose place it has in the order (<see cref="WithRests"/>).</param>
        public record Spot(string Map, double Start, double End, DateTime LastTried, int Tries = 0, int Passed = 0, string? Chosen = null, RandomPlacement? Random = null,
                           DateTime LastDay = default, bool PassedOnLastDay = false, double? Predicted = null, bool Timing = false, double UsualNotBest = 0, bool NewLayout = false,
                           double? Jumps = null, bool Foundation = false, double? Accuracy = null, bool Sliders = false, bool? Hidden = null, bool Leaving = false, bool? Yesterday = null, int TimesOnLastDay = 0, bool? SameDay = null,
                           bool Due = false, bool? AccurateAfterMiss = null, int Notes = 0, bool? Rests = null, double? Place = null)
        {
            /// <summary>
            /// How much one more day at it teaches: the misses there are to lose, by the share of them that a day takes away. Each doubling of the days takes the same share.
            /// </summary>
            public double Gain => -Math.Log(1 - Math.Min(Predicted ?? 0, 0.995)) * Math.Log2(1 + 1d / Math.Max(1, Tries));

            /// <summary>
            /// Which come before others in a Practice map once their misses are predicted: those with more of it.
            /// </summary>
            public double? Order => Place ?? Predicted;

            /// <summary>
            /// What comes first in a Practice map: 0 is back from the day before (<see cref="StuckYesterday"/>), then 1 is back from earlier today (<see cref="SameDayTrial"/>), and 2 is all the others.
            /// </summary>
            public int Turn => Yesterday == true ? 0 : Due ? 1 : 2;

            /// <summary>
            /// Whether its first try on a day was missed.
            /// </summary>
            public bool WasMissedOn(DateTime day) => LastDay == day && !PassedOnLastDay;

            /// <summary>
            /// Whether it was missed today and isn't to come back before tomorrow (<see cref="SameDayTrial"/>), or rests (<see cref="WithRests"/>).
            /// </summary>
            public bool Waits(DateTime today) => Rests == true || (SameDay == false && WasMissedOn(today));
        }

        /// <param name="Raw">The map as it was made.</param>
        /// <param name="Playable">The map as it's played in the ruleset, without mods.</param>
        public record Map(IBeatmap Raw, IBeatmap Playable)
        {
            /// <summary>
            /// When there's something to hit. Notes hit together are one.
            /// </summary>
            public double[] Starts { get; } = Playable.HitObjects.Select(o => o.StartTime).Distinct().Order().ToArray();
        }

        private readonly string ruleset;
        private readonly int rulesetId;
        private readonly Func<string, Map?> open;
        private readonly Func<HitObject, HitObject?, double> effortOf;
        private readonly int rewindsWhenStuck;

        /// <summary>
        /// Each play with what was recorded about it, oldest first.
        /// </summary>
        private readonly List<(JObject start, List<string> lines)> plays = new List<(JObject start, List<string> lines)>();

        /// <param name="lines">What was recorded.</param>
        /// <param name="ruleset">The ruleset's short name.</param>
        /// <param name="rulesetId">The ruleset's <see cref="RulesetInfo.OnlineID"/>.</param>
        /// <param name="open">Opens a map by its hash. Null if it isn't there any more.</param>
        /// <param name="effortOf">How much effort an object takes, given the one before it.</param>
        /// <param name="rewindsWhenStuck">How many misses in a row at a spot make the player stuck there.</param>
        public PracticeSpots(IEnumerable<string> lines, string ruleset, int rulesetId, Func<string, Map?> open, Func<HitObject, HitObject?, double>? effortOf = null, int rewindsWhenStuck = 5)
        {
            this.ruleset = ruleset;
            this.rulesetId = rulesetId;
            this.open = open;
            this.effortOf = effortOf ?? ((_, _) => 1);
            this.rewindsWhenStuck = rewindsWhenStuck;

            var byId = new Dictionary<string, List<string>>();

            foreach (string line in lines)
            {
                string id = PracticeHistory.IdOf(line);

                if (line.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal))
                {
                    if (PracticeHistory.Parse(line) is JObject start && (string?)start["ruleset"] == ruleset && (string?)start["map"] != null)
                        plays.Add((start, byId[id] = new List<string> { line }));
                }
                else if (byId.TryGetValue(id, out var play))
                    play.Add(line);
            }
        }

        private static string[] modsOf(JObject play) => (play["mods"] as JArray ?? new JArray()).Select(m => (string?)m["acronym"] ?? string.Empty).ToArray();

        private static string mapOf(JObject play) => (string)play["map"]!;

        /// <summary>
        /// The artist and title, without the difficulty.
        /// </summary>
        private static string songOf(JObject play)
        {
            string title = (string?)play["title"] ?? string.Empty;
            int difficulty = title.LastIndexOf(" [", StringComparison.Ordinal);

            return difficulty < 0 ? title : title[..difficulty];
        }

        /// <summary>
        /// The maps a play was on: more than one if it was the Practice map.
        /// </summary>
        private static IEnumerable<string> mapsOf(JObject play)
            => play["parts"] is JArray parts ? parts.OfType<JObject>().Select(p => (string?)p["map"]).OfType<string>().Distinct() : new[] { mapOf(play) };

        /// <summary>
        /// Every spot the player got stuck at, or kept missing from play to play, and hasn't learnt since.
        /// </summary>
        public IReadOnlyList<Spot> Find()
        {
            var result = new List<Spot>();
            var done = new Dictionary<string, (string song, Map map)>();

            // The latest first. Copies with only a section of a map, and the map they're from, have the same spots, which should only be there once.
            foreach (var group in plays.SelectMany(p => mapsOf(p.start).Select(m => (map: m, play: p))).GroupBy(p => p.map).OrderByDescending(g => plays.IndexOf(g.Last().play)))
            {
                if (open(group.Key) is not Map map || map.Starts.Length == 0)
                    continue;

                var direct = group.Select(p => p.play.start).LastOrDefault(p => mapOf(p) == group.Key);
                string song = direct == null ? string.Empty : songOf(direct);
                var shared = new Dictionary<string, SharedNotes>();

                if (direct != null)
                {
                    foreach (string other in plays.Select(p => p.start).Where(p => p["parts"] is not JArray && mapOf(p) != group.Key && songOf(p) == song).Select(mapOf).Distinct())
                    {
                        if ((done.TryGetValue(other, out var opened) ? opened.map : open(other)) is Map otherMap && SharedNotes.SectionsOf(map.Raw, otherMap.Raw) is { Count: > 0 } sections)
                            shared[other] = new SharedNotes(sections);
                    }
                }

                var spots = spotsOf(group.Key, map, earlierPlaysOf(group.Key, modsOf(group.Last().play.start), shared));

                result.AddRange(spots.Where(s => !shared.Any(o => done.ContainsKey(o.Key) && o.Value.Contains(s.Start) && o.Value.Contains(s.End))));
                done[group.Key] = (song, map);
            }

            return result;
        }

        /// <summary>
        /// Marks the spots the player got stuck at, or missed again, the last day they played before today and hasn't tried since. They come first in the day's first Practice map
        /// (2026-12-27, "we need to find a way to accelerate progress").
        /// </summary>
        /// <remarks>
        /// In the record, spots repeated until they were learnt took 53 s each and were passed at the first try on a later day 41% of the time; those left at the first clean pass took
        /// 29 s and were passed 45% of the time. So more of it on the same day leaves nothing, but only 36% of the spots came back the day after when there was a Practice map that day.
        /// Whether coming back then teaches more isn't known from it, so only half of the places do (<see cref="PracticeHalves"/>).
        /// </remarks>
        /// <param name="spots">What <see cref="Find"/> found.</param>
        /// <param name="today">The day it is (<see cref="PracticeHistory.DayOf"/>).</param>
        public IReadOnlyList<Spot> StuckYesterday(IReadOnlyList<Spot> spots, DateTime? today = null)
        {
            var day = today ?? PracticeHistory.DayOf(DateTime.UtcNow);

            // Days without a play don't count: after a week off it's what they were at when they stopped.
            var last = plays.Select(p => PracticeHistory.DayOf(((DateTime?)p.start["at"])?.ToUniversalTime() ?? default)).Where(d => d < day).DefaultIfEmpty().Max();

            return last == default
                ? spots
                : spots.Select(s => s.LastDay == last && !s.PassedOnLastDay ? s with { Yesterday = PracticeHalves.Has("yesterday", s.Map, s.Start) } : s).ToList();
        }

        private IReadOnlyList<EarlierPlay> earlierPlaysOf(string map, string[] mods, IReadOnlyDictionary<string, SharedNotes> shared)
        {
            var lines = plays.Where(p => mapsOf(p.start).Any(m => m == map || shared.ContainsKey(m))).SelectMany(outsideTimingParts);

            // Every play counts, whatever the mods and also without a rewind mod (2026-12-19: "make it get data for pratice maps using all the mods ... and just normal plays").
            return PracticeHistory.LastPlays(lines, map, ruleset, mods, shared, all: true, anyMods: true);
        }

        /// <summary>
        /// A spot that isn't learnt yet, from its first note up to the one after its last.
        /// </summary>
        private class OpenSpot
        {
            public int First;
            public int End;
            public int Tries;
            public int Passed;
            public int PassedInARow;
            public DateTime LastTried;

            /// <summary>
            /// The day of the last try that counted (<see cref="PracticeHistory.DayOf"/>), and whether it was passed.
            /// Only the first try of a day counts: later ones the same day show what's still fresh, not what stuck.
            /// </summary>
            public DateTime LastDay;

            public bool PassedOnLastDay;

            /// <summary>
            /// How many plays got to it on that day.
            /// </summary>
            public int TimesOnLastDay = 1;

            /// <summary>
            /// Where its notes were when it was first missed. It stays like that until it's learnt, as it would be something else to learn with every change.
            /// </summary>
            public RandomPlacement? Random;

            public readonly List<double> MissedAt = new List<double>();

            /// <summary>
            /// How many times in a row it has to be passed: enough that it isn't luck, going by how often it was passed when it still was missed as well.
            /// </summary>
            public int Needed
            {
                get
                {
                    double chance = (Passed - PassedInARow + 1) / (Tries - PassedInARow + 2d);

                    return Math.Clamp((int)Math.Ceiling(Math.Log(luck) / Math.Log(chance) - 0.001), least_passes, HardPlaces.PLAYS);
                }
            }

            /// <summary>
            /// The speed it was missed at, in the middle of all the times.
            /// </summary>
            public double UsualMiss => MissedAt.Count == 0 ? 0 : MissedAt.Order().ElementAt(MissedAt.Count / 2);

            public bool IsMostly(int first, int end) => Math.Min(End, end) - Math.Max(First, first) >= Math.Min(End - First, end - first) / 2d;
        }

        private static IEnumerable<Spot> spotsOf(string hash, Map map, IReadOnlyList<EarlierPlay> earlier, int rewindsWhenStuck)
        {
            double[] starts = map.Starts;
            var open = new List<OpenSpot>();

            // The first tries of each play so far and where they got stuck in it, and until when a note was learnt. Misses from before that don't make it a spot again.
            var history = new List<Dictionary<int, (double speed, bool missed)>>();
            var stuckIn = new List<List<(int first, int end)>>();
            int[] learntBefore = new int[starts.Length];

            var days = new List<DateTime>();

            foreach (var play in earlier.OrderBy(p => p.At))
            {
                var tries = new Dictionary<int, (double speed, bool missed)>();
                var day = PracticeHistory.DayOf(play.At);
                days.Add(day);

                foreach (var (note, speed, missed) in play.TriesOf(starts).first)
                    tries[note] = (speed, missed);

                history.Add(tries);

                var stuck = stuckAt(play, starts, rewindsWhenStuck).ToList();
                stuckIn.Add(stuck);

                foreach (var spot in open.ToArray())
                {
                    var here = Enumerable.Range(spot.First, spot.End - spot.First).Where(tries.ContainsKey).Select(i => tries[i]).ToList();
                    bool? passed = wasPassed(spot, history.Count - 1);

                    if (passed != null && play.At != default)
                    {
                        if (spot.LastDay == day)
                        {
                            spot.LastTried = play.At;
                            spot.TimesOnLastDay++;
                            continue;
                        }

                        spot.LastDay = day;
                        spot.TimesOnLastDay = 1;
                        spot.PassedOnLastDay = passed == true;
                    }

                    if (passed == false)
                    {
                        spot.Tries++;
                        spot.PassedInARow = 0;
                        spot.LastTried = play.At;
                        spot.MissedAt.AddRange(here.Where(t => t.missed).Select(t => t.speed).Take(1));
                    }
                    else if (passed == true)
                    {
                        spot.LastTried = play.At;

                        if (here.Average(t => t.speed) < spot.UsualMiss * as_fast)
                            continue;

                        spot.Tries++;
                        spot.Passed++;

                        if (++spot.PassedInARow < spot.Needed)
                            continue;

                        open.Remove(spot);

                        for (int i = spot.First; i < spot.End; i++)
                            learntBefore[i] = history.Count;
                    }
                }

                foreach (var (first, end) in stuck.Concat(missedAgainAndAgain(history, learntBefore, starts)))
                {
                    if (open.FirstOrDefault(s => s.IsMostly(first, end)) is OpenSpot known)
                    {
                        // Growing with every play would make it a whole passage in the end.
                        if (Math.Max(known.End, end) - Math.Min(known.First, first) <= Math.Max(known.End - known.First, end - first) * 1.5)
                            (known.First, known.End) = (Math.Min(known.First, first), Math.Max(known.End, end));
                        else
                            (known.First, known.End) = (first, end);

                        continue;
                    }

                    var missedHere = Enumerable.Range(first, end - first).Where(i => tries.TryGetValue(i, out var t) && t.missed).Select(i => tries[i].speed).Take(1);
                    var spot = new OpenSpot { First = first, End = end, Tries = 1, LastTried = play.At, LastDay = day, Random = play.PlacementAt(starts[end - 1]) };
                    spot.MissedAt.AddRange(missedHere);
                    open.Add(spot);
                }
            }

            // Two that grew into each other are one.
            foreach (var spot in open.OrderBy(s => s.End - s.First).ToArray())
            {
                if (open.Any(s => s != spot && s.IsMostly(spot.First, spot.End)))
                    open.Remove(spot);
            }

            return open.Select(s =>
            {
                // Slower ones too, as those predict the next one better than leaving them out. Only the first try of each day.
                var went = Enumerable.Range(learntBefore[s.End - 1], history.Count - learntBefore[s.End - 1]).Select(i => (day: days[i], passed: wasPassed(s, i)))
                                     .Where(t => t.passed != null).GroupBy(t => t.day == default ? (object)new object() : t.day).Select(g => g.First().passed!.Value).ToList();

                return new Spot(hash, starts[s.First], starts[s.End - 1], s.LastTried, went.Count, went.Count(passed => passed), Random: s.Random, LastDay: s.LastDay,
                                PassedOnLastDay: s.PassedOnLastDay, TimesOnLastDay: s.TimesOnLastDay, Notes: s.End - s.First);
            });

            // Null if most of it wasn't played.
            bool? wasPassed(OpenSpot spot, int play)
            {
                var here = Enumerable.Range(spot.First, spot.End - spot.First).Where(history[play].ContainsKey).Select(i => history[play][i]).ToList();

                if (here.Any(t => t.missed) || stuckIn[play].Any(s => spot.IsMostly(s.first, s.end)))
                    return false;

                return here.Count >= (spot.End - spot.First) * 0.8 ? true : null;
            }
        }

        /// <summary>
        /// The spots that are hardest for the player: those they pass on the first try less often than they pass all of these on average, the one they pass least first.
        /// </summary>
        /// <remarks>
        /// The others are still to learn, but when one of them comes up there's a good chance that it's passed right away, and nothing learnt from it. Once they're missed again, they're here again.
        /// </remarks>
        /// <param name="spots">The spots to choose from.</param>
        /// <param name="today">The day it is (<see cref="PracticeHistory.DayOf"/>). Spots not tried yet today come first, then those missed at the first try today.</param>
        /// <remarks>
        /// A spot passed at the first try the last day it was tried is left out, until it's missed again: what happened the last time says most (2026-12-19: "there are still
        /// sections that i pass first or second try", then "it should not have parts that easy at all"). In the record, a part passed at the first try the last time it came was
        /// passed at the first try again 56% of the time in osu! and 50% in mania, one missed then only 25% and 17%, a part never in a Practice map before 21%.
        /// </remarks>
        /// <param name="chances">How likely each is missed at the first try the next time (<see cref="PartPrediction"/>): each gets its chance, and once that predicts better
        /// than the last result alone, they're chosen by it (<see cref="LikeliestMissed"/>). Null to leave them as they are.</param>
        /// <returns>Before them, all of those that come back from the day before (<see cref="StuckYesterday"/>) or from earlier today, however hard they are. Without those that wait for tomorrow (<see cref="SameDayTrial"/>).</returns>
        public static IReadOnlyList<Spot> Hardest(IReadOnlyCollection<Spot> spots, DateTime? today = null, PartPrediction.Chances? chances = null)
        {
            var back = spots.Where(s => s.Turn < 2).Select(s => chances?.With(s) ?? s).OrderBy(s => s.Turn).ThenByDescending(s => s.Order ?? 0).ThenBy(s => s.LastTried);

            // Left out only now, so the others are chosen as they'd be with them.
            var day = today ?? PracticeHistory.DayOf(DateTime.UtcNow);

            return back.Concat(hardest(spots, today, chances).Where(s => s.Turn == 2 && !s.Waits(day))).ToList();
        }

        /// <summary>
        /// Puts those of the hardest spots first that teach the player most (<see cref="Spot.Gain"/>), and finds those practised so often that others take their room in the map for that.
        /// Half of these rest (<see cref="PracticeHalves"/>), for as many days as they were practised on, and are back where they were for a day then. The others stay where they were.
        /// </summary>
        /// <remarks>
        /// In the record (2026-12-31), 17 of 196 osu! parts had half of the time spent at parts, those in a map had been practised on 6 or 7 days, and 8 in 10 were the same as the day before.
        /// Each doubling of the days a part had come took a fifth of its misses away, so the tenth time teaches a part of what the second does. In this order, with half of them resting, a map
        /// had 17 parts instead of 14, practised on 2 days or so. The next time they really were played, 78% were missed (76% before), with 21 misses a minute instead of 14. In mania 71% (56%), with 12 instead of 9.
        ///
        /// Those with fewer notes than most come last: they were predicted to be missed 66% of the time and were 19%.
        ///
        /// Whether the ones that rest lose anything isn't known from that: it shows when they're back, next to the half that came every day until then. As long as they were practised on,
        /// as what took more days to learn is kept longer, and without an end a hard one would only be back after weeks.
        /// </remarks>
        /// <param name="spots">What <see cref="Find"/> found, each with its chance (<see cref="Spot.Predicted"/>), which has to be good enough to choose by (<see cref="PartPrediction.Chooses"/>).</param>
        /// <param name="today">The day it is (<see cref="PracticeHistory.DayOf"/>). What was tried today already never rests: whether that comes back is for <see cref="SameDayTrial"/>.</param>
        /// <param name="lengthOf">How long one takes in the map.</param>
        /// <param name="length">How long the map gets. None of them rests if everything fits.</param>
        public static IReadOnlyList<Spot> WithRests(IReadOnlyList<Spot> spots, DateTime today, Func<Spot, double> lengthOf, double? length)
        {
            var before = LikeliestMissed(spots);

            if (before.Count == 0)
                return spots;

            int usualNotes = spots.Select(s => s.Notes).Order().ElementAt(spots.Count / 2);
            var after = before.OrderByDescending(s => s.Notes >= usualNotes).ThenByDescending(s => s.Gain).ToList();

            var fits = thoseThatFit(after).ToHashSet();
            var gone = thoseThatFit(before).Where(s => !fits.Contains(s) && s.LastDay < today)
                                           .ToDictionary(s => s, s => PracticeHalves.Has("worn", s.Map, s.Start) && (today - s.LastDay).TotalDays <= s.Tries);

            after.RemoveAll(gone.ContainsKey);

            for (int i = 0; i < before.Count; i++)
            {
                if (gone.TryGetValue(before[i], out bool rests) && !rests)
                    after.Insert(Math.Min(i, after.Count), before[i]);
            }

            // They only change places among themselves, so what else is in the map comes where it did.
            var places = after.Select((s, i) => (s, i)).ToDictionary(s => s.s, s => before[s.i].Predicted);

            return spots.Select(s => s with { Rests = gone.TryGetValue(s, out bool rests) ? rests : null, Place = places.GetValueOrDefault(s) }).ToList();

            IEnumerable<Spot> thoseThatFit(IEnumerable<Spot> all)
            {
                double taken = 0;

                foreach (var spot in all)
                {
                    double takes = lengthOf(spot);

                    if (taken > 0 && taken + takes > length)
                        yield break;

                    taken += takes;
                    yield return spot;
                }
            }
        }

        private static IReadOnlyList<Spot> hardest(IReadOnlyCollection<Spot> spots, DateTime? today, PartPrediction.Chances? chances)
        {
            if (chances != null)
            {
                var predicted = spots.Select(chances.With).ToList();

                if (chances.Chooses)
                    return LikeliestMissed(predicted);

                // Chosen as before, with what was predicted written down to measure it by.
                spots = predicted;
            }

            double usual = spots.Sum(s => s.Passed) / Math.Max(1d, spots.Sum(s => s.Tries));
            var day = today ?? PracticeHistory.DayOf(DateTime.UtcNow);

            return spots.Where(s => !s.PassedOnLastDay)
                        .Select(s => (spot: s, chance: (s.Passed + usual_tries * usual) / (s.Tries + usual_tries)))
                        .Where(s => s.chance <= usual + 1e-9)
                        .OrderBy(s => s.spot.LastDay == day).ThenBy(s => s.chance).ThenBy(s => s.spot.LastTried).Select(s => s.spot).ToList();
        }

        /// <summary>
        /// The spots likeliest to be missed at the first try the next time, likeliest first, by their predicted chance (<see cref="Spot.Predicted"/>, see <see cref="PartPrediction"/>):
        /// of those not passed at the first try the last time, the ones at least as likely to be missed as those on average, as <see cref="Hardest"/> keeps the hardest;
        /// and of those passed the last time, the ones as likely to be missed as the least likely of those kept.
        /// </summary>
        /// <remarks>
        /// A spot passed at the first try is left out until it's likely missed again (2026-12-20: "it should not have parts that easy at all", "the objective its perfect prediction").
        /// Its chance rises with the time since it was passed as much as the player's own record says they forget, so it comes back after that long, never after a fixed number of days.
        /// Those that changed places (<see cref="WithRests"/>) are in that order.
        /// </remarks>
        public static IReadOnlyList<Spot> LikeliestMissed(IReadOnlyList<Spot> spots)
        {
            if (spots.Count == 0)
                return spots;

            double chanceOf(Spot spot) => spot.Predicted ?? 0;

            var others = spots.Where(s => !s.PassedOnLastDay).ToList();
            double usual = (others.Count > 0 ? others : spots).Average(chanceOf);
            var kept = others.Where(s => chanceOf(s) >= usual - 1e-9).ToHashSet();

            // What the round would hold anyway, without those passed the last time.
            double least = kept.Count > 0 ? kept.Min(chanceOf) : usual;

            return spots.Where(s => kept.Contains(s) || (s.PassedOnLastDay && chanceOf(s) >= least - 1e-9))
                        .OrderByDescending(s => s.Order ?? 0).ThenBy(s => s.LastTried).ToList();
        }

        private IEnumerable<Spot> spotsOf(string hash, Map map, IReadOnlyList<EarlierPlay> earlier) => spotsOf(hash, map, earlier, rewindsWhenStuck);

        /// <summary>
        /// Where the player got stuck in a play: the spots that were repeated, or the same for a mod that only rewinds.
        /// </summary>
        private static IEnumerable<(int first, int end)> stuckAt(EarlierPlay play, double[] starts, int rewindsWhenStuck)
        {
            int noteAfter(double time)
            {
                int index = Array.BinarySearch(starts, time);
                return index < 0 ? ~index : index;
            }

            bool repeating = false;
            var missed = new List<double>();

            foreach (var e in play.Events)
            {
                switch (e.Type)
                {
                    case EarlierPlay.EventType.Spot:
                        repeating = true;
                        missed.Clear();

                        int first = noteAfter(e.Time - 1);
                        int end = noteAfter(e.End);

                        if (end > first)
                            yield return (first, end);
                        break;

                    case EarlierPlay.EventType.Learnt:
                        repeating = false;
                        break;

                    case EarlierPlay.EventType.Miss when !repeating:
                        if (missed.Count > 0 && Math.Abs(e.Time - missed[^1]) > same_spot)
                            missed.Clear();

                        missed.Add(e.Time);

                        if (missed.Count == rewindsWhenStuck)
                            yield return around(noteAfter(missed.Min() - 1), noteAfter(missed.Max() - 1), starts);
                        break;
                }
            }
        }

        private static (int first, int end) around(int firstMissed, int lastMissed, double[] starts)
        {
            int first = Math.Min(firstMissed, starts.Length - 1);

            for (int i = 0; i < run_up && first > 0 && starts[first] - starts[first - 1] <= same_spot; i++)
                first--;

            return (first, Math.Min(lastMissed, starts.Length - 1) + 1);
        }

        /// <summary>
        /// Places that were missed on the first try in so many of the latest plays that there wouldn't be a single one in the whole map if they were no harder than the rest.
        /// </summary>
        private static IEnumerable<(int first, int end)> missedAgainAndAgain(List<Dictionary<int, (double speed, bool missed)>> history, int[] learntBefore, double[] starts)
        {
            int doneUntil = -1;

            foreach (int note in history[^1].Where(t => t.Value.missed).Select(t => t.Key).Order())
            {
                if (note <= doneUntil)
                    continue;

                int from = note, to = note;

                while (from > 0 && starts[note] - starts[from - 1] <= same_spot / 2)
                    from--;

                while (to + 1 < starts.Length && starts[to + 1] - starts[note] <= same_spot / 2)
                    to++;

                int notes = to - from + 1;
                int missedIn = 0;
                var chances = new List<double>();
                int lastMissed = note;
                int firstMissed = note;

                foreach (var play in history.Skip(learntBefore[note]).Reverse().Where(p => p.ContainsKey(note)).Take(HardPlaces.PLAYS))
                {
                    var here = Enumerable.Range(from, notes).Where(i => play.TryGetValue(i, out var t) && t.missed).ToList();
                    double rate = (play.Values.Count(t => t.missed) + 1d) / (play.Count + 30);

                    chances.Add(1 - Math.Pow(1 - rate, notes));

                    if (here.Count == 0)
                        continue;

                    missedIn++;
                    firstMissed = Math.Min(firstMissed, here.Min());
                    lastMissed = Math.Max(lastMissed, here.Max());
                }

                if (missedIn < 2 || chanceOfAtLeast(missedIn, chances) * starts.Length / notes >= 1)
                    continue;

                doneUntil = to;
                yield return around(firstMissed, lastMissed, starts);
            }
        }

        /// <summary>
        /// How likely something happens at least so many times, if it can each time with its own chance.
        /// </summary>
        private static double chanceOfAtLeast(int times, IReadOnlyList<double> chances)
        {
            double[] distribution = new double[chances.Count + 1];
            distribution[0] = 1;

            foreach (double chance in chances)
            {
                for (int i = distribution.Length - 1; i > 0; i--)
                    distribution[i] = distribution[i] * (1 - chance) + distribution[i - 1] * chance;

                distribution[0] *= 1 - chance;
            }

            return distribution.Skip(times).Sum();
        }

        /// <summary>
        /// What was recorded about a play, without what happened in the parts of a Practice map chosen for the player's timing (<see cref="Beatmaps.PracticePart.Timing"/>).
        /// A hit that isn't the best counts as missing there, which says nothing about what the player misses: <see cref="TimingSpots"/> follows those parts by the timing of each hit.
        /// Otherwise a place practised for its timing became a spot for misses, where a 100 is fine, and that was an easy part (2026-12-20: "it should not have parts that easy at all").
        /// </summary>
        private static IEnumerable<string> outsideTimingParts((JObject start, List<string> lines) play)
        {
            var timing = play.start["parts"] is JArray parts
                ? parts.OfType<JObject>().Where(p => (bool?)p["timing"] == true && (double?)p["at"] != null && (double?)p["start"] != null && (double?)p["end"] != null)
                       .Select(p => (from: (double)p["at"]! - 1, to: (double)p["at"]! + (double)p["end"]! - (double)p["start"]! + 1)).ToArray()
                : Array.Empty<(double from, double to)>();

            if (timing.Length == 0)
                return play.lines;

            return play.lines.Where((line, i) => i == 0 || !inTiming(line));

            bool inTiming(string line)
            {
                if (!at_a_place.Any(type => line.StartsWith($"{{\"t\":\"{type}\"", StringComparison.Ordinal)) || PracticeHistory.Parse(line) is not JObject parsed)
                    return false;

                double? place = (double?)parsed["missed"] ?? (double?)parsed["start"] ?? (double?)parsed["from"];
                return place is double time && timing.Any(t => time >= t.from && time <= t.to);
            }
        }

        /// <summary>
        /// The kinds of lines about something at a place in a map: a miss, a spot being repeated, a pass of it.
        /// </summary>
        private static readonly string[] at_a_place = { "rewind", "slip", "section", "clean", "left", "back", "backRewind", "backSlip", "backClean", "backDone" };

        /// <summary>
        /// Every first try in the plays of a ruleset, with how early or late it was (<see cref="PracticeLog.NOTES_FILENAME"/>), for <see cref="TimingSpots"/>.
        /// </summary>
        /// <param name="storage">Where the record is.</param>
        /// <param name="ruleset">The ruleset's short name.</param>
        public static IReadOnlyList<string> NotesOf(Storage storage, string ruleset)
        {
            var lines = new List<string>();
            string ofRuleset = $"\"ruleset\":\"{ruleset}\"";

            try
            {
                if (!storage.Exists(PracticeLog.NOTES_FILENAME))
                    return lines;

                using (var stream = storage.GetStream(PracticeLog.NOTES_FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    while (reader.ReadLine() is string line)
                    {
                        if (line.Contains(ofRuleset, StringComparison.Ordinal))
                            lines.Add(line);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log($"Couldn't read the timing of earlier plays: {e.Message}");
            }

            return lines;
        }

        /// <param name="Time">When the note is, in the map that was played.</param>
        /// <param name="Offset">How early (-) or late (+) it was hit, in the map's own time, which is what its hit windows judge. Null if it wasn't timed.</param>
        /// <param name="Missed">Whether it was missed, or counted as missing in a part for timing.</param>
        /// <param name="Speed">The speed it was played at.</param>
        private record struct NoteTry(double Time, double? Offset, bool Missed, double Speed);

        /// <summary>
        /// How a note went at the first try in a play, for its timing. The worse one counts where there are more (a chord, or a part that's twice in a Practice map).
        /// </summary>
        private enum Timed
        {
            Best,
            NotBest,
            Missed,
        }

        /// <summary>
        /// The first tries of each play there are notes of, by the play's id.
        /// </summary>
        private Dictionary<string, List<NoteTry>> triesById(IEnumerable<string> notes)
        {
            var ids = plays.Select(p => (string?)p.start["id"]).OfType<string>().ToHashSet();
            var result = new Dictionary<string, List<NoteTry>>();

            foreach (string line in notes)
            {
                string id = PracticeHistory.IdOf(line);

                if (!ids.Contains(id) || !line.StartsWith("{\"t\":\"notes\"", StringComparison.Ordinal) || PracticeHistory.Parse(line)?["tries"] is not JArray tries)
                    continue;

                var list = result[id] = new List<NoteTry>();

                foreach (var t in tries.OfType<JArray>())
                {
                    if (t.Count < 4 || (double?)t[0] is not double time)
                        continue;

                    double speed = (double?)t[3] ?? 1;

                    // Recorded in real milliseconds, the offset is the speed times that in the map's own time.
                    list.Add(new NoteTry(time, (double?)t[1] * speed, (int?)t[2] == 1, speed));
                }
            }

            return result;
        }

        /// <summary>
        /// How many hits that aren't the best a pass through a part for timing may have: fewer than the player usually has in so many notes, so they pass it by beating their usual
        /// (2026-12-20). None where the usual share isn't known.
        /// </summary>
        /// <param name="usualShare">The player's usual share of hits that aren't the best (<see cref="Beatmaps.PracticePart.UsualNotBest"/>).</param>
        /// <param name="notes">How many notes there are in the pass.</param>
        public static int AllowedNotBest(double usualShare, int notes) => Math.Max(0, (int)Math.Ceiling(usualShare * notes - 1e-9) - 1);

        /// <summary>
        /// The places where the player's first-try hits are most often not the best there is (osu!'s 300, taiko's GREAT, mania's best judgement; catch has no timing), more often than
        /// at their other notes. The Practice map has them after the parts for misses, and in them hits that aren't the best count as missing once there are as many as the player usually has
        /// (<see cref="ModRewind.MissesTheBest"/>).
        /// (2026-12-20, "do all of them" to "Accuracy, not only misses. Getting good also means turning 100s into 300s", after "it should not have parts that easy at all".)
        /// </summary>
        /// <remarks>
        /// A place is one when that happened there in two of the latest plays at least, as once can be luck, like <see cref="missedAgainAndAgain"/>. It's as long as a spot for misses
        /// (<see cref="around"/>), every earlier play counts as for misses (other maps with the same notes, any mods), and it's passed and learnt by the same rule, where passing is
        /// no miss and fewer hits that aren't the best than usual (<see cref="AllowedNotBest"/>). Hits are judged by the map's own hit windows, at its overall difficulty.
        /// They're ranked by the share of hits there that weren't the best, taken towards the player's usual share as if there had been <see cref="usual_tries"/> plays more like
        /// all the others (as <see cref="Hardest"/> does with passes), and only those above the usual share are kept. One passed at the first try on its last day is left out, as there.
        /// </remarks>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/> (see <see cref="NotesOf"/>).</param>
        /// <param name="notHere">The parts there are for misses: a place that's one of those isn't one for timing.</param>
        /// <param name="today">The day it is (<see cref="PracticeHistory.DayOf"/>). Places not tried yet today come first.</param>
        /// <returns>The places, most often off first, each with <see cref="Spot.Timing"/> and the chance that not every note of it is hit the best at the next first try
        /// (<see cref="Spot.Predicted"/>).</returns>
        public IReadOnlyList<Spot> TimingSpots(IEnumerable<string> notes, IEnumerable<Spot> notHere, DateTime? today = null)
        {
            var tries = triesById(notes);
            var found = new List<(Spot spot, int notBest, int hits, int timed)>();
            var done = new Dictionary<string, Map>();
            int allHits = 0, allNotBest = 0;

            if (tries.Count == 0)
                return Array.Empty<Spot>();

            // The latest first, and what maps with the same notes have only once, as for misses (see Find).
            foreach (var group in plays.SelectMany(p => mapsOf(p.start).Select(m => (map: m, play: p))).GroupBy(p => p.map).OrderByDescending(g => plays.IndexOf(g.Last().play)))
            {
                if (open(group.Key) is not Map map || map.Starts.Length == 0)
                    continue;

                var direct = group.Select(p => p.play.start).LastOrDefault(p => mapOf(p) == group.Key);
                var shared = new Dictionary<string, SharedNotes>();

                if (direct != null)
                {
                    foreach (string other in plays.Select(p => p.start).Where(p => p["parts"] is not JArray && mapOf(p) != group.Key && songOf(p) == songOf(direct)).Select(mapOf).Distinct())
                    {
                        if ((done.TryGetValue(other, out var opened) ? opened : open(other)) is Map otherMap && SharedNotes.SectionsOf(map.Raw, otherMap.Raw) is { Count: > 0 } sections)
                            shared[other] = new SharedNotes(sections);
                    }
                }

                double[] starts = map.Starts;
                var windows = windowsOf(map);
                var history = new List<Dictionary<int, (Timed how, double speed)>>();
                var days = new List<DateTime>();
                var openSpots = new List<OpenSpot>();
                int[] learntBefore = new int[starts.Length];

                foreach (var (start, _) in plays.Where(p => mapsOf(p.start).Any(m => m == group.Key || shared.ContainsKey(m))))
                {
                    if ((string?)start["id"] is not string id || !tries.TryGetValue(id, out var played))
                        continue;

                    var timeHere = timesIn(start, group.Key, shared);
                    var here = new Dictionary<int, (Timed how, double speed)>();

                    foreach (var t in played)
                    {
                        if (timeHere(t.Time) is not double time || noteAt(starts, time) is not (>= 0 and int note))
                            continue;

                        Timed? how = t.Offset is double offset
                            ? windows[note] is HitWindows w ? t.Missed || w.ResultFor(offset) != w.ResultFor(0) ? Timed.NotBest : Timed.Best : null
                            : t.Missed ? Timed.Missed : null;

                        if (how is Timed went && (!here.TryGetValue(note, out var before) || before.how < went))
                            here[note] = (went, t.Speed);
                    }

                    if (here.Count == 0)
                        continue;

                    // The usual share is of each play once: not again for a map with the same notes.
                    if (!shared.ContainsKey(mapOf(start)))
                    {
                        allHits += here.Values.Count(h => h.how != Timed.Missed);
                        allNotBest += here.Values.Count(h => h.how == Timed.NotBest);
                    }

                    history.Add(here);
                    var at = ((DateTime?)start["at"])?.ToUniversalTime() ?? default;
                    var day = PracticeHistory.DayOf(at);
                    days.Add(day);

                    // Passed and learnt as the spots for misses are (see spotsOf), with every note hit the best there is.
                    foreach (var spot in openSpots.ToArray())
                    {
                        bool? passed = passedAt(spot, history.Count - 1);

                        if (passed != null && at != default)
                        {
                            if (spot.LastDay == day)
                            {
                                spot.LastTried = at;
                                continue;
                            }

                            spot.LastDay = day;
                            spot.PassedOnLastDay = passed == true;
                        }

                        if (passed == false)
                        {
                            spot.Tries++;
                            spot.PassedInARow = 0;
                            spot.LastTried = at;
                            spot.MissedAt.AddRange(notesOf(spot).Where(i => here.TryGetValue(i, out var h) && h.how != Timed.Best).Select(i => here[i].speed).Take(1));
                        }
                        else if (passed == true)
                        {
                            spot.LastTried = at;

                            if (notesOf(spot).Where(here.ContainsKey).Average(i => here[i].speed) < spot.UsualMiss * as_fast)
                                continue;

                            spot.Tries++;
                            spot.Passed++;

                            if (++spot.PassedInARow < spot.Needed)
                                continue;

                            openSpots.Remove(spot);

                            for (int i = spot.First; i < spot.End; i++)
                                learntBefore[i] = history.Count;
                        }
                    }

                    foreach (var (first, end) in offAgainAndAgain(history, learntBefore, starts))
                    {
                        if (openSpots.FirstOrDefault(s => s.IsMostly(first, end)) is OpenSpot known)
                        {
                            // Growing with every play would make it a whole passage in the end.
                            if (Math.Max(known.End, end) - Math.Min(known.First, first) <= Math.Max(known.End - known.First, end - first) * 1.5)
                                (known.First, known.End) = (Math.Min(known.First, first), Math.Max(known.End, end));
                            else
                                (known.First, known.End) = (first, end);

                            continue;
                        }

                        var spot = new OpenSpot { First = first, End = end, Tries = 1, LastTried = at, LastDay = day };
                        spot.MissedAt.AddRange(Enumerable.Range(first, end - first).Where(i => here.TryGetValue(i, out var h) && h.how != Timed.Best).Select(i => here[i].speed).Take(1));
                        openSpots.Add(spot);
                    }
                }

                // Two that grew into each other are one.
                foreach (var spot in openSpots.OrderBy(s => s.End - s.First).ToArray())
                {
                    if (openSpots.Any(s => s != spot && s.IsMostly(spot.First, spot.End)))
                        openSpots.Remove(spot);
                }

                foreach (var s in openSpots)
                {
                    int since = learntBefore[s.End - 1];
                    var states = history.Skip(since).SelectMany(p => notesOf(s).Where(p.ContainsKey).Select(i => p[i].how)).ToList();

                    // Only the first try of each day, as for misses.
                    var went = Enumerable.Range(since, history.Count - since).Select(i => (day: days[i], passed: passedAt(s, i)))
                                         .Where(t => t.passed != null).GroupBy(t => t.day == default ? (object)new object() : t.day).Select(g => g.First().passed!.Value).ToList();

                    var spot = new Spot(group.Key, starts[s.First], starts[s.End - 1], s.LastTried, went.Count, went.Count(passed => passed), LastDay: s.LastDay,
                        PassedOnLastDay: s.PassedOnLastDay, Timing: true);

                    if (!shared.Any(o => done.ContainsKey(o.Key) && o.Value.Contains(spot.Start) && o.Value.Contains(spot.End)))
                        found.Add((spot, states.Count(h => h == Timed.NotBest), states.Count(h => h != Timed.Missed), notesOf(s).Count(i => windows[i] != null)));
                }

                done[group.Key] = map;

                // Null if most of it wasn't played.
                bool? passedAt(OpenSpot spot, int play)
                {
                    var went = notesOf(spot).Where(history[play].ContainsKey).Select(i => history[play][i].how).ToList();

                    // Passed with fewer hits that aren't the best than the player usually has, and no miss (2026-12-20: "whathever its the best for improving the player",
                    // to every hit the best, which at their timing is about one try in 400 for ten notes, or fewer than usual).
                    if (went.Any(h => h == Timed.Missed) || went.Count(h => h == Timed.NotBest) >= AllowedNotBest(allHits == 0 ? 0 : allNotBest / (double)allHits, went.Count) + 1)
                        return false;

                    return went.Count > 0 && went.Count >= notesOf(spot).Count(i => windows[i] != null) * 0.8 ? true : null;
                }
            }

            double usual = allHits == 0 ? 0 : allNotBest / (double)allHits;
            var thisDay = today ?? PracticeHistory.DayOf(DateTime.UtcNow);
            var forMisses = notHere.ToList();

            return found.Where(f => f.timed > 0)
                        .Select(f => (f.spot, f.timed, share: (f.notBest + usual_tries * f.timed * usual) / (f.hits + usual_tries * f.timed)))
                        .Where(f => f.share > usual + 1e-9 && !f.spot.PassedOnLastDay && !forMisses.Any(s => s.Map == f.spot.Map && s.Start <= f.spot.End && s.End >= f.spot.Start))
                        .OrderBy(f => f.spot.LastDay == thisDay).ThenByDescending(f => f.share).ThenBy(f => f.spot.LastTried)
                        .Select(f => f.spot with { Predicted = moreThan(AllowedNotBest(usual, f.timed), f.timed, f.share), UsualNotBest = usual }).ToList();

            // The chance of more than so many of n hits not the best, each with that chance.
            static double moreThan(int allowed, int n, double chance)
            {
                double atMost = 0, term = Math.Pow(1 - chance, n);

                for (int k = 0; k <= Math.Min(allowed, n); k++)
                {
                    atMost += term;
                    term *= (n - k) / (k + 1d) * chance / Math.Max(1 - chance, 1e-9);
                }

                return Math.Clamp(1 - atMost, 0, 1);
            }

            static IEnumerable<int> notesOf(OpenSpot spot) => Enumerable.Range(spot.First, spot.End - spot.First);
        }

        /// <summary>
        /// Where the notes of a play are in a map: at the same time in the map itself and in one with the same notes, and where their part is from in a Practice map.
        /// Null for those that aren't in it.
        /// </summary>
        private static Func<double, double?> timesIn(JObject play, string hash, IReadOnlyDictionary<string, SharedNotes> shared)
        {
            string played = mapOf(play);

            if (played == hash)
                return time => time;

            if (shared.TryGetValue(played, out var common))
                return time => common.Contains(time) ? time : null;

            var parts = (play["parts"] as JArray)?.OfType<JObject>()
                                                  .Where(p => (string?)p["map"] == hash && (double?)p["at"] != null && (double?)p["start"] != null && (double?)p["end"] != null)
                                                  .Select(p => (at: (double)p["at"]!, start: (double)p["start"]!, end: (double)p["end"]!)).ToArray()
                        ?? Array.Empty<(double at, double start, double end)>();

            return time =>
            {
                // As PracticePart.Contains has it.
                foreach (var part in parts)
                {
                    if (time >= part.at - 1 && time <= part.at + part.end - part.start + 1)
                        return time - part.at + part.start;
                }

                return null;
            };
        }

        /// <summary>
        /// The note at a time, or -1 if there's none. Times in the record are rounded, so within a millisecond, as <see cref="Beatmaps.PracticePart.Contains"/> has it.
        /// </summary>
        private static int noteAt(double[] starts, double time)
        {
            int index = Array.BinarySearch(starts, time);

            if (index >= 0)
                return index;

            index = ~index;

            if (index < starts.Length && starts[index] - time <= 1)
                return index;

            return index > 0 && time - starts[index - 1] <= 1 ? index - 1 : -1;
        }

        /// <summary>
        /// The hit windows each note of a map is judged by for its timing. Null where it has none (catch, spinners), or where something else is judged by its timing at the same time
        /// that isn't where a note begins, like the end of a long note in mania: a try there can't be told apart from the note's.
        /// </summary>
        private static HitWindows?[] windowsOf(Map map)
        {
            double[] starts = map.Starts;
            var windows = new HitWindows?[starts.Length];
            bool[] unclear = new bool[starts.Length];

            foreach (var hitObject in map.Playable.HitObjects)
                add(hitObject, hitObject.StartTime);

            for (int i = 0; i < starts.Length; i++)
            {
                if (unclear[i])
                    windows[i] = null;
            }

            return windows;

            void add(HitObject hitObject, double begins)
            {
                if (hitObject.HitWindows is HitWindows hitWindows && hitWindows != HitWindows.Empty && hitObject.Judgement.MaxResult.IsBasic() && noteAt(starts, hitObject.StartTime) is (>= 0 and int note))
                {
                    if (hitObject.StartTime == begins)
                        windows[note] ??= hitWindows;
                    else
                        unclear[note] = true;
                }

                foreach (var nested in hitObject.NestedHitObjects)
                    add(nested, begins);
            }
        }

        /// <summary>
        /// Places where the first-try hits weren't the best there is in two of the latest plays at least, as once can be luck (see <see cref="least_passes"/>),
        /// around each note that wasn't in the last one. As long as a spot for misses there would be (see <see cref="missedAgainAndAgain"/>).
        /// </summary>
        private static IEnumerable<(int first, int end)> offAgainAndAgain(List<Dictionary<int, (Timed how, double speed)>> history, int[] learntBefore, double[] starts)
        {
            int doneUntil = -1;

            foreach (int note in history[^1].Where(t => t.Value.how == Timed.NotBest).Select(t => t.Key).Order())
            {
                if (note <= doneUntil)
                    continue;

                int from = note, to = note;

                while (from > 0 && starts[note] - starts[from - 1] <= same_spot / 2)
                    from--;

                while (to + 1 < starts.Length && starts[to + 1] - starts[note] <= same_spot / 2)
                    to++;

                int offIn = 0;
                int firstOff = note;
                int lastOff = note;

                foreach (var play in history.Skip(learntBefore[note]).Reverse().Where(p => p.ContainsKey(note)).Take(HardPlaces.PLAYS))
                {
                    var here = Enumerable.Range(from, to - from + 1).Where(i => play.TryGetValue(i, out var t) && t.how == Timed.NotBest).ToList();

                    if (here.Count == 0)
                        continue;

                    offIn++;
                    firstOff = Math.Min(firstOff, here.Min());
                    lastOff = Math.Max(lastOff, here.Max());
                }

                if (offIn < least_passes)
                    continue;

                doneUntil = to;
                yield return around(firstOff, lastOff, starts);
            }
        }

        /// <summary>
        /// The catalog learnt last for each ruleset (by its short name), with what it was learnt from, for the plays that come next and so it's learnt only once.
        /// </summary>
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string from, ShapeCatalog catalog)> CATALOGS =
            new System.Collections.Concurrent.ConcurrentDictionary<string, (string, ShapeCatalog)>();

        private ShapeCatalog? catalog;

        /// <summary>
        /// The shapes the player misses more or less than the speed model expects (<see cref="ShapeCatalog"/>), learnt from their first tries.
        /// The same first tries give the same catalog without learning it again.
        /// </summary>
        /// <param name="mayBeOlder">Whether one learnt from an older record will do, as the player is waiting: it's learnt again the next time it isn't asked for like this.</param>
        public ShapeCatalog Catalog(bool mayBeOlder = false)
        {
            if (catalog != null)
                return catalog;

            string from = catalogKey();

            if (CATALOGS.TryGetValue(ruleset, out var known) && (known.from == from || mayBeOlder))
                return catalog = known.catalog;

            if (loadCatalog(mayBeOlder ? null : from) is var (saved, savedFrom))
            {
                CATALOGS[ruleset] = (savedFrom, saved);
                return catalog = saved;
            }

            catalog = ShapeCatalog.Fit(rulesetId, ShapeTries());
            CATALOGS[ruleset] = (from, catalog);
            saveCatalog(from, catalog);
            return catalog;
        }

        /// <summary>
        /// Where the learnt catalog is kept between starts of the game, so it's learnt again only when there are other plays to learn from
        /// (2026-12-18: learning it at each start made the first Practice map of a session wait for "Updating"). Null to learn it each time.
        /// </summary>
        public Storage? CatalogStorage { get; init; }

        private string catalogFile => $"shape-catalog-{ruleset}.json";

        /// <summary>
        /// What the catalog is learnt from, in short: the plays outside the Practice map, and how it's learnt.
        /// </summary>
        private string catalogKey()
        {
            var outside = plays.Where(p => p.start["parts"] is not JArray).ToList();

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            foreach (var (_, lines) in outside)
            {
                foreach (string line in lines)
                    hash.AppendData(Encoding.UTF8.GetBytes(line + "\n"));
            }

            return $"{ShapeCatalog.FORMAT} {outside.Count} {Convert.ToHexString(hash.GetHashAndReset())}";
        }

        private (ShapeCatalog catalog, string from)? loadCatalog(string? from)
        {
            if (CatalogStorage == null || !CatalogStorage.Exists(catalogFile))
                return null;

            try
            {
                using var reader = new StreamReader(CatalogStorage.GetStream(catalogFile, FileAccess.Read, FileMode.Open));
                return ShapeCatalog.Load(reader.ReadToEnd(), rulesetId, from);
            }
            catch (Exception)
            {
                // Learnt again, and saved over.
                return null;
            }
        }

        private void saveCatalog(string from, ShapeCatalog learnt)
        {
            if (CatalogStorage == null)
                return;

            try
            {
                using var writer = new StreamWriter(CatalogStorage.CreateFileSafely(catalogFile));
                writer.Write(learnt.Save(from));
            }
            catch (Exception)
            {
                // Learnt again at the next start.
            }
        }

        private List<ShapeCatalog.Try>? shapeTries;

        /// <summary>
        /// The first tries at notes in the plays outside the Practice map, with the shape of each note.
        /// </summary>
        public IReadOnlyList<ShapeCatalog.Try> ShapeTries() => shapeTries ??= findShapeTries().ToList();

        /// <summary>
        /// The beats of its music a part of the Practice map starts with before its first note, when that's fewer than a measure.
        /// </summary>
        public const int SHORT_COUNT_IN = 2;

        /// <summary>
        /// How many beats of its music a part of the Practice map starts with before its first note, never less than it takes that note to come into sight
        /// (<see cref="Beatmaps.PracticeMapBuilder.Source.CountIn"/>): <see cref="SHORT_COUNT_IN"/>, unless the player misses more in the first second of parts that start
        /// like that than in the rest of them, by more than in parts that start a measure before (as every part did until 2026-12-18), by more than chance would.
        /// Null for a measure.
        /// </summary>
        /// <remarks>
        /// Two beats are enough to hear the rhythm, and the notes show their timing in every mode. In the record of 2026-12-18 16% of the time in Practice maps went by
        /// between parts, against 22% on their notes the first time, and the first notes of parts weren't missed more often than the later ones (osu!: 5.8% against 7.2%).
        /// </remarks>
        public int? CountIn()
        {
            var (shorter, measure) = countInMisses();

            // The misses in the first second against those in a usual second of the rest, as a logarithm, and its spread.
            static (double ratio, double spread) firstSecond((int parts, int first, int rest, double restSeconds) c)
                => (Math.Log((c.first + 0.5) / c.parts) - Math.Log((c.rest + 0.5) / Math.Max(c.restSeconds, 1)), 1 / (c.first + 0.5) + 1 / (c.rest + 0.5));

            if (shorter.parts == 0)
            {
                CountInSays = "nothing to judge two beats by yet";
                return SHORT_COUNT_IN;
            }

            var (withShorter, spreadShorter) = firstSecond(shorter);
            var (withMeasure, spreadMeasure) = measure.parts == 0 ? (0, 0) : firstSecond(measure);
            double more = withShorter - withMeasure, spread = Math.Sqrt(spreadShorter + spreadMeasure);

            CountInSays = $"in the first second of {shorter.parts} parts with two beats {Math.Exp(withShorter):0.00} times the misses of a usual second of them, "
                          + (measure.parts == 0 ? "nothing to compare with" : $"{Math.Exp(withMeasure):0.00} times in {measure.parts} parts with a measure");

            return more > 2 * spread ? null : SHORT_COUNT_IN;
        }

        /// <summary>
        /// What <see cref="CountIn"/> found, for the log.
        /// </summary>
        public string CountInSays { get; private set; } = string.Empty;

        /// <summary>
        /// First-try misses in Practice maps' parts played to their end: in their first second and in the rest, with the count-in shorter than a measure and with a measure.
        /// </summary>
        private ((int parts, int first, int rest, double restSeconds) shorter, (int parts, int first, int rest, double restSeconds) measure) countInMisses()
        {
            var shorter = (parts: 0, first: 0, rest: 0, restSeconds: 0.0);
            var measure = (parts: 0, first: 0, rest: 0, restSeconds: 0.0);

            // All of them, so the parts with a measure stay to compare with.
            foreach (var (start, lines) in plays.Where(p => p.start["parts"] is JArray))
            {
                var events = lines.Skip(1).Select(PracticeHistory.Parse).OfType<JObject>().ToList();
                var rewinds = events.Where(e => (string?)e["t"] == "rewind" && e["missed"] != null).ToList();
                var firstMisses = rewinds.Where(e => (bool?)e["first"] == true).Select(e => (double)e["missed"]!).ToList();
                double reached = events.Where(e => (string?)e["t"] == "end").Select(e => (double?)e["reached"]).FirstOrDefault()
                                 ?? rewinds.Select(e => (double)e["missed"]!).DefaultIfEmpty(double.NegativeInfinity).Max();

                foreach (var part in ((JArray)start["parts"]!).OfType<JObject>())
                {
                    if ((double?)part["at"] is not double at || (double?)part["start"] is not double from || (double?)part["end"] is not double to || at + to - from > reached)
                        continue;

                    double length = to - from;
                    int first = firstMisses.Count(m => m >= at - 30 && m < at + 1000);
                    int rest = firstMisses.Count(m => m >= at + 1000 && m <= at + length + 30);
                    double restSeconds = Math.Max(0, length - 1000) / 1000;

                    if ((int?)part["countIn"] != null)
                        shorter = (shorter.parts + 1, shorter.first + first, shorter.rest + rest, shorter.restSeconds + restSeconds);
                    else
                        measure = (measure.parts + 1, measure.first + first, measure.rest + rest, measure.restSeconds + restSeconds);
                }
            }

            return (shorter, measure);
        }

        private IEnumerable<ShapeCatalog.Try> findShapeTries()
        {
            var known = new Dictionary<string, (Map map, IReadOnlyDictionary<double, int[]> shapes)?>();

            // What's in the Practice map is there because it's missed, so it says nothing about a shape.
            foreach (var (start, lines) in plays.Where(p => p.start["parts"] is not JArray).TakeLast(plays_for_shapes))
            {
                string hash = mapOf(start);

                if (!known.TryGetValue(hash, out var opened))
                    known[hash] = opened = open(hash) is Map found ? (found, ShapeCatalog.Of(found.Playable, rulesetId)) : null;

                if (opened is not var (map, shapes))
                    continue;

                string[] mods = modsOf(start);
                var play = PracticeHistory.LastPlays(lines, hash, ruleset, mods).FirstOrDefault();

                if (play == null)
                    continue;

                var speed = new MeasuredMapSpeed(map.Playable.HitObjects, notes_between_misses, null, new[] { play }, effortOf);

                if (play.PlayerSpeed is not double player)
                    continue;

                double[] demands = speed.Demands.ToArray();
                double missedAt = double.NegativeInfinity;
                bool placed = mods.Contains("RD");
                var causes = causesOf(lines, map.Starts);

                foreach (var (note, at, missed) in play.TriesOf(map.Starts).first)
                {
                    double time = map.Starts[note];

                    if (time <= missedAt + same_spot)
                        continue;

                    if (missed)
                        missedAt = time;

                    double weight = note == 0 || speed.Interval == null ? 1 : Math.Min(1, speed.Interval.Value / (time - map.Starts[note - 1]));
                    double over = Math.Log(at * demands[note] / player);
                    double rate = weight * SpeedPrediction.MissesAt(over, notes_between_misses);

                    // How much faster than the speed the expected misses grow there.
                    double slope = (Math.Log(SpeedPrediction.MissesAt(over + 0.05, notes_between_misses)) - Math.Log(SpeedPrediction.MissesAt(over - 0.05, notes_between_misses))) / 0.1;

                    if (shapes.TryGetValue(time, out int[]? shape))
                        yield return new ShapeCatalog.Try(hash, shape, placed, rate, at / player, slope, missed, time, missed ? causes.GetValueOrDefault(note) : null);
                }
            }
        }

        /// <summary>
        /// Why each note was missed on its first try in a play, by its place in <paramref name="starts"/> (see <see cref="UI.MissCauses"/>): the cause on the first line
        /// that missed it, as that's the miss <see cref="EarlierPlay.TriesOf"/> counts. Older lines have none.
        /// </summary>
        private static Dictionary<int, string?> causesOf(IEnumerable<string> lines, double[] starts)
        {
            var causes = new Dictionary<int, string?>();

            foreach (string text in lines)
            {
                if (!text.StartsWith("{\"t\":\"rewind\"", StringComparison.Ordinal) && !text.StartsWith("{\"t\":\"slip\"", StringComparison.Ordinal))
                    continue;

                if (PracticeHistory.Parse(text) is not JObject line || (double?)line["missed"] is not double missed)
                    continue;

                // As the play is read for its first tries: a slip while a spot is repeated and the first note after a rewind are no first misses.
                if ((string?)line["t"] == "slip" ? (bool?)line["repeating"] == true : (bool?)line["onlyFirstNote"] ?? ((bool?)line["repeating"] == true && (int?)line["hit"] == 0))
                    continue;

                int index = Array.BinarySearch(starts, missed + 0.06);
                int note = (index < 0 ? ~index : index + 1) - 1;

                causes.TryAdd(note, (string?)line["cause"]);
            }

            return causes;
        }

        private const int notes_between_misses = 30;

        /// <summary>
        /// How much effort the maps take that the player plays, in the middle of the latest ones, or null before there are any.
        /// </summary>
        public double? UsualEffort
        {
            get
            {
                var efforts = plays.TakeLast(plays_recent).Select(p => p.lines.FirstOrDefault(l => l.StartsWith("{\"t\":\"demands\"", StringComparison.Ordinal)) is string line
                    ? (double?)PracticeHistory.Parse(line)?["effort"]
                    : null).OfType<double>().Order().ToList();

                return efforts.Count == 0 ? null : efforts[efforts.Count / 2];
            }
        }

        /// <summary>
        /// The star ratings of the easiest and the hardest map in the latest plays, or null before there are any.
        /// </summary>
        public (double easiest, double hardest)? StarsPlayed
        {
            get
            {
                var stars = plays.Where(p => p.start["parts"] is not JArray).TakeLast(plays_recent).Select(p => (double?)p.start["stars"]).OfType<double>().ToList();

                return stars.Count == 0 ? null : (stars.Min(), stars.Max());
            }
        }

        /// <summary>
        /// How many notes the spots have, in the middle of all of them.
        /// </summary>
        public int UsualNotes(IReadOnlyCollection<Spot> spots)
            => spots.Select(s => open(s.Map)!.Starts.Count(t => t >= s.Start && t <= s.End)).Order().ElementAtOrDefault(spots.Count / 2);

        /// <summary>
        /// How long the Practice map can be to take as much time as the maps the player finishes usually do, in milliseconds of its song. Null before there are any.
        /// </summary>
        /// <remarks>
        /// Its parts are played again and again, so each second of the song takes several. A map that's never finished has parts that are never played,
        /// and the spots that come back after the last note never do.
        /// </remarks>
        public double? LengthToFinish
        {
            get
            {
                var finished = timesOf(plays.Where(p => p.start["parts"] is not JArray), true);
                var practised = timesOf(plays.Where(p => p.start["parts"] is JArray), false);

                if (finished.Count == 0)
                    return null;

                var similar = practised.Count > 0 ? practised : finished;

                return finished.Select(t => t.real).Order().ElementAt(finished.Count / 2) * similar.Sum(t => t.song) / similar.Sum(t => t.real);
            }
        }

        /// <summary>
        /// How long the latest plays took in milliseconds, and how much of the song was played in that time.
        /// </summary>
        private static IReadOnlyList<(double real, double song)> timesOf(IEnumerable<(JObject start, List<string> lines)> plays, bool onlyFinished)
            => plays.Select(p => (p.start, end: p.lines.FirstOrDefault(l => l.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal))))
                    .Where(p => p.end != null && (!onlyFinished || p.end.Contains("\"finished\":true", StringComparison.Ordinal)))
                    .TakeLast(plays_recent)
                    .Select(p => (p.start, end: PracticeHistory.Parse(p.end!)))
                    .Select(p => (real: (double?)p.end?["real"] * 1000 ?? 0, song: (double?)p.end?["reached"] - (double?)p.start["start"] ?? 0))
                    .Where(t => t.real > 0 && t.song > 0).ToList();

        /// <summary>
        /// How far (as a logarithm) the effort of a part may be from what the player is used to, to learn a pattern from.
        /// </summary>
        private const double as_hard = 0.35;

        /// <summary>
        /// The parts of a map the player would miss most at on the first try, that are about as hard as what they play and they haven't played without a miss yet;
        /// none of them overlap. The misses are those the speed model expects at the speed a Practice map plays them at, the player's speed on the rest of the map
        /// (<see cref="MeasuredMapSpeed.NoSlowerAtHardNotes"/>), times how much more than that they miss the shape of the note (<see cref="Catalog"/>).
        /// </summary>
        /// <param name="hash">The hash of the map.</param>
        /// <param name="notes">How many notes each should have.</param>
        /// <param name="placed">Whether Random will put the notes elsewhere, so what it changes doesn't count.</param>
        /// <param name="cause">To rank them by the misses of one cause only (<see cref="ShapeCatalog.ShareOf"/>), or null for all misses.</param>
        /// <returns>The parts, most missed first, with how many misses the player is expected to have there on the first try.</returns>
        public IReadOnlyList<(Spot spot, double misses)> ShapedParts(string hash, int notes, bool placed, string? cause = null) => shapedParts(hash, notes, placed, new[] { cause })[0];

        /// <summary>
        /// <see cref="ShapedParts"/> for each of some causes, from one look at the map: each ranked by the misses the player is expected to have of that cause.
        /// </summary>
        public IReadOnlyList<(Spot spot, double misses)>[] ShapedPartsFor(string hash, int notes, bool placed, IReadOnlyList<string> causes)
            => shapedParts(hash, notes, placed, causes.Select(c => (string?)c).ToArray());

        private IReadOnlyList<(Spot spot, double misses)>[] shapedParts(string hash, int notes, bool placed, string?[] causes)
        {
            var nothing = causes.Select(_ => (IReadOnlyList<(Spot spot, double misses)>)new List<(Spot spot, double misses)>()).ToArray();

            if (UsualEffort is not double usualEffort || open(hash) is not Map map || map.Starts.Length < notes)
                return nothing;

            double[] starts = map.Starts;
            var shapes = ShapeCatalog.Of(map.Playable, rulesetId);
            var catalog = Catalog();

            if (expectedAt(hash, map, shapes, placed) is not var (efforts, misses))
                return nothing;

            bool[] passed = new bool[starts.Length];

            if (plays.LastOrDefault(p => mapsOf(p.start).Contains(hash)).start is JObject last)
            {
                foreach (var play in earlierPlaysOf(hash, modsOf(last), new Dictionary<string, SharedNotes>()))
                {
                    foreach (var (note, _, missed) in play.TriesOf(starts).first)
                        passed[note] |= !missed;
                }
            }

            // Of one cause: as many as the shape of each note has of that cause's share (2026-12-20).
            return causes.Select(cause => partsBy(cause == null
                ? misses
                : starts.Select((time, i) => misses[i] * (shapes.TryGetValue(time, out int[]? shape) ? catalog.ShareOf(cause, shape, placed) : catalog.CauseShares.GetValueOrDefault(cause))).ToArray())).ToArray();

            IReadOnlyList<(Spot spot, double misses)> partsBy(double[] missesOf)
            {
                var found = new List<(Spot spot, double misses)>();

                for (int first = 0; first + notes <= starts.Length; first++)
                {
                    var range = Enumerable.Range(first, notes);

                    // Without a break in it, and not what they know already.
                    if (range.Skip(1).Any(i => starts[i] - starts[i - 1] > same_spot * 2) || range.All(i => passed[i]))
                        continue;

                    if (Math.Abs(range.Average(i => efforts[i]) - usualEffort) > as_hard)
                        continue;

                    int most = range.MaxBy(i => missesOf[i]);
                    string chosen = shapes.TryGetValue(starts[most], out int[]? mostMissed) ? ShapeCatalog.CodeOf(rulesetId, mostMissed).ToString(CultureInfo.InvariantCulture) : string.Empty;

                    found.Add((new Spot(hash, starts[first], starts[first + notes - 1], default, Chosen: chosen), range.Sum(i => missesOf[i])));
                }

                var parts = new List<(Spot spot, double misses)>();

                // The most missed, and of those the earliest.
                foreach (var part in found.OrderByDescending(p => p.misses).ThenBy(p => p.spot.Start))
                {
                    if (!parts.Any(p => p.spot.Start <= part.spot.End && p.spot.End >= part.spot.Start))
                        parts.Add(part);
                }

                return parts;
            }
        }

        /// <summary>
        /// How the player holds sliders, to know whether they need practice at the ones with the next note right after them.
        /// </summary>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/> (see <see cref="NotesOf"/>).</param>
        public HurriedSliders Sliders(IEnumerable<string> notes) => HurriedSliders.Of(plays, notes);

        /// <summary>
        /// The part of a map where the player is likely to let go of the most sliders for the next note, about as hard as what they play. Not where they held all of them when they came back to it.
        /// </summary>
        /// <param name="hash">The hash of the map.</param>
        /// <param name="notes">How many notes it should have.</param>
        /// <param name="sliders">How the player holds them.</param>
        /// <param name="fits">Whether a part can be used.</param>
        /// <returns>The part, and how many the player is expected to let go of. Null if there are none like that.</returns>
        public (Spot spot, double letGo)? SliderPart(string hash, int notes, HurriedSliders sliders, Func<Spot, bool>? fits = null)
        {
            if (UsualEffort == null || open(hash) is not Map map)
                return null;

            double[] starts = map.Starts;
            var ends = map.Playable.HitObjects.Where(o => o is IHasPath).GroupBy(o => o.StartTime).ToDictionary(g => g.Key, g => g.Max(o => o.GetEndTime()));
            double[] chances = starts.Select((t, i) => i + 1 < starts.Length && ends.TryGetValue(t, out double end) ? sliders.ChanceAt(hash, t, starts[i + 1] - end) : 0).ToArray();

            return partWithMost(hash, map, notes, chances, spot => spot with { Sliders = true }, spot => !sliders.HeldOnReturn(hash, spot.Start, spot.End) && fits?.Invoke(spot) != false);
        }

        /// <summary>
        /// At what jumps the player's hand leaves too late, to know whether and where they need practice at that.
        /// </summary>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/> (see <see cref="NotesOf"/>).</param>
        public LateLeaving Leaving(IEnumerable<string> notes) => LateLeaving.Of(plays, notes, jumpsIn);

        /// <summary>
        /// The part of a map with the most jumps the player is likely to leave too late for, about as hard as what they play, so it's no slower and no easier than other parts. Not where they hit all of
        /// them at the first try when they came back to it. Only jumps that are another one than the one before count: the same one many times in a row teaches that one, and the habit is in all kinds.
        /// </summary>
        /// <param name="hash">The hash of the map.</param>
        /// <param name="notes">How many notes it should have.</param>
        /// <param name="leaving">At what jumps they leave too late.</param>
        /// <param name="fits">Whether a part can be used.</param>
        /// <returns>The part, and how many the player is expected to leave too late for. Null if there are none like that.</returns>
        public (Spot spot, double late)? LeavingPart(string hash, int notes, LateLeaving leaving, Func<Spot, bool>? fits = null)
        {
            if (UsualEffort == null || open(hash) is not Map map || jumpsIn(hash) is not { } jumps)
                return null;

            LateLeaving.Jump? before = null;

            double[] chances = map.Starts.Select(t =>
            {
                LateLeaving.Jump? jump = jumps.TryGetValue(Math.Round(t), out var here) ? here : null;
                double chance = jump is not LateLeaving.Jump one || before?.IsLike(one) == true ? 0 : leaving.ChanceAt(one);
                before = jump;
                return chance;
            }).ToArray();

            return partWithMost(hash, map, notes, chances, spot => spot with { Leaving = true }, spot => !leaving.HitOnReturn(hash, spot.Start, spot.End) && fits?.Invoke(spot) != false);
        }

        private readonly Dictionary<string, IReadOnlyDictionary<double, LateLeaving.Jump>?> jumpsKnown = new Dictionary<string, IReadOnlyDictionary<double, LateLeaving.Jump>?>();

        private IReadOnlyDictionary<double, LateLeaving.Jump>? jumpsIn(string hash)
            => jumpsKnown.TryGetValue(hash, out var known) ? known : jumpsKnown[hash] = open(hash) is Map map ? LateLeaving.JumpsOf(map.Playable) : null;

        /// <summary>
        /// The part of a map, about as hard as what the player plays, where the most of something is expected.
        /// </summary>
        /// <param name="hash">The hash of the map.</param>
        /// <param name="map">The map.</param>
        /// <param name="notes">How many notes it should have.</param>
        /// <param name="chances">How likely that is at each note.</param>
        /// <param name="chosenFor">Says in the part what it's chosen for.</param>
        /// <param name="fits">Whether a part can be used.</param>
        private (Spot spot, double expected)? partWithMost(string hash, Map map, int notes, double[] chances, Func<Spot, Spot> chosenFor, Func<Spot, bool> fits)
        {
            double[] starts = map.Starts;

            if (UsualEffort is not double usualEffort || starts.Length < notes || chances.All(c => c == 0))
                return null;

            var shapes = ShapeCatalog.Of(map.Playable, rulesetId);

            if (expectedAt(hash, map, shapes, false) is not var (efforts, _))
                return null;

            (Spot spot, double expected)? best = null;

            for (int first = 0; first + notes <= starts.Length; first++)
            {
                var range = Enumerable.Range(first, notes);
                double sum = range.Sum(i => chances[i]);

                if (sum <= (best?.expected ?? 0) || range.Skip(1).Any(i => starts[i] - starts[i - 1] > same_spot * 2) || Math.Abs(range.Average(i => efforts[i]) - usualEffort) > as_hard)
                    continue;

                double at = starts[range.MaxBy(i => chances[i])];
                string chosen = shapes.TryGetValue(at, out int[]? shape) ? ShapeCatalog.CodeOf(rulesetId, shape).ToString(CultureInfo.InvariantCulture) : string.Empty;
                var spot = chosenFor(new Spot(hash, starts[first], starts[first + notes - 1], default, Chosen: chosen));

                if (fits(spot))
                    best = (spot, sum);
            }

            return best;
        }

        private readonly Dictionary<(string hash, bool placed), (double[] efforts, double[] misses)?> expected = new Dictionary<(string hash, bool placed), (double[] efforts, double[] misses)?>();

        /// <summary>
        /// The effort of each note of a map, and how many misses the player is expected to have at it on the first try, at the speed the map is planned at. Null if that isn't known.
        /// </summary>
        private (double[] efforts, double[] misses)? expectedAt(string hash, Map map, IReadOnlyDictionary<double, int[]> shapes, bool placed)
        {
            if (expected.TryGetValue((hash, placed), out var known))
                return known;

            double[] starts = map.Starts;
            var catalog = Catalog();
            var speed = new MeasuredMapSpeed(map.Playable.HitObjects, notes_between_misses, effortOf: effortOf);

            if (speed.Effort is not double effort)
                return expected[(hash, placed)] = null;

            double[] demands = speed.Demands.ToArray();
            double[] efforts = demands.Select(d => effort + Math.Log(d) / PartDifficulty.STRENGTH).ToArray();
            double[] times = starts.Select(t => shapes.TryGetValue(t, out int[]? shape) ? catalog.TimesAsOften(shape, placed) : 1).ToArray();

            double[] misses = starts.Select((time, i) =>
            {
                double weight = i == 0 || speed.Interval == null ? 1 : Math.Min(1, speed.Interval.Value / (time - starts[i - 1]));
                return weight * SpeedPrediction.MissesAt(Math.Log(demands[i]), notes_between_misses) * catalog.Usual * times[i];
            }).ToArray();

            return expected[(hash, placed)] = (efforts, misses);
        }

        /// <summary>
        /// What a part is made of, for what prepares it (<see cref="PatternChain"/>).
        /// </summary>
        /// <param name="spot">The part.</param>
        /// <param name="playable">Its map with the notes where they'll be, or null for where they are.</param>
        public PatternChain.Piece PieceOf(Spot spot, IBeatmap? playable = null)
        {
            if (open(spot.Map) is not Map map)
                return playable == null ? new PatternChain.Piece(spot, new Dictionary<int, (int, double)>()) : PatternChain.Of(spot, playable, rulesetId);

            double[]? misses = expectedAt(spot.Map, map, ShapeCatalog.Of(map.Playable, rulesetId), true)?.misses;

            return PatternChain.Of(spot, playable ?? map.Playable, rulesetId, misses == null ? null : map.Starts.Zip(misses).ToDictionary(n => n.First, n => n.Second));
        }

        /// <summary>
        /// The share of the player's misses that the shapes of the notes account for beyond the speed model (<see cref="Catalog"/>): what parts chosen by their shapes are for.
        /// </summary>
        public double ShapesShare() => Catalog().ShapesShare;

        /// <summary>
        /// Of the maps the player has played, the parts they can do that are easiest to do perfectly and that the most of what they miss is built on (2026-12-24: "to go even farther above
        /// you need a strong fundation ... if something needs to be learned extreamly well, like a corner stone make it so it needs to be done SS", and "chose the easeast most fundemental
        /// parts to make SS not some extreamly hard shit that i can barely do normaly without missing").
        /// </summary>
        /// <remarks>
        /// A part is built on another one if notes are reached the same way in both, as fast and as far (<see cref="PatternChain"/>). Every note of a foundation was hit at every first try
        /// there was at it. How likely an SS is comes from how often the player hit these notes with the best timing before, taken towards how often they do at the map's hit windows as if
        /// there had been <see cref="usual_tries"/> plays more like that, and from how many misses such notes are expected to have. In the record this was made on, eight notes in a row were all the best 1 time in 13 in osu!, so it can't be any
        /// easy part: the ones come first that carry the most for each try they take, until more than half of what can be carried is.
        /// One done perfectly at the first go is learnt, and carries what it does from then on. One that took more comes back on another day. What was started and not finished comes first.
        /// </remarks>
        /// <param name="parts">What the player misses, as it's in the map.</param>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/> (see <see cref="NotesOf"/>).</param>
        /// <param name="fits">Whether a part can be in the same map.</param>
        /// <param name="today">The day it is (<see cref="PracticeHistory.DayOf"/>).</param>
        /// <returns>The foundations, each with the part it's to come before.</returns>
        public IReadOnlyList<(Spot foundation, Spot before)> Foundations(IReadOnlyCollection<Spot> parts, IEnumerable<string> notes, Func<Spot, bool>? fits = null, DateTime? today = null)
        {
            var result = new List<(Spot foundation, Spot before)>();

            // Nothing comes before what's back from the day before, or from earlier today.
            var goals = parts.Where(p => !p.Timing && !p.Foundation && p.Turn == 2).Select(p => PieceOf(p)).ToList();

            // Without an SS to do they'd only be easy.
            if (goals.Count == 0 || plays.LastOrDefault(p => p.start["parts"] is JArray || p.start["mod"] != null).start is not JObject last || !needs_foundations.Contains((string?)last["mod"]))
                return result;

            var missed = goals.SelectMany(g => g.Ways).GroupBy(w => w.Key).ToDictionary(w => w.Key, w => w.Sum(g => g.Value.misses));
            var day = today ?? PracticeHistory.DayOf(DateTime.UtcNow);
            var before = foundationsDone();

            easyParts ??= easyPartsOf(notes, Math.Clamp(UsualNotes(goals.Select(g => g.Spot).ToList()), fewest_perfect, 30));

            var candidates = easyParts.Where(e => e.Ways.Any(missed.ContainsKey) && fits?.Invoke(e.Spot) != false).ToList();
            var carried = new HashSet<int>();

            double carries(EasyPart part) => part.Ways.Where(w => !carried.Contains(w)).Sum(w => missed.GetValueOrDefault(w));

            double all = candidates.SelectMany(c => c.Ways).Distinct().Sum(w => missed.GetValueOrDefault(w));

            // What's done already isn't there again, but it carries the same.
            foreach (var played in before.Where(b => b.done && (b.atOnce || b.day == day)))
            {
                carried.UnionWith(PieceOf(played.spot).Ways.Keys);
                candidates.RemoveAll(c => isSamePlace(c.Spot, played.spot));
            }

            while (carried.Sum(w => missed.GetValueOrDefault(w)) <= all / 2)
            {
                var best = candidates.Where(c => !parts.Any(p => isSamePlace(p, c.Spot)) && carries(c) > 0)
                                     .OrderByDescending(c => before.Any(b => b.spot.Map == c.Spot.Map && b.spot.Start == c.Spot.Start && b.spot.End == c.Spot.End))
                                     .ThenByDescending(c => carries(c) * c.Chance)
                                     .FirstOrDefault();

                if (best == null)
                    break;

                // The first one it carries the most of.
                var first = goals.MaxBy(g => g.Ways.Where(w => best.Ways.Contains(w.Key) && !carried.Contains(w.Key)).Sum(w => w.Value.misses))!;

                result.Add((best.Spot, first.Spot));
                carried.UnionWith(best.Ways);
                candidates.RemoveAll(c => isSamePlace(c.Spot, best.Spot));
            }

            return result;
        }

        /// <summary>
        /// The mods that ask for an SS at foundations (<see cref="ModRewind.NeedsFoundations"/>).
        /// </summary>
        private static readonly string[] needs_foundations = { "RO", "OS" };

        private static bool isSamePlace(Spot spot, Spot other) => spot.Map == other.Map && spot.Start <= other.End && spot.End >= other.Start;

        /// <param name="Ways">The ways its notes are reached (<see cref="PatternChain.WaysOf"/>).</param>
        /// <param name="Chance">How likely it's all the best at one try.</param>
        internal record EasyPart(Spot Spot, IReadOnlySet<int> Ways, double Chance);

        private IReadOnlyList<EasyPart>? easyParts;

        /// <summary>
        /// How many notes a foundation has at least: with fewer there's hardly anything to do the same way again.
        /// </summary>
        private const int fewest_perfect = 5;

        /// <summary>
        /// The foundations that were played, the latest try of each: whether it was done to the end, and without going back once.
        /// </summary>
        private List<(Spot spot, bool done, bool atOnce, DateTime day)> foundationsDone()
        {
            var result = new List<(Spot spot, bool done, bool atOnce, DateTime day)>();

            foreach (var (start, lines) in plays.Where(p => p.start["parts"] is JArray))
            {
                if (lines.LastOrDefault(l => l.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal)) is not string line || PracticeHistory.Parse(line)?["foundations"] is not JArray played)
                    continue;

                var day = PracticeHistory.DayOf(((DateTime?)start["at"])?.ToUniversalTime() ?? default);

                foreach (var f in played.OfType<JObject>())
                {
                    if ((string?)f["map"] is not string map || (double?)f["start"] is not double from || (double?)f["end"] is not double to)
                        continue;

                    var spot = new Spot(map, from, to, default);
                    bool done = (bool?)f["done"] == true;

                    // Once learnt, learnt.
                    bool learnt = result.Any(r => isSamePlace(r.spot, spot) && r.atOnce);
                    result.RemoveAll(r => isSamePlace(r.spot, spot));
                    result.Add((spot, done || learnt, learnt || (done && (int?)f["rewinds"] == 0), day));
                }
            }

            return result;
        }

        /// <summary>
        /// The parts of the maps that were played in which every note was hit at every first try there was, with how likely an SS is.
        /// </summary>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/>.</param>
        /// <param name="most">How many notes the longest have. The more there are the less likely all of them are the best, so which length is worth it differs from place to place.</param>
        private IReadOnlyList<EasyPart> easyPartsOf(IEnumerable<string> notes, int most)
        {
            var tries = triesById(notes);
            var result = new List<EasyPart>();
            var offsets = tries.Values.SelectMany(t => t).Where(t => !t.Missed).Select(t => t.Offset).OfType<double>().TakeLast(offsets_recent).ToArray();
            var usual = new Dictionary<double, double>();

            foreach (string hash in plays.SelectMany(p => mapsOf(p.start)).Distinct().ToList())
            {
                var playedHere = plays.Where(p => mapsOf(p.start).Contains(hash))
                                      .Select(p => (p.start, played: (string?)p.start["id"] is string id ? tries.GetValueOrDefault(id) : null)).Where(p => p.played != null).ToList();

                if (playedHere.Count == 0 || open(hash) is not Map map || map.Starts.Length < fewest_perfect)
                    continue;

                double[] starts = map.Starts;
                var windows = windowsOf(map);
                int[] hits = new int[starts.Length], best = new int[starts.Length];
                bool[] missedOnce = new bool[starts.Length];

                foreach (var (start, played) in playedHere)
                {
                    var timeHere = timesIn(start, hash, new Dictionary<string, SharedNotes>());

                    foreach (var t in played!)
                    {
                        if (timeHere(t.Time) is not double time || noteAt(starts, time) is not (>= 0 and int note))
                            continue;

                        // In a part for timing, one that isn't the best counts as missed there.
                        if (t.Missed && t.Offset == null)
                        {
                            missedOnce[note] = true;
                            continue;
                        }

                        hits[note]++;

                        if (windows[note] is not HitWindows w || t.Offset is not double offset || w.ResultFor(offset) >= HitResult.Great)
                            best[note]++;
                    }
                }

                // Spinners, drum rolls and the like aren't something to do in time. Catch has nothing that is.
                bool isEasy(int note) => !missedOnce[note] && hits[note] > 0 && (rulesetId == 2 || windows[note] != null);

                // How many notes in a row are, from each one on.
                int[] easyFrom = new int[starts.Length];

                for (int i = starts.Length - 1; i >= 0; i--)
                    easyFrom[i] = !isEasy(i) ? 0 : i + 1 < starts.Length && starts[i + 1] - starts[i] <= same_spot * 2 ? easyFrom[i + 1] + 1 : 1;

                if (easyFrom.Max() < fewest_perfect)
                    continue;

                var ways = PatternChain.WaysOf(map.Playable, rulesetId).ToLookup(w => w.time, w => w.way);
                double[]? misses = expectedAt(hash, map, ShapeCatalog.Of(map.Playable, rulesetId), false)?.misses;

                for (int first = 0; first < starts.Length; first++)
                {
                    var reached = new HashSet<int>();
                    double allBest = 0, allHits = 0, allMisses = 0;

                    for (int length = 1; length <= Math.Min(most, easyFrom[first]); length++)
                    {
                        int note = first + length - 1;

                        allBest += best[note] + usualBest(windows[note]) * usual_tries;
                        allHits += hits[note] + usual_tries;
                        allMisses += misses?[note] ?? 0;

                        if (length > 1)
                            reached.UnionWith(ways[starts[note]]);

                        if (length >= fewest_perfect)
                            result.Add(new EasyPart(new Spot(hash, starts[first], starts[note], default, Foundation: true), reached.ToHashSet(), Math.Pow(allBest / allHits, length) * Math.Exp(-allMisses)));
                    }
                }
            }

            return result;

            // How often the player's hits are the best with windows as long as these.
            double usualBest(HitWindows? w)
            {
                if (w == null || offsets.Length == 0)
                    return 1;

                double longest = w.WindowFor(HitResult.Great);
                return usual.TryGetValue(longest, out double known) ? known : usual[longest] = offsets.Count(o => Math.Abs(o) <= longest) / (double)offsets.Length;
            }
        }

        /// <summary>
        /// How accurate the player usually is and how likely they pass parts, for how accurate they have to be in each (2026-12-24: "it uses different levels of acuracy to cound a miss based on
        /// something for the sections").
        /// </summary>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/> (see <see cref="NotesOf"/>).</param>
        public PracticeAccuracy Accuracy(IReadOnlyCollection<string> notes)
        {
            var tries = triesById(notes);
            var latest = tries.Values.SelectMany(t => t).Where(t => t.Offset != null || t.Missed || rulesetId == 2).TakeLast(offsets_recent).ToList();

            // In catch, how far from the middle of the plate they were caught.
            var offs = rulesetId != 2
                ? latest.Select(t => t.Offset).OfType<double>().Select(Math.Abs)
                : notes.Select(PracticeHistory.Parse).SelectMany(l => l?["off"] as JArray ?? new JArray()).OfType<JArray>().Where(o => o.Count > 1).Select(o => (double?)o[1]).OfType<double>().TakeLast(offsets_recent);

            var predictions = new List<(double predicted, bool missed)>();
            var hidden = new List<(double predicted, bool missed)>();

            foreach (var (start, _) in plays)
            {
                if (start["parts"] is not JArray parts || (string?)start["id"] is not string id || !tries.TryGetValue(id, out var played))
                    continue;

                foreach (var part in parts.OfType<JObject>())
                {
                    if ((double?)part["predicted"] is not double predicted || (bool?)part["timing"] == true || (double?)part["at"] is not double at)
                        continue;

                    double end = at + ((double?)part["end"] ?? 0) - ((double?)part["start"] ?? 0);
                    var here = played.Where(t => t.Time >= at - 1 && t.Time <= end + 1).ToList();

                    if (here.Any(t => t.Time >= end - 1))
                        ((bool?)part["hidden"] == true ? hidden : predictions).Add((predicted, here.Any(t => t.Missed && t.Offset == null)));
                }
            }

            return new PracticeAccuracy(offs, latest.Count == 0 ? 0 : latest.Count(t => t.Missed && t.Offset == null) / (double)latest.Count, predictions.TakeLast(parts_recent).ToList(), notes_between_misses,
                hidden.TakeLast(parts_recent).ToList(), worstInPasses(notes).TakeLast(parts_recent));
        }

        /// <summary>
        /// How far off the worst hit was in each pass without a miss over notes that were tried before, as in <see cref="Accuracy"/>. Without the first note, as going back can be why that one is off.
        /// </summary>
        private IEnumerable<double> worstInPasses(IEnumerable<string> notes)
        {
            var ids = plays.Select(p => (string?)p.start["id"]).OfType<string>().ToHashSet();

            foreach (string line in notes)
            {
                if (!ids.Contains(PracticeHistory.IdOf(line)) || !line.StartsWith("{\"t\":\"notes\"", StringComparison.Ordinal) || PracticeHistory.Parse(line)?["again"] is not JArray again)
                    continue;

                var pass = new List<(double time, double? off, bool missed)>();

                foreach (var t in again.OfType<JArray>())
                {
                    if (t.Count < 4 || (double?)t[0] is not double time)
                        continue;

                    // It went back.
                    if (pass.Count > 0 && time <= pass[^1].time)
                    {
                        if (worst(pass) is double before)
                            yield return before;

                        pass.Clear();
                    }

                    // Real milliseconds, but the windows are in the song's. In catch, how far from the middle of the plate.
                    pass.Add((time, t.Count > 4 ? (double?)t[4] : Math.Abs((double?)t[1] ?? double.NaN) * ((double?)t[3] ?? 1), (int?)t[2] == 1));
                }

                if (worst(pass) is double last)
                    yield return last;
            }

            static double? worst(List<(double time, double? off, bool missed)> pass)
                => pass.Count < run_up || pass.Any(n => n.missed) ? null : pass.Skip(1).Select(n => n.off).OfType<double>().Where(double.IsFinite).Select(o => (double?)o).DefaultIfEmpty(null).Max();
        }

        /// <summary>
        /// How many of the latest parts tell how likely the player passes one.
        /// </summary>
        private const int parts_recent = 100;

        /// <summary>
        /// How accurate the player has to be in a part (<see cref="PracticePart.Accuracy"/>), or null if any hit will do. One that needs an SS says so itself.
        /// </summary>
        /// <returns>With whether that's only for getting past what they missed there (<see cref="PracticePart.AccurateAfterMiss"/>). Half of the hard parts have that, by chance, and the others don't,
        /// so the record can tell whether it helps on later days.</returns>
        /// <param name="accuracy">How accurate they usually are.</param>
        /// <param name="spot">The part.</param>
        /// <param name="playable">Its map, as it will be played.</param>
        public (double? level, bool? afterMiss) AccuracyIn(PracticeAccuracy accuracy, Spot spot, IBeatmap playable)
        {
            if (spot.Foundation)
                return (null, null);

            var map = new Map(playable, playable);
            int[] notes = Enumerable.Range(0, map.Starts.Length).Where(i => map.Starts[i] >= spot.Start - 1 && map.Starts[i] <= spot.End + 1).ToArray();
            double? predicted = spot.Timing ? null : spot.Predicted ?? 1 - (spot.Passed + 1d) / (spot.Tries + 2);
            bool hidden = spot.Hidden == true;

            // The whole plate.
            if (rulesetId == 2)
                return levelOf(notes.Length, 1);

            var all = windowsOf(map);
            var windows = notes.Select(i => all[i]).OfType<HitWindows>().ToList();

            return windows.Count == 0 ? (null, null) : levelOf(windows.Count, windows.Min(w => windowOf(w, HitResult.Meh, HitResult.Ok, HitResult.Good, HitResult.Great, HitResult.Perfect)));

            (double?, bool?) levelOf(int count, double window)
            {
                if (!accuracy.IsHard(predicted, count, hidden))
                    return (accuracy.Level(predicted, count, window, hidden), null);

                if (accuracy.AfterMiss(window) is not double close)
                    return (null, null);

                return PracticeHalves.Has("accurate", spot.Map, spot.Start) ? (close, true) : (null, false);
            }

            static double windowOf(HitWindows windows, params HitResult[] firstOf)
                => firstOf.Where(windows.IsHitResultAllowed).Select(windows.WindowFor).DefaultIfEmpty(0).First();
        }

        /// <summary>
        /// Where the player presses late with time enough, and where parts were played with the mod Hidden, to know which ones it's for.
        /// </summary>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/> (see <see cref="NotesOf"/>).</param>
        public HiddenSigns HiddenSignsOf(IReadOnlyCollection<string> notes)
            => HiddenSigns.Of(plays.Select(p => p.start).ToList(), triesById(notes).ToDictionary(t => t.Key, t => (IReadOnlyList<(double, double?)>)t.Value.Select(n => (n.Time, n.Offset / n.Speed)).ToList()));

        /// <summary>
        /// Whether a part is played with the mod Hidden (<see cref="PracticePart.Hidden"/>).
        /// </summary>
        /// <param name="signs">What tells (<see cref="HiddenSignsOf"/>).</param>
        /// <param name="spot">The part.</param>
        /// <param name="today">The day it is (<see cref="PracticeHistory.DayOf"/>).</param>
        public bool? HiddenIn(HiddenSigns signs, Spot spot, DateTime? today = null)
        {
            // Those are faster than what was played there.
            if (spot.Jumps != null)
                return null;

            return signs.For(spot, signs.IsLateAt(spot.Map, time => time >= spot.Start - 1 && time <= spot.End + 1 && isEasier(spot.Map, time)), today ?? PracticeHistory.DayOf(DateTime.UtcNow));
        }

        private readonly Dictionary<string, HashSet<double>> easier = new Dictionary<string, HashSet<double>>();

        /// <summary>
        /// Whether a note is among the easier half of its map: there the player has time enough.
        /// </summary>
        private bool isEasier(string hash, double time)
        {
            if (!easier.TryGetValue(hash, out var notes))
            {
                easier[hash] = notes = new HashSet<double>();

                if (open(hash) is Map map && map.Starts.Length > 0)
                {
                    double[] demands = new MeasuredMapSpeed(map.Playable.HitObjects, notes_between_misses, effortOf: effortOf).Demands.ToArray();
                    double middle = demands.Order().ElementAtOrDefault(demands.Length / 2);
                    notes.UnionWith(map.Starts.Where((_, i) => i < demands.Length && demands[i] <= middle).Select(s => Math.Round(s)));
                }
            }

            return notes.Contains(Math.Round(time));
        }

        /// <summary>
        /// How many of the latest hits tell how well the player's timing is.
        /// </summary>
        private const int offsets_recent = 5000;

        /// <summary>
        /// Whether a part of a map was played without a miss on the first try.
        /// </summary>
        public bool WasPassed(string hash, double start, double end)
        {
            if (plays.LastOrDefault(p => mapsOf(p.start).Contains(hash)).start is not JObject last || open(hash) is not Map map)
                return false;

            int[] notes = Enumerable.Range(0, map.Starts.Length).Where(i => map.Starts[i] >= start - 1 && map.Starts[i] <= end + 1).ToArray();

            return earlierPlaysOf(hash, modsOf(last), new Dictionary<string, SharedNotes>()).Any(p =>
            {
                var tries = p.TriesOf(map.Starts).first.Where(t => notes.Contains(t.note)).ToList();
                return tries.Count >= notes.Length * 0.8 && tries.All(t => !t.missed);
            });
        }
    }
}
