// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: puts parts of maps in an order where each one prepares the next (2026-12-23: "it must start from something that helps in doing the future pattern in the map
    /// because of how that pattern is").
    /// </summary>
    /// <remarks>
    /// What makes one part prepare another is measured, not named: the same way of reaching a note, which is how fast it comes after the one before in real time and the other values of
    /// its <see cref="ShapeCatalog"/> shape. In the player's record each doubling of how often a way was played earlier that day, in other maps, went with 6-10% fewer first misses
    /// at it in osu! and 7-13% in mania (next to how common it is at all, and to playing it only later that day). The same two or three notes in a row added nothing to that.
    /// Nothing easier is put in for it: the parts are those the player misses, only their order is told here.
    /// </remarks>
    public static class PatternChain
    {
        /// <summary>
        /// A part of a map as the ways its notes are reached.
        /// </summary>
        /// <param name="Spot">The part.</param>
        /// <param name="Ways">How many of its notes are reached each way, and how many misses the player is expected to have at those.</param>
        public record Piece(PracticeSpots.Spot Spot, IReadOnlyDictionary<int, (int times, double misses)> Ways);

        /// <summary>
        /// How many steps of speed there are in twice as fast, as it was measured with.
        /// </summary>
        private const int steps_in_double = 4;

        /// <summary>
        /// From this long after the note before it's a new start, and how long exactly doesn't matter.
        /// </summary>
        private const double new_start = 1000;

        /// <param name="spot">The part.</param>
        /// <param name="playable">The map it's in, with the notes where they'll be.</param>
        /// <param name="ruleset">The ruleset's <see cref="RulesetInfo.OnlineID"/>.</param>
        /// <param name="misses">How many misses the player is expected to have at each note, by its time. Without it, as many at each.</param>
        public static Piece Of(PracticeSpots.Spot spot, IBeatmap playable, int ruleset, IReadOnlyDictionary<double, double>? misses = null)
        {
            var ways = new Dictionary<int, (int times, double misses)>();

            foreach (var (time, way) in WaysOf(playable, ruleset, spot.Start - 1, spot.End + 1))
            {
                var (times, expected) = ways.GetValueOrDefault(way);
                ways[way] = (times + 1, expected + (misses == null ? 1 : misses.GetValueOrDefault(time)));
            }

            return new Piece(spot, ways);
        }

        /// <summary>
        /// The way each note is reached from the one before. The first one isn't reached from anywhere.
        /// </summary>
        /// <param name="playable">The map.</param>
        /// <param name="ruleset">The ruleset's ID.</param>
        /// <param name="from">Only notes from here on.</param>
        /// <param name="to">Only notes until then.</param>
        public static IEnumerable<(double time, int way)> WaysOf(IBeatmap playable, int ruleset, double from = double.NegativeInfinity, double to = double.PositiveInfinity)
        {
            var parts = ShapeCatalog.PartsOf(ruleset);
            double? before = null;

            foreach (var (time, shape) in ShapeCatalog.Of(playable, ruleset).Where(n => n.Key >= from && n.Key <= to).OrderBy(n => n.Key))
            {
                // Nothing comes before the first note but the count-in. Notes pressed together are reached once.
                if (before is double last && time - last > 1)
                {
                    int way = time - last >= new_start ? 0 : (int)Math.Round(Math.Log2(new_start / (time - last)) * steps_in_double);

                    // How many beats it takes is part of the shape too, but the hand only knows how fast it is. What Random changes is another one each time.
                    for (int p = 1; p < parts.Count; p++)
                        way = way * parts[p].Values.Length + (parts[p].ChangedByRandom ? 0 : shape[(ShapeCatalog.STEPS - 1) * parts.Count + p]);

                    yield return (time, way);
                }

                if (before == null || time - before > 1)
                    before = time;
            }
        }

        /// <summary>
        /// How much playing one part first helps with another: the misses expected at the ways they share, times how often those ways get doubled.
        /// </summary>
        /// <param name="first">The part played first.</param>
        /// <param name="then">The one it helps with.</param>
        /// <param name="played">How often each way was played before both.</param>
        public static double Help(Piece first, Piece then, IReadOnlyDictionary<int, int>? played = null)
        {
            double help = 0;

            foreach (var (way, (_, misses)) in then.Ways)
            {
                if (first.Ways.TryGetValue(way, out var shared))
                {
                    double before = 1 + (played?.GetValueOrDefault(way) ?? 0);
                    help += misses * Math.Log2((before + shared.times) / before);
                }
            }

            return help;
        }

        /// <summary>
        /// Of some parts, what helps most with those the player is stuck at first, and otherwise as they were.
        /// </summary>
        public static IEnumerable<PracticeSpots.Spot> MostHelpfulFirst(IEnumerable<PracticeSpots.Spot> parts, IReadOnlyCollection<Piece> goals, Func<PracticeSpots.Spot, Piece> pieceOf)
            => goals.Count == 0 ? parts : parts.OrderByDescending(p =>
            {
                var piece = pieceOf(p);
                return goals.Sum(g => Help(piece, g));
            });

        /// <summary>
        /// The parts so that each comes after what prepares it. They come in the order they're given, but before each the part that helps with it most, if that helps it more than the
        /// other way round, and more than everything before them already does. Before that one what helps with it, and so on: each step carries the next.
        /// </summary>
        /// <param name="parts">The parts, the most important first.</param>
        /// <param name="pieceOf">What a part is made of, or null to leave them in the order they're given.</param>
        /// <remarks>
        /// As few as possible of the same song come one after another. Going back and forth between things is harder than doing one after another, and much more of it stays.
        /// What's back from the day before (<see cref="PracticeSpots.StuckYesterday"/>) comes before all the others, in such an order as well.
        /// </remarks>
        public static IReadOnlyList<PracticeSpots.Spot> Order(IEnumerable<PracticeSpots.Spot> parts, Func<PracticeSpots.Spot, Piece>? pieceOf = null)
        {
            var left = parts.ToList();
            var result = new List<PracticeSpots.Spot>();
            var pieces = pieceOf == null ? null : left.Distinct().ToDictionary(s => s, pieceOf);
            var played = new Dictionary<int, int>();

            while (left.Count > 0)
            {
                var next = left.Any(s => s.Yesterday == true) ? left.Where(s => s.Yesterday == true).ToList() : left;

                // The song with the most left, or there would be only that one at the end.
                var most = next.GroupBy(s => s.Map).OrderByDescending(g => g.Count()).First();
                string? last = result.LastOrDefault()?.Map;

                climbTo(most.Count() > (next.Count + 1) / 2 && most.Key != last
                    ? most.First()
                    : next.FirstOrDefault(s => s.Map != last) ?? next[0]);
            }

            return result;

            void climbTo(PracticeSpots.Spot goal)
            {
                left.Remove(goal);

                if (pieces != null)
                {
                    if (helperOf(pieces[goal]) is PracticeSpots.Spot helper)
                        climbTo(helper);

                    foreach (var (way, (times, _)) in pieces[goal].Ways)
                        played[way] = played.GetValueOrDefault(way) + times;
                }

                result.Add(goal);
            }

            PracticeSpots.Spot? helperOf(Piece goal)
            {
                string? last = result.LastOrDefault()?.Map;
                double most = goal.Ways.Sum(w => w.Value.misses * Math.Log2(1 + played.GetValueOrDefault(w.Key)));
                PracticeSpots.Spot? best = null;

                foreach (var spot in left)
                {
                    if (spot.Map == goal.Spot.Map || spot.Map == last || (goal.Spot.Yesterday == true && spot.Yesterday != true))
                        continue;

                    double help = Help(pieces![spot], goal, played);

                    if (help > most && help > Help(goal, pieces[spot], played))
                        (best, most) = (spot, help);
                }

                return best;
            }
        }
    }
}
