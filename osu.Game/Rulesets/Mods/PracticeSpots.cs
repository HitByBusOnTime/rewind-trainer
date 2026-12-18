// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Finds what the player still has to learn, from everything recorded about their plays: the parts of maps they keep failing at, and the <see cref="NotePattern"/>
    /// they miss more than others. Both go into the Practice map (see <see cref="PracticeMapBuilder"/>), and leave it once they're learnt.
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
        /// How many of the latest plays to look for patterns in.
        /// </summary>
        private const int plays_for_patterns = 30;

        /// <summary>
        /// How many misses a pattern is expected to have had already, as many as of other notes, so a few bad ones don't make it a weak one.
        /// </summary>
        private const double nothing_known = 5;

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
        /// <param name="Pattern">What it's good for, if it isn't a spot but has a lot of a pattern the player often misses.</param>
        /// <param name="Random">Where the mod Random had put its notes in the play it became a spot in. Null if they were where they were made to be.</param>
        public record Spot(string Map, double Start, double End, DateTime LastTried, int Tries = 0, int Passed = 0, NotePattern? Pattern = null, RandomPlacement? Random = null);

        /// <param name="Pattern">A pattern the player misses more often than other notes that are as hard.</param>
        /// <param name="TimesAsOften">How many times as often.</param>
        /// <param name="Share">The share of all their misses that comes from that.</param>
        public record WeakPattern(NotePattern Pattern, double TimesAsOften, double Share);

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

        private IReadOnlyList<EarlierPlay> earlierPlaysOf(string map, string[] mods, IReadOnlyDictionary<string, SharedNotes> shared)
        {
            var lines = plays.Where(p => mapsOf(p.start).Any(m => m == map || shared.ContainsKey(m))).SelectMany(p => p.lines);

            return PracticeHistory.LastPlays(lines, map, ruleset, mods, shared, all: true);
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

            foreach (var play in earlier.OrderBy(p => p.At))
            {
                var tries = new Dictionary<int, (double speed, bool missed)>();

                foreach (var (note, speed, missed) in play.TriesOf(starts).first)
                    tries[note] = (speed, missed);

                history.Add(tries);

                var stuck = stuckAt(play, starts, rewindsWhenStuck).ToList();
                stuckIn.Add(stuck);

                foreach (var spot in open.ToArray())
                {
                    var here = Enumerable.Range(spot.First, spot.End - spot.First).Where(tries.ContainsKey).Select(i => tries[i]).ToList();
                    bool? passed = wasPassed(spot, history.Count - 1);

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
                    var spot = new OpenSpot { First = first, End = end, Tries = 1, LastTried = play.At, Random = play.PlacementAt(starts[end - 1]) };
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
                // Slower ones too, as those predict the next one better than leaving them out.
                var went = Enumerable.Range(learntBefore[s.End - 1], history.Count - learntBefore[s.End - 1]).Select(i => wasPassed(s, i)).OfType<bool>().ToList();

                return new Spot(hash, starts[s.First], starts[s.End - 1], s.LastTried, went.Count, went.Count(passed => passed), Random: s.Random);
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
        public static IReadOnlyList<Spot> Hardest(IReadOnlyCollection<Spot> spots)
        {
            double usual = spots.Sum(s => s.Passed) / Math.Max(1d, spots.Sum(s => s.Tries));

            return spots.Select(s => (spot: s, chance: (s.Passed + usual_tries * usual) / (s.Tries + usual_tries)))
                        .Where(s => s.chance <= usual + 1e-9)
                        .OrderBy(s => s.chance).ThenBy(s => s.spot.LastTried).Select(s => s.spot).ToList();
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
        /// The pattern the player misses most next to other notes that take as much effort, or null if none stands out.
        /// </summary>
        public WeakPattern? FindWeakPattern()
        {
            var patterns = new Dictionary<NotePattern, (double expected, int missed, HashSet<string> maps)>();
            var known = new Dictionary<string, (Map map, IReadOnlyDictionary<double, NotePattern[]> patterns)?>();
            double allExpected = 0;
            int allMissed = 0;

            // What's in the Practice map is there because it's missed, so it says nothing about a pattern.
            foreach (var (start, lines) in plays.Where(p => p.start["parts"] is not JArray).TakeLast(plays_for_patterns))
            {
                string hash = mapOf(start);

                if (!known.TryGetValue(hash, out var opened))
                    known[hash] = opened = open(hash) is Map found ? (found, NotePatterns.Of(found.Playable, rulesetId)) : null;

                if (opened is not var (map, kinds))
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

                foreach (var (note, at, missed) in play.TriesOf(map.Starts).first)
                {
                    double time = map.Starts[note];

                    if (time <= missedAt + same_spot)
                        continue;

                    if (missed)
                        missedAt = time;

                    double weight = note == 0 || speed.Interval == null ? 1 : Math.Min(1, speed.Interval.Value / (time - map.Starts[note - 1]));
                    double expected = 1 - Math.Exp(-weight * SpeedPrediction.MissesAt(Math.Log(at * demands[note] / player), notes_between_misses));

                    allExpected += expected;
                    allMissed += missed ? 1 : 0;

                    foreach (var pattern in kinds[time])
                    {
                        if (mods.Contains("RD") && !NotePatterns.SurvivesRandom(pattern))
                            continue;

                        var (e, m, maps) = patterns.TryGetValue(pattern, out var before) ? before : (0, 0, new HashSet<string>());

                        if (missed)
                            maps.Add(hash);

                        patterns[pattern] = (e + expected, m + (missed ? 1 : 0), maps);
                    }
                }
            }

            if (allMissed == 0)
                return null;

            double usual = allMissed / allExpected;

            return patterns.Where(p => p.Value.maps.Count > 1)
                           .Select(p =>
                           {
                               double expected = p.Value.expected * usual + nothing_known;
                               double missed = p.Value.missed + nothing_known;

                               // At least this much, in 19 of 20 cases.
                               return (surely: (missed - 1.64 * Math.Sqrt(missed)) / expected, weak: new WeakPattern(p.Key, missed / expected, (missed - expected) / allMissed));
                           })
                           .Where(p => p.surely > 1)
                           .OrderByDescending(p => p.weak.TimesAsOften).Select(p => p.weak).FirstOrDefault();
        }

        private const int notes_between_misses = 30;

        /// <summary>
        /// How much effort the maps take that the player plays, in the middle of the latest ones, or null before there are any.
        /// </summary>
        public double? UsualEffort
        {
            get
            {
                var efforts = plays.TakeLast(plays_for_patterns).Select(p => p.lines.FirstOrDefault(l => l.StartsWith("{\"t\":\"demands\"", StringComparison.Ordinal)) is string line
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
                var stars = plays.Where(p => p.start["parts"] is not JArray).TakeLast(plays_for_patterns).Select(p => (double?)p.start["stars"]).OfType<double>().ToList();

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
                    .TakeLast(plays_for_patterns)
                    .Select(p => (p.start, end: PracticeHistory.Parse(p.end!)))
                    .Select(p => (real: (double?)p.end?["real"] * 1000 ?? 0, song: (double?)p.end?["reached"] - (double?)p.start["start"] ?? 0))
                    .Where(t => t.real > 0 && t.song > 0).ToList();

        /// <summary>
        /// How far (as a logarithm) the effort of a part may be from what the player is used to, to learn a pattern from.
        /// </summary>
        private const double as_hard = 0.35;

        /// <summary>
        /// The part of a map with the most of a pattern, if it's about as hard as what the player plays and they haven't played it without a miss yet.
        /// </summary>
        /// <param name="hash">The hash of the map.</param>
        /// <param name="pattern">The pattern to look for.</param>
        /// <param name="notes">How many notes it should have.</param>
        /// <returns>The part, and the share of its notes which are the pattern.</returns>
        public (Spot spot, double share)? MostOf(string hash, NotePattern pattern, int notes)
        {
            if (UsualEffort is not double usualEffort || open(hash) is not Map map || map.Starts.Length < notes)
                return null;

            double[] starts = map.Starts;
            var kinds = NotePatterns.Of(map.Playable, rulesetId);
            var speed = new MeasuredMapSpeed(map.Playable.HitObjects, notes_between_misses, effortOf: effortOf);

            if (speed.Effort is not double effort)
                return null;

            double[] efforts = speed.Demands.Select(d => effort + Math.Log(d) / PartDifficulty.STRENGTH).ToArray();
            bool[] passed = new bool[starts.Length];

            if (plays.LastOrDefault(p => mapsOf(p.start).Contains(hash)).start is JObject last)
            {
                foreach (var play in earlierPlaysOf(hash, modsOf(last), new Dictionary<string, SharedNotes>()))
                {
                    foreach (var (note, _, missed) in play.TriesOf(starts).first)
                        passed[note] |= !missed;
                }
            }

            (Spot spot, double share)? best = null;

            for (int first = 0; first + notes <= starts.Length; first++)
            {
                var range = Enumerable.Range(first, notes);

                // Without a break in it, and not what they know already.
                if (range.Skip(1).Any(i => starts[i] - starts[i - 1] > same_spot * 2) || range.All(i => passed[i]))
                    continue;

                if (Math.Abs(range.Average(i => efforts[i]) - usualEffort) > as_hard)
                    continue;

                double share = range.Count(i => kinds[starts[i]].Contains(pattern)) / (double)notes;

                if (share > 0 && share > (best?.share ?? 0))
                    best = (new Spot(hash, starts[first], starts[first + notes - 1], default, Pattern: pattern), share);
            }

            return best;
        }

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
