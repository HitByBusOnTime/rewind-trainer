// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Whether the player lets go of sliders to get to the next note, when that comes right after them: from how they held every slider in their latest plays (osu! only).
    /// The Practice map has parts for that only while they do (2026-12-26: "make the sliders thing apear when its visible its needed not all the time cause if somoane gets this and dosent need
    /// slider practice to not apear for them").
    /// </summary>
    /// <remarks>
    /// Only the first try at a slider on each day counts, as what matters is what's left of the practice when they come back (2026-12-26: "maximize the amount of skill that survives time").
    /// Sliders with the next note soon after are compared with the other sliders of the same map, so neither a map that's hard to hold nor someone who lets go of all of them alike looks like it.
    /// In the record this was made on, 4659 first tries of a day, the ones with the next note soonest were let go of 2.8 times as often as others of the same map, which stands out 5 times as
    /// much as chance does, and still 2.1 times as often as others that are as long. Being short told less: 1.7 times as often as others with the same wait after them.
    /// </remarks>
    public class HurriedSliders
    {
        /// <summary>
        /// How many of the latest plays tell. With 30 it came and went from play to play in that record.
        /// </summary>
        private const int plays_recent = 60;

        /// <summary>
        /// The share of the sliders with the next note soonest that are the hurried ones, for each player: how soon that is depends on what they play and how fast.
        /// </summary>
        private const double soonest = 1 / 3d;

        /// <summary>
        /// How much letting go of hurried ones has to stand out to need practice: chance alone does as much 1 time in 100.
        /// </summary>
        private const double needed = 2.33;

        /// <summary>
        /// Once there are parts for it, how much it has to stand out for them to stay: 1 time in 20. Lower, so they don't come and go with every play.
        /// </summary>
        private const double still_needed = 1.64;

        /// <summary>
        /// A habit shows on more than one or two maps. Those can just have a slider that's hard to hold.
        /// </summary>
        private const int fewest_maps = 3;

        /// <summary>
        /// How many tries a slider is expected to have had already, that went like those at all the other hurried ones, so a single one doesn't say too much.
        /// </summary>
        private const int usual_tries = 2;

        /// <param name="Play">The play it was in.</param>
        /// <param name="Map">The map it's from.</param>
        /// <param name="Start">When it starts there.</param>
        /// <param name="Wait">How long after its end the next note comes, in real milliseconds at the speed it was played at.</param>
        /// <param name="LetGo">Whether it was let go of too early at the first try.</param>
        /// <param name="Day">The day it was played (<see cref="PracticeHistory.DayOf"/>).</param>
        internal record struct Held(int Play, string Map, double Start, double Wait, bool LetGo, DateTime Day = default);

        private readonly List<Held> sliders;
        private readonly Dictionary<(string map, double start), (int tried, int letGo)> places;
        private readonly double usualSpeed;

        /// <summary>
        /// How long the wait after the hurried ones is at most, in real milliseconds.
        /// </summary>
        public double Soon { get; }

        /// <summary>
        /// How often the player lets go of a hurried one, and of the others.
        /// </summary>
        public double LetGo { get; }

        /// <inheritdoc cref="LetGo"/>
        public double OthersLetGo { get; }

        /// <summary>
        /// How much letting go of hurried ones stands out from the other sliders of the same maps, in standard deviations.
        /// </summary>
        public double StandsOut { get; }

        /// <summary>
        /// On how many maps a hurried one was let go of.
        /// </summary>
        public int Maps { get; }

        /// <summary>
        /// The share of everything missed at the first try that's a hurried slider let go of.
        /// </summary>
        public double ShareOfMisses { get; }

        /// <param name="held">How each slider was held at its first try, oldest first.</param>
        /// <param name="misses">How many first tries were missed in the same plays, of everything.</param>
        /// <param name="usualSpeed">The speed the player usually plays at.</param>
        internal HurriedSliders(IEnumerable<Held> held, int misses, double usualSpeed = 1)
        {
            // The rest of a day only tells how the practice went.
            sliders = held.GroupBy(s => (s.Map, Math.Round(s.Start), s.Day)).Select(g => g.First()).ToList();
            this.usualSpeed = usualSpeed;
            places = sliders.GroupBy(s => (s.Map, Math.Round(s.Start))).ToDictionary(g => g.Key, g => (g.Count(), g.Count(s => s.LetGo)));

            if (sliders.Count == 0)
                return;

            Soon = sliders.Select(s => s.Wait).Order().ElementAt((int)Math.Ceiling(sliders.Count * soonest) - 1);

            var hurried = sliders.Where(s => s.Wait <= Soon).ToList();
            var others = sliders.Where(s => s.Wait > Soon).ToList();

            LetGo = shareLetGo(hurried);
            OthersLetGo = shareLetGo(others);
            Maps = hurried.Where(s => s.LetGo).Select(s => s.Map).Distinct().Count();
            ShareOfMisses = Math.Min(1, hurried.Count(s => s.LetGo) / (double)Math.Max(1, misses));

            // Mantel and Haenszel's test: how many hurried ones were let go of on each map, against how many would be if the wait made no difference there.
            double more = 0, spread = 0;

            foreach (var map in sliders.GroupBy(s => s.Map))
            {
                double all = map.Count(), soon = map.Count(s => s.Wait <= Soon), letGo = map.Count(s => s.LetGo);

                if (all < 2)
                    continue;

                more += map.Count(s => s.LetGo && s.Wait <= Soon) - soon * letGo / all;
                spread += soon * (all - soon) * letGo * (all - letGo) / (all * all * (all - 1));
            }

            StandsOut = spread > 0 ? more / Math.Sqrt(spread) : 0;

            static double shareLetGo(IReadOnlyCollection<Held> some) => some.Count == 0 ? 0 : some.Count(s => s.LetGo) / (double)some.Count;
        }

        /// <summary>
        /// Whether the player should practise them.
        /// </summary>
        /// <param name="already">Whether the Practice map has parts for it now.</param>
        public bool Needed(bool already) => Maps >= fewest_maps && StandsOut >= (already ? still_needed : needed);

        /// <summary>
        /// How likely the player is to let go of a slider too early, or zero for one that isn't hurried.
        /// </summary>
        /// <param name="map">The map it's in.</param>
        /// <param name="start">When it starts.</param>
        /// <param name="wait">How long after its end the next note comes in the song.</param>
        public double ChanceAt(string map, double start, double wait)
        {
            if (wait / usualSpeed > Soon)
                return 0;

            var (tried, letGo) = places.GetValueOrDefault((map, Math.Round(start)));
            return (letGo + LetGo * usual_tries) / (tried + usual_tries);
        }

        /// <summary>
        /// Whether every slider from one time to another was held at the first try, on a later day than the last one it was practised on: what's held right after practising it can be
        /// gone the next day.
        /// </summary>
        public bool HeldOnReturn(string map, double start, double end)
        {
            var here = sliders.Where(s => s.Map == map && s.Start >= start - 1 && s.Start <= end + 1).ToList();

            return here.Count > 0 && here[^1].Day > here[0].Day && here.Where(s => s.Day == here[^1].Day).All(s => !s.LetGo);
        }

        /// <summary>
        /// The maps hurried ones were let go of on, the most often first.
        /// </summary>
        public IEnumerable<string> MapsLetGoOn => sliders.Where(s => s.LetGo && s.Wait <= Soon).GroupBy(s => s.Map).OrderByDescending(g => g.Count()).Select(g => g.Key);

        public string Says => $"with the next note {Soon:N0} ms after them at most let go of {LetGo:P1} of the time, the others {OthersLetGo:P1}, on {Maps} maps; stands out {StandsOut:N1}";

        /// <param name="plays">Each osu! play with what was recorded about it, oldest first.</param>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/>.</param>
        internal static HurriedSliders Of(IReadOnlyList<(JObject start, List<string> lines)> plays, IEnumerable<string> notes)
        {
            var byId = new Dictionary<string, string>();

            foreach (string line in notes)
            {
                if (line.StartsWith("{\"t\":\"notes\"", StringComparison.Ordinal))
                    byId[PracticeHistory.IdOf(line)] = line;
            }

            var held = new List<Held>();
            var speeds = new List<double>();
            int misses = 0, number = 0;

            foreach (var (start, lines) in plays.Where(p => (string?)p.start["id"] is string id && byId.ContainsKey(id)).TakeLast(plays_recent))
            {
                number++;

                if (PracticeHistory.Parse(byId[(string)start["id"]!]) is not JObject played || played["tries"] is not JArray tries || played["objects"] is not JArray objects)
                    continue;

                var all = objects.OfType<JArray>().Where(o => o.Count >= 2).Select(o => (start: (double)o[0], end: (double)o[1])).OrderBy(o => o.start).ToArray();
                double[] starts = all.Select(o => o.start).ToArray();

                if (all.Length == 0)
                    continue;

                var day = PracticeHistory.DayOf(((DateTime?)start["at"])?.ToUniversalTime() ?? default);
                var letGo = new HashSet<double>();

                foreach (var miss in lines.Where(l => l.StartsWith("{\"t\":\"rewind\"", StringComparison.Ordinal) || l.StartsWith("{\"t\":\"slip\"", StringComparison.Ordinal))
                                          .Select(PracticeHistory.Parse).OfType<JObject>())
                {
                    if ((bool?)miss["first"] != true || (bool?)miss["rule"] == true || (double?)miss["missed"] is not double at)
                        continue;

                    misses++;

                    // Something missed for its timing after a slider's start and before the next note is its end.
                    if ((string?)miss["cause"] == UI.MissCauses.TIMING && last(at) is var slider && slider.end - slider.start > 2 && at > slider.start + 2)
                        letGo.Add(slider.start);
                }

                var seen = new HashSet<double>();

                foreach (var t in tries.OfType<JArray>().Where(t => t.Count >= 4))
                {
                    if ((double?)t[0] is not double time || (double?)t[3] is not double speed || speed <= 0)
                        continue;

                    speeds.Add(speed);

                    if (last(time) is var slider && Math.Abs(slider.start - time) <= 1 && slider.end - slider.start > 2 && seen.Add(slider.start) && PlaceOf(start, slider.start) is var (map, there))
                        held.Add(new Held(number, map, there, waitAfter(slider.start, slider.end) / speed, letGo.Contains(slider.start), day));
                }

                double waitAfter(double from, double to)
                {
                    int next = Array.FindIndex(starts, s => s > from + 1);
                    return next < 0 ? double.PositiveInfinity : starts[next] - to;
                }

                (double start, double end) last(double time)
                {
                    int index = Array.BinarySearch(starts, time + 0.5);
                    return all[Math.Max(0, index >= 0 ? index : ~index - 1)];
                }
            }

            return new HurriedSliders(held, misses, speeds.Count == 0 ? 1 : speeds.Order().ElementAt(speeds.Count / 2));
        }

        /// <summary>
        /// The map something is from and when it is there: another one than was played if that's made of parts of others.
        /// </summary>
        internal static (string map, double time)? PlaceOf(JObject play, double time)
        {
            if (play["parts"] is not JArray parts)
                return ((string)play["map"]!, time);

            foreach (var part in parts.OfType<JObject>())
            {
                if ((string?)part["map"] is string map && (double?)part["at"] is double at && (double?)part["start"] is double from && (double?)part["end"] is double to
                    && time >= at - 1 && time <= at + to - from + 1)
                    return (map, time - at + from);
            }

            return null;
        }
    }
}
