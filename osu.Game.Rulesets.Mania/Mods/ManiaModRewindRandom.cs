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
    /// The notes that are played again are in other columns. Around the missed one all of a column go to the same one, like with Random, so it's the same move for other fingers. Before that every chord
    /// goes to columns of its own, as many notes at once and about as close together in a column as the map has them, so another pattern leads into it.
    /// </summary>
    public class ManiaModRewindRandom : ModRewindRandom
    {
        /// <summary>
        /// How many ways to swap the columns are looked at for the best one: more than there are with four keys, and with more keys many are as good.
        /// </summary>
        private const int attempts = 200;

        /// <summary>
        /// How many other lead-ins are looked at for the one that's most like the map in how often the same finger is needed.
        /// </summary>
        private const int lead_ins = 40;

        private readonly Random random = new Random();

        /// <summary>
        /// The columns notes that were moved have in the map: every layout is made from those.
        /// </summary>
        private readonly Dictionary<ManiaHitObject, int> inTheMap = new Dictionary<ManiaHitObject, int>();

        public override NotesMoved? Move(DrawableRuleset ruleset, IBeatmap beatmap, double from, double to, double missed, OtherWay? other = null)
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

            int[] now = again.Select(o => columns[inTheMap[o]]).ToArray();
            double? sameFrom = null;
            string? wayNow = null;

            int last = LastOfLeadIn(again, missed);
            int core = last < 0 ? 0 : Array.FindIndex(again, o => o.StartTime > again[last].StartTime - 1);
            int[] asInTheMap = now.ToArray();

            // Whether it's for a finger that was just needed is all that can be another way to get to a note.
            if (other != null && last >= 0 && last + 1 < again.Length && again[last + 1].StartTime <= missed + 1)
            {
                int[] next = Enumerable.Range(last + 1, again.Length - last - 1).Where(i => again[i].StartTime < again[last + 1].StartTime + 1).ToArray();
                bool same = !next.Any(i => again[core..(last + 1)].Any(o => inTheMap[o] == inTheMap[again[i]]));

                var rest = again.Skip(last + 1).Select((o, i) => (now[last + 1 + i], o.StartTime, o.GetEndTime())).Concat(others.Select(o => (o.Column, o.StartTime, o.GetEndTime()))).ToArray();

                if (OtherFinger(mania.TotalColumns, again[core..(last + 1)].Select((o, i) => (now[core + i], o.StartTime, o.GetEndTime())).ToArray(), next.Select(i => now[i]).ToArray(), rest, closest, same,
                        random) is int[] chord)
                {
                    chord.CopyTo(now, core);
                    wayNow = same ? "same finger" : "other finger";
                }
            }

            // With the chord right before the missed one, what comes from there on is as it was.
            if (last > 0 && core > 0)
            {
                var stay = again.Skip(core).Select((o, i) => (inTheMap[o], now[core + i], o.StartTime, o.GetEndTime()))
                                .Concat(others.Select(o => (inTheMap.GetValueOrDefault(o, o.Column), o.Column, o.StartTime, o.GetEndTime()))).ToArray();

                if (OtherLeadIn(mania.TotalColumns, again.Take(core).Select(o => (inTheMap[o], o.Column, o.StartTime, o.GetEndTime())).ToArray(), stay, closest, random) is int[] leadIn)
                {
                    leadIn.CopyTo(now, 0);
                    sameFrom = again[core].StartTime;
                }
                else if (wayNow != null)
                {
                    // What leads up to it could be in the way.
                    now = asInTheMap;
                    wayNow = null;
                }
            }

            var before = again.Select((o, i) => (o.StartTime, was: o.Column, now: now[i])).ToArray();
            var held = notes.Where(o => o.StartTime < from && o.GetEndTime() >= from).Select(o => (o.Column, o.GetEndTime())).ToArray();

            for (int i = 0; i < again.Length; i++)
            {
                var note = again[i];
                int column = now[i];

                if (note.Column == column)
                    continue;

                // Each column has its own notes.
                ruleset.Playfield.Remove(note);
                note.Column = column;

                foreach (var nested in note.NestedHitObjects.OfType<ManiaHitObject>())
                    nested.Column = column;

                ruleset.Playfield.Add(note);
            }

            return new NotesMoved(again[0], Lane: (time, lane) => lane >= 0 && lane < columns.Length ? LanesAt(time, columns.Length, before, held)[lane] : lane, SameFrom: sameFrom, Other: wayNow);
        }

        /// <summary>
        /// Which lane now is what each lane was at a time. Never the same one for two of them.
        /// </summary>
        /// <param name="time">When, in the song's time.</param>
        /// <param name="count">How many columns there are.</param>
        /// <param name="moved">The notes that moved, in order: when they start, the column they were in and the one they're in now.</param>
        /// <param name="held">Long notes that were held already where it went back to, which stay in their column until they end.</param>
        public static int[] LanesAt(double time, int count, (double start, int was, int now)[] moved, (int column, double end)[] held)
        {
            int?[] now = new int?[count];

            foreach (var (column, end) in held)
            {
                if (end >= time - 1)
                    now[column] = column;
            }

            // Notes from different rewinds can have had different columns, so it goes by the last one that was in that lane.
            foreach (var (start, was, isNow) in moved.Reverse())
            {
                if (start <= time + 1 && now[was] == null && !now.Contains(isNow))
                    now[was] = isNow;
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
        /// Finds other columns for the notes right before some, so that one of those is for the same finger again, or none is.
        /// </summary>
        /// <param name="count">How many columns there are.</param>
        /// <param name="chord">The notes to move: their column, and from when to when they are.</param>
        /// <param name="next">The columns of the ones right after them.</param>
        /// <param name="others">Everything near them that stays, with the ones right after them.</param>
        /// <param name="closest">How soon after each other two notes can be in a column. The same finger is never needed again sooner than the map does it.</param>
        /// <param name="same">Whether it's to be the same finger.</param>
        /// <param name="random">What picks the columns.</param>
        /// <returns>The new column of each note, with as few of them moved as it takes. Null if there's no way.</returns>
        public static int[]? OtherFinger(int count, (int column, double start, double end)[] chord, int[] next, (int column, double start, double end)[] others, double closest, bool same, Random random)
        {
            int[]? best = null;
            int most = -1;

            for (int i = 0; i < attempts; i++)
            {
                int[] columns = Enumerable.Range(0, count).ToArray();
                random.Shuffle(columns);
                columns = columns[..chord.Length];

                if (columns.Any(next.Contains) != same)
                    continue;

                if (chord.Where((n, j) => others.Any(o => o.column == columns[j] && Math.Max(o.start - n.end, n.start - o.end) < Math.Max(1, closest - 1))).Any())
                    continue;

                int stay = chord.Where((n, j) => columns[j] == n.column).Count();

                if (stay > most)
                    (most, best) = (stay, columns);
            }

            return best;
        }

        /// <summary>
        /// Finds another pattern for the notes that lead up to others.
        /// </summary>
        /// <param name="count">How many columns there are.</param>
        /// <param name="notes">The notes, in order: their column in the map, the one they're in now, and from when to when they are.</param>
        /// <param name="others">Everything near them, where it's going to be: its column in the map, its column, and from when to when it is.</param>
        /// <param name="closest">How soon after each other two notes can be in a column.</param>
        /// <param name="random">What picks the columns.</param>
        /// <returns>The new column of each note, or null if there's no room for them.</returns>
        public static int[]? OtherLeadIn(int count, (int column, int now, double start, double end)[] notes, (int inMap, int column, double start, double end)[] others, double closest, Random random)
        {
            double inTheMap = sameFinger(notes.Select(n => (n.column, n.start, n.end)).Concat(others.Select(o => (o.inMap, o.start, o.end))));

            int[]? best = null;
            double least = double.PositiveInfinity;

            for (int i = 0; i < lead_ins; i++)
            {
                if (tryLeadIn() is not int[] columns)
                    continue;

                double now = sameFinger(notes.Select((n, j) => (columns[j], n.start, n.end)).Concat(others.Select(o => (o.column, o.start, o.end))));
                double most = Math.Max(now, inTheMap);

                // Easier would teach less, and harder isn't what's practised here.
                double cost = notes.Where((n, j) => columns[j] == n.now).Count() / (double)notes.Length + (most > 0 ? 2 * Math.Abs(now - inTheMap) / most : 0);

                if (cost < least)
                    (least, best) = (cost, columns);
            }

            return best;

            int[]? tryLeadIn()
            {
                int[] columns = new int[notes.Length];
                var placed = others.Select(o => (o.column, o.start, o.end)).ToList();

                // Backwards, a chord at a time.
                for (int end = notes.Length; end > 0;)
                {
                    int start = end - 1;

                    while (start > 0 && notes[end - 1].start - notes[start - 1].start < 1)
                        start--;

                    var chord = notes[start..end];

                    int[] free = Enumerable.Range(0, count).Where(c => chord.All(n => placed.All(p => p.column != c || apart(n, p) >= Math.Max(1, closest - 1)))).ToArray();

                    if (free.Length < chord.Length)
                        return null;

                    random.Shuffle(free);

                    for (int j = start; j < end; j++)
                    {
                        columns[j] = free[j - start];
                        placed.Add((columns[j], notes[j].start, notes[j].end));
                    }

                    end = start;
                }

                return columns;
            }

            static double apart((int, int, double start, double end) note, (int, double start, double end) other) => Math.Max(other.start - note.end, note.start - other.end);
        }

        /// <summary>
        /// How much the same fingers are needed again: a note that comes twice as soon after the one before in its column counts twice as much.
        /// </summary>
        private static double sameFinger(IEnumerable<(int column, double start, double end)> notes)
        {
            double sum = 0;

            foreach (var column in notes.GroupBy(n => n.column))
            {
                double? last = null;

                foreach (var note in column.OrderBy(n => n.start))
                {
                    if (last is double end)
                        sum += 1 / Math.Max(1, note.start - end);

                    last = note.end;
                }
            }

            return sum;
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
