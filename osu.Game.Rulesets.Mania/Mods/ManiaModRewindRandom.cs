// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Mania.Mods
{
    /// <summary>
    /// The notes that are played again swap columns, all of a column together like with Random: a chord stays a chord and a jack stays a jack.
    /// </summary>
    public class ManiaModRewindRandom : ModRewindRandom
    {
        /// <summary>
        /// How many ways to swap the columns are looked at for the best one: more than there are with four keys, and with more keys many are as good.
        /// </summary>
        private const int attempts = 200;

        private readonly Random random = new Random();

        /// <summary>
        /// The columns notes that were moved have in the map: every layout is made from those.
        /// </summary>
        private readonly Dictionary<ManiaHitObject, int> inTheMap = new Dictionary<ManiaHitObject, int>();

        public override NotesMoved? Move(DrawableRuleset ruleset, IBeatmap beatmap, double from, double to)
        {
            if (beatmap is not ManiaBeatmap mania)
                return null;

            var notes = mania.HitObjects.OrderBy(o => o.StartTime).ToArray();
            var again = notes.Where(o => o.StartTime >= from && o.StartTime <= to).ToArray();

            if (again.Length == 0)
                return null;

            // What the notes could get in the way of: long notes that are still held, and what comes next.
            double end = again.Max(o => o.GetEndTime());
            var others = notes.Where(o => (o.StartTime < from && o.GetEndTime() >= from) || (o.StartTime > to && SamePart(beatmap, o.StartTime, to))).ToArray();

            double closest = closestTogether(notes.Where(o => o.GetEndTime() >= from && o.StartTime <= end)) ?? closestTogether(notes) ?? 0;

            foreach (var note in again)
                inTheMap.TryAdd(note, note.Column);

            int[]? columns = Find(mania.TotalColumns, again.Select(o => (inTheMap[o], o.Column, o.StartTime, o.GetEndTime())).ToArray(),
                others.TakeWhile(o => o.StartTime <= end + closest).Select(o => (o.Column, o.StartTime, o.GetEndTime())).ToArray(), closest, random);

            if (columns == null)
                return null;

            var before = again.Select(o => (o.StartTime, inMap: inTheMap[o], was: o.Column)).ToArray();
            var held = notes.Where(o => o.StartTime < from && o.GetEndTime() >= from).Select(o => (o.Column, o.GetEndTime())).ToArray();

            foreach (var note in again)
            {
                int column = columns[inTheMap[note]];

                if (note.Column == column)
                    continue;

                // Each column has its own notes.
                ruleset.Playfield.Remove(note);
                note.Column = column;

                foreach (var nested in note.NestedHitObjects.OfType<ManiaHitObject>())
                    nested.Column = column;

                ruleset.Playfield.Add(note);
            }

            return new NotesMoved(again[0], Lane: (time, lane) => lane >= 0 && lane < columns.Length ? LanesAt(time, columns, before, held)[lane] : lane);
        }

        /// <summary>
        /// Which lane now is what each lane was at a time. Never the same one for two of them.
        /// </summary>
        /// <param name="time">When, in the song's time.</param>
        /// <param name="columns">The new column of each one in the map.</param>
        /// <param name="moved">The notes that moved, in order: when they start, their column in the map and the one they were in.</param>
        /// <param name="held">Long notes that were held already where it went back to, which stay in their column until they end.</param>
        public static int[] LanesAt(double time, int[] columns, (double start, int inMap, int was)[] moved, (int column, double end)[] held)
        {
            int?[] now = new int?[columns.Length];

            foreach (var (column, end) in held)
            {
                if (end >= time - 1)
                    now[column] = column;
            }

            // Notes from different rewinds can have had different columns, so it goes by the last one that was in that lane.
            foreach (var (start, inMap, was) in moved.Reverse())
            {
                if (start <= time + 1 && now[was] == null && !now.Contains(columns[inMap]))
                    now[was] = columns[inMap];
            }

            // Lanes nothing was in stay what they are if they can.
            for (int lane = 0; lane < now.Length; lane++)
            {
                if (!now.Contains(lane))
                    now[lane] ??= lane;
            }

            for (int lane = 0; lane < now.Length; lane++)
                now[lane] ??= Enumerable.Range(0, now.Length).First(c => !now.Contains(c));

            return now.Select(lane => lane!.Value).ToArray();
        }

        /// <summary>
        /// Finds which column each column's notes go to.
        /// </summary>
        /// <param name="count">How many columns there are.</param>
        /// <param name="notes">The notes to move: their column in the map, the one they're in now, and from when to when they are.</param>
        /// <param name="others">Notes near them that stay where they are.</param>
        /// <param name="closest">How soon after each other two notes can be in a column without being harder than what's there.</param>
        /// <param name="random">What picks the columns.</param>
        /// <returns>The new column of each one in the map, or null if they can't go anywhere else.</returns>
        public static int[]? Find(int count, (int column, int now, double start, double end)[] notes, (int column, double start, double end)[] others, double closest, Random random)
        {
            int[]? best = null;
            double least = double.PositiveInfinity;

            for (int i = 0; i < attempts && least > 0; i++)
            {
                int[] columns = Enumerable.Range(0, count).ToArray();
                random.Shuffle(columns);

                // Notes that are where they were.
                double cost = notes.Count(n => columns[n.column] == n.now);

                // As it is now is the other choice.
                if (cost == notes.Length)
                    continue;

                foreach (var other in others)
                {
                    foreach (var note in notes)
                    {
                        if (columns[note.column] != other.column)
                            continue;

                        double gap = note.start < other.start ? other.start - note.end : note.start - other.end;

                        // One can't be hit while the other is held. Closer together than any there are is only worse than staying in the same column.
                        cost += gap <= 0 ? double.PositiveInfinity : gap < closest ? 1 + (closest - gap) / closest : 0;
                    }
                }

                if (cost < least)
                    (least, best) = (cost, columns);
            }

            return best;
        }

        /// <summary>
        /// The least time from the end of a note to the next one in its column.
        /// </summary>
        private static double? closestTogether(IEnumerable<ManiaHitObject> notes)
        {
            double? least = null;

            foreach (var column in notes.GroupBy(o => o.Column))
            {
                double? last = null;

                foreach (var note in column)
                {
                    if (last is double end && note.StartTime > end && !(note.StartTime - end >= least))
                        least = note.StartTime - end;

                    last = note.GetEndTime();
                }
            }

            return least;
        }
    }
}
