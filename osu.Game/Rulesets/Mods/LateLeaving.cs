// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Legacy;
using osu.Game.Rulesets.Objects.Types;
using osuTK;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Whether the player's hand leaves a circle too late for the next one, and at what kinds of jumps: from every jump they tried in their latest plays (osu! only, <see cref="HandLeaving"/>).
    /// The Practice map has parts for that only while they do (2026-12-24: "isnt there a better way to break habit ?", "yes, build it when there's enough data").
    /// </summary>
    /// <remarks>
    /// It's a habit in many places, so practising one of them again and again teaches that place. The parts are from different maps, with different jumps one after the other, and come back until
    /// they're hit at the first try on a later day.
    /// In the record this was made on, 24 of 60 cursors that came too late at the first try of a day had left the circle before too late, where chance alone is 16%, on 10 maps. Which jumps it happens
    /// at could be told from the other maps by how much time there is, how far it is and whether it comes from a slider (0.78, from 0.67 to 0.84, where 0.5 is chance): the ones with less than 150 ms
    /// most, 1.4% of the time against 0.2% of the others. How often jumps like it are missed for any reason tells less (0.70). That was 24 of them in all, so it has to be looked at again.
    /// </remarks>
    public class LateLeaving
    {
        /// <summary>
        /// How many of the latest plays tell, as for <see cref="HurriedSliders"/>.
        /// </summary>
        private const int plays_recent = 60;

        /// <summary>
        /// The first version of the record that says which cursors left too late. Before that they all just came too late.
        /// </summary>
        private const int first_version = 21;

        /// <summary>
        /// The share of cursors that would have left that late by chance: it's said of those that left later than one standard deviation of the hits in the same play.
        /// </summary>
        private const double by_chance = 0.16;

        /// <summary>
        /// How much it has to stand out to need practice: chance alone does as much 1 time in 100.
        /// </summary>
        private const double needed = 2.33;

        /// <summary>
        /// Once there are parts for it, how much it has to stand out for them to stay: 1 time in 20. Lower, so they don't come and go with every play.
        /// </summary>
        private const double still_needed = 1.64;

        /// <summary>
        /// A habit shows on more than one or two maps. Those can just have a hard place.
        /// </summary>
        private const int fewest_maps = 3;

        /// <summary>
        /// The least a circle is away, in radii: ones that touch don't have to be left.
        /// </summary>
        private const double least_distance = 2;

        /// <summary>
        /// How alike jumps are that tell about each other, as a logarithm of the time and of the distance. The best of 0.15, 0.25 and 0.4 on maps left out.
        /// </summary>
        private const double alike = 0.25;

        /// <summary>
        /// How much less one after a slider tells about one after a circle, and the other way round.
        /// </summary>
        private static readonly double after_the_other = Math.Exp(-2);

        /// <summary>
        /// How many tries a jump is expected to have had already that went as jumps usually do, so a few don't say too much.
        /// </summary>
        private const int usual_tries = 20;

        /// <summary>
        /// Jumps are counted together with others this close, as a logarithm. Closer than that they're the same jump to the hand.
        /// </summary>
        private const double same = 0.1;

        /// <param name="Time">How long there is from the end of the note before.</param>
        /// <param name="Distance">How far it is, in radii of the circles.</param>
        /// <param name="AfterSlider">Whether the note before is a slider.</param>
        public readonly record struct Jump(double Time, double Distance, bool AfterSlider)
        {
            /// <summary>
            /// Whether it's the same to the hand as another one.
            /// </summary>
            public bool IsLike(Jump other) => AfterSlider == other.AfterSlider && Math.Abs(Math.Log(Time / other.Time)) < same && Math.Abs(Math.Log(Distance / other.Distance)) < same;
        }

        /// <param name="Map">The map it's from.</param>
        /// <param name="Start">When the note it goes to starts there.</param>
        /// <param name="Kind">What it's like, with the time in real milliseconds at the speed it was played at.</param>
        /// <param name="LeftLate">Whether the cursor came too late as it had left too late.</param>
        /// <param name="CameLate">Whether it came too late at all.</param>
        /// <param name="Missed">Whether the note was missed, for whatever reason.</param>
        /// <param name="Day">The day it was played (<see cref="PracticeHistory.DayOf"/>).</param>
        internal record struct Tried(string Map, double Start, Jump Kind, bool LeftLate, bool CameLate, bool Missed, DateTime Day = default);

        private readonly List<Tried> jumps;
        private readonly double usualSpeed;
        private readonly Dictionary<(int time, int distance, bool slider), (int tried, int late)> kinds;
        private readonly Dictionary<(int time, int distance, bool slider), double> chances = new Dictionary<(int time, int distance, bool slider), double>();

        /// <summary>
        /// How often the player leaves too late, of all jumps.
        /// </summary>
        public double Usual { get; }

        /// <summary>
        /// How many cursors came too late, and how many of those had left too late.
        /// </summary>
        public int CameLate { get; }

        /// <inheritdoc cref="CameLate"/>
        public int LeftLate { get; }

        /// <summary>
        /// How much leaving too late stands out from chance, in standard deviations.
        /// </summary>
        public double StandsOut { get; }

        /// <summary>
        /// On how many maps it happened.
        /// </summary>
        public int Maps { get; }

        /// <summary>
        /// The share of everything missed at the first try that's because of it.
        /// </summary>
        public double ShareOfMisses { get; }

        /// <param name="tried">Each jump at its first try in a play, oldest first.</param>
        /// <param name="misses">How many first tries were missed in the same plays, of everything.</param>
        /// <param name="usualSpeed">The speed the player usually plays at.</param>
        internal LateLeaving(IEnumerable<Tried> tried, int misses, double usualSpeed = 1)
        {
            // The rest of a day only tells how the practice went.
            jumps = tried.GroupBy(j => (j.Map, Math.Round(j.Start), j.Day)).Select(g => g.First()).ToList();
            this.usualSpeed = usualSpeed;
            kinds = jumps.GroupBy(j => cellOf(j.Kind)).ToDictionary(g => g.Key, g => (g.Count(), g.Count(j => j.LeftLate)));

            CameLate = jumps.Count(j => j.CameLate || j.LeftLate);
            LeftLate = jumps.Count(j => j.LeftLate);

            if (CameLate == 0)
                return;

            Usual = LeftLate / (double)jumps.Count;
            Maps = jumps.Where(j => j.LeftLate).Select(j => j.Map).Distinct().Count();
            ShareOfMisses = Math.Min(1, LeftLate / (double)Math.Max(1, misses));
            StandsOut = (LeftLate - by_chance * CameLate) / Math.Sqrt(CameLate * by_chance * (1 - by_chance));
        }

        private static (int time, int distance, bool slider) cellOf(Jump jump) => ((int)Math.Round(Math.Log(jump.Time) / same), (int)Math.Round(Math.Log(jump.Distance) / same), jump.AfterSlider);

        /// <summary>
        /// Whether the player should practise it.
        /// </summary>
        /// <param name="already">Whether the Practice map has parts for it now.</param>
        public bool Needed(bool already) => Maps >= fewest_maps && StandsOut >= (already ? still_needed : needed);

        /// <summary>
        /// How likely the player is to leave too late for a jump, by the ones like it.
        /// </summary>
        /// <param name="jump">The jump, with the time there is in the song.</param>
        public double ChanceAt(Jump jump)
        {
            var cell = cellOf(jump with { Time = jump.Time / usualSpeed });

            if (chances.TryGetValue(cell, out double known))
                return known;

            double tried = usual_tries, late = usual_tries * Usual;

            foreach (var (other, count) in kinds)
            {
                double time = (other.time - cell.time) * same / alike, distance = (other.distance - cell.distance) * same / alike;
                double tells = Math.Exp(-(time * time + distance * distance) / 2) * (other.slider == cell.slider ? 1 : after_the_other);
                tried += tells * count.tried;
                late += tells * count.late;
            }

            return chances[cell] = late / tried;
        }

        /// <summary>
        /// Whether every jump from one time to another was hit at the first try, on a later day than the first one it was played on.
        /// </summary>
        public bool HitOnReturn(string map, double start, double end)
        {
            var here = jumps.Where(j => j.Map == map && j.Start >= start - 1 && j.Start <= end + 1).ToList();

            return here.Count > 0 && here[^1].Day > here[0].Day && here.Where(j => j.Day == here[^1].Day).All(j => !j.Missed);
        }

        /// <summary>
        /// The maps the player left too late on, the most often first.
        /// </summary>
        public IEnumerable<string> MapsLeftLateOn => jumps.Where(j => j.LeftLate).GroupBy(j => j.Map).OrderByDescending(g => g.Count()).Select(g => g.Key);

        public string Says => $"{LeftLate} of {CameLate} late cursors left too late, on {Maps} maps, {Usual:P2} of {jumps.Count} jumps; stands out {StandsOut:N1}";

        /// <summary>
        /// The jumps of a map, by when the note each goes to starts (rounded).
        /// </summary>
        public static IReadOnlyDictionary<double, Jump> JumpsOf(IBeatmap playable)
        {
            var result = new Dictionary<double, Jump>();
            double radius = 64 * LegacyRulesetExtensions.CalculateScaleFromCircleSize(playable.Difficulty.CircleSize);

            for (int i = 1; i < playable.HitObjects.Count; i++)
            {
                HitObject before = playable.HitObjects[i - 1], note = playable.HitObjects[i];

                if (isPlace(before) && isPlace(note)
                    && jumpBetween(((IHasPosition)before).Position + ((before as IHasPathWithRepeats)?.CurvePositionAt(1) ?? Vector2.Zero), ((IHasPosition)note).Position, radius,
                        note.StartTime - before.GetEndTime(), before is IHasPath) is Jump jump)
                    result[Math.Round(note.StartTime)] = jump;
            }

            return result;

            // Not a spinner.
            static bool isPlace(HitObject o) => o is IHasPosition && (o is not IHasDuration || o is IHasPath);
        }

        private static Jump? jumpBetween(Vector2 from, Vector2 to, double radius, double time, bool afterSlider)
        {
            double distance = Vector2.Distance(from, to) / radius;
            return time <= 0 || time > HandLeaving.LONGEST || distance < least_distance ? null : new Jump(time, distance, afterSlider);
        }

        /// <param name="plays">Each osu! play with what was recorded about it, oldest first.</param>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/>.</param>
        /// <param name="jumpsIn">The jumps of a map by its hash (<see cref="JumpsOf"/>), for plays that didn't record where the notes were. Null if it isn't there any more.</param>
        internal static LateLeaving Of(IReadOnlyList<(JObject start, List<string> lines)> plays, IEnumerable<string> notes, Func<string, IReadOnlyDictionary<double, Jump>?> jumpsIn)
        {
            var byId = new Dictionary<string, string>();

            foreach (string line in notes)
            {
                if (line.StartsWith("{\"t\":\"notes\"", StringComparison.Ordinal))
                    byId[PracticeHistory.IdOf(line)] = line;
            }

            var tried = new List<Tried>();
            var speeds = new List<double>();
            var missed = new HashSet<(string map, double start, DateTime day)>();

            foreach (var (start, lines) in plays.Where(p => (int?)p.start["v"] >= first_version && (string?)p.start["id"] is string id && byId.ContainsKey(id)).TakeLast(plays_recent))
            {
                if (PracticeHistory.Parse(byId[(string)start["id"]!]) is not JObject played || played["tries"] is not JArray tries || played["objects"] is not JArray objects)
                    continue;

                var all = objects.OfType<JArray>().Where(o => o.Count >= 2).Select(o => (start: (double)o[0], end: (double)o[1])).OrderBy(o => o.start).ToArray();
                double[] starts = all.Select(o => o.start).ToArray();
                var day = PracticeHistory.DayOf(((DateTime?)start["at"])?.ToUniversalTime() ?? default);

                // What was said about each note missed at its first try.
                var says = new Dictionary<double, string?>();

                foreach (var miss in lines.Where(l => l.StartsWith("{\"t\":\"rewind\"", StringComparison.Ordinal)).Select(PracticeHistory.Parse).OfType<JObject>())
                {
                    if ((bool?)miss["first"] == true && (double?)miss["missed"] is double at)
                        says.TryAdd(Math.Round(at), (string?)miss["says"]);
                }

                // Where the notes were, if that was recorded.
                var places = new Dictionary<double, int[]>();
                double? radius = (double?)played["radius"];

                if (radius > 0 && played["places"] is JArray recorded)
                {
                    foreach (var (t, place) in tries.OfType<JArray>().Zip(recorded))
                    {
                        if (place is JArray { Count: >= 2 } at)
                            places[Math.Round((double)t[0])] = at.Select(v => (int)v).ToArray();
                    }
                }

                var seen = new HashSet<double>();

                foreach (var t in tries.OfType<JArray>().Where(t => t.Count >= 4))
                {
                    if ((double?)t[0] is not double time || (double?)t[3] is not double speed || speed <= 0)
                        continue;

                    speeds.Add(speed);

                    if (HurriedSliders.PlaceOf(start, time) is not var (map, there))
                        continue;

                    bool wasMissed = (double?)t[2] == 1;

                    if (wasMissed)
                        missed.Add((map, Math.Round(there), day));

                    int own = Array.BinarySearch(starts, time - 0.5);
                    own = own < 0 ? ~own : own;

                    // Not from one song to another.
                    if (own < 1 || own >= all.Length || Math.Abs(starts[own] - time) > 1 || !seen.Add(starts[own])
                        || HurriedSliders.PlaceOf(start, starts[own - 1]) is not var (mapBefore, thereBefore) || mapBefore != map || Math.Abs(there - thereBefore - (time - starts[own - 1])) > 2)
                        continue;

                    if (jumpTo(own, time, there, map) is not Jump jump)
                        continue;

                    string? said = says.GetValueOrDefault(Math.Round(time));
                    tried.Add(new Tried(map, there, jump with { Time = jump.Time / speed }, said == UI.MissMark.LEFT_LATE, said == UI.MissMark.CAME_LATE, wasMissed, day));
                }

                Jump? jumpTo(int own, double time, double there, string map)
                {
                    if (!places.TryGetValue(Math.Round(time), out int[]? to) || !places.TryGetValue(Math.Round(starts[own - 1]), out int[]? from))
                        return jumpsIn(map) is { } known && known.TryGetValue(Math.Round(there), out var jump) ? jump : null;

                    bool slider = from.Length >= 4;
                    return jumpBetween(new Vector2(from[slider ? 2 : 0], from[slider ? 3 : 1]), new Vector2(to[0], to[1]), radius!.Value, starts[own] - all[own - 1].end, slider);
                }
            }

            return new LateLeaving(tried, missed.Count, speeds.Count == 0 ? 1 : speeds.Order().ElementAt(speeds.Count / 2));
        }
    }
}
