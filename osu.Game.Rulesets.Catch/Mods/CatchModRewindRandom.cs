// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Catch.Beatmaps;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Catch.UI;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Catch.Mods
{
    /// <summary>
    /// The fruits that are played again fall somewhere else, on the other side for some. The missed one is as far from the one before as it was, and the way to
    /// that one is another pattern: other distances, as fast all in all, and turns at other places.
    /// </summary>
    public class CatchModRewindRandom : ModRewindRandom
    {
        /// <summary>
        /// How many layouts are looked at for the best one. With few fruits there are only a few, and always taking the very best would soon make it the same two over and over.
        /// </summary>
        private const int attempts = 8;

        private readonly Random random = new Random();

        /// <summary>
        /// Fruits that were moved, as the map has them: every layout is made from that.
        /// </summary>
        private readonly Dictionary<CatchHitObject, (Note note, float[] nested, PathControlPoint[] points)> inTheMap = new Dictionary<CatchHitObject, (Note note, float[] nested, PathControlPoint[] points)>();

        /// <summary>
        /// The ones that are mirrored now.
        /// </summary>
        private readonly HashSet<CatchHitObject> mirrored = new HashSet<CatchHitObject>();

        /// <summary>
        /// A fruit or a juice stream as the map has it.
        /// </summary>
        /// <param name="Start">Where it starts.</param>
        /// <param name="End">Where it ends: the same for a fruit.</param>
        /// <param name="Left">How far left of its start it goes.</param>
        /// <param name="Right">How far right of its start it goes.</param>
        public record Note(float Start, float End, float Left, float Right);

        public override NotesMoved? Move(DrawableRuleset ruleset, IBeatmap beatmap, double from, double to, double missed, OtherWay? other = null)
        {
            // Bananas are anywhere, and missing them costs nothing.
            var objects = beatmap.HitObjects.OfType<CatchHitObject>().Where(o => o is not BananaShower).OrderBy(o => o.StartTime).ToArray();
            var again = objects.Where(o => o.StartTime >= from && o.StartTime <= to).ToArray();

            if (again.Length == 0)
                return null;

            var next = objects.FirstOrDefault(o => o.StartTime > to && SamePart(beatmap, o.StartTime, to));

            // With the ones next to them, as the way to the first and from the last is another one too.
            var near = new[] { objects.LastOrDefault(o => o.StartTime < again[0].StartTime) }.Concat(again).Append(objects.FirstOrDefault(o => o.StartTime > again[^1].StartTime)).OfType<CatchHitObject>().ToArray();
            var before = near.Select(o => (place: placeOf(o), mirrored: mirrored.Contains(o))).ToArray();

            var inMap = again.Select(asInTheMap).ToArray();
            var nearby = objects.TakeWhile(o => o.StartTime < again[0].StartTime).Where(o => SamePart(beatmap, o.StartTime, to)).TakeLast(NEARBY).ToArray();
            int last = LastOfLeadIn(again, missed);
            float width = Catcher.CalculateCatchWidth(beatmap.Difficulty);
            float? lengthInMap = null;

            // How far apart they are goes for the way into the missed one too.
            if (other != null && last >= 0 && last + 1 < again.Length && again[last + 1].StartTime <= missed + 1)
            {
                var known = waysOf(nearby.Select(asInTheMap).Concat(inMap[..(last + 2)]).ToArray(), nearby.Concat(again[..(last + 2)]).Select(o => o.StartTime).ToArray());

                // Any further takes a hyperdash, which is another thing to do. If it takes one in the map it stays as it is.
                float longest = (float)(Catcher.BASE_DASH_SPEED * (again[last + 1].StartTime - again[last].GetEndTime() - 1000 / 60.0 / 4));

                if (known[^1].length <= longest && OtherLength(known[^1], known, width / 4, other.Longer, null, longest, random) is float length)
                {
                    lengthInMap = known[^1].length;
                    float way = inMap[last + 1].Start - inMap[last].End;
                    float by = way - length * (Math.Abs(way) > 0.5f ? Math.Sign(way) : random.Next(2) == 0 ? 1 : -1);
                    inMap = inMap.Select((n, i) => i <= last ? n with { Start = n.Start + by, End = n.End + by } : n).ToArray();
                }
            }

            if (last > 0)
                inMap = OtherLeadIn(inMap, again.Select(o => o.StartTime).ToArray(), last, waysOf(nearby.Select(asInTheMap).ToArray(), nearby.Select(o => o.StartTime).ToArray()), random);

            var places = Find(inMap, again.Select(o => o.EffectiveX).ToArray(), next == null ? null : (asInTheMap(next), next.EffectiveX), width, random);

            for (int i = 0; i < again.Length; i++)
                move(again[i], places[i].start, places[i].mirrored);

            // What needs a hyperdash is something else now.
            CatchBeatmapProcessor.InitialiseHyperDash(beatmap);

            double? sameFrom = last > 0 ? again[last].StartTime : null;
            string? wayNow = null;

            // The edge of the playfield can have been in the way.
            if (lengthInMap is float was && Math.Abs(placeOf(again[last + 1]).Item1.X - placeOf(again[last]).Item2.X) is var isNow && Math.Abs(isNow - was) >= width / 8)
                wayNow = FormattableString.Invariant($"{isNow:0}/{was:0}");

            return new NotesMoved(again[0], Way: new MovedWay(near.Select((o, i) =>
            {
                bool turned = before[i].mirrored != mirrored.Contains(o);
                return new MovedWay.Note(o, before[i].place, placeOf(o), v => turned ? new Vector2(-v.X, v.Y) : v);
            }).ToArray(), sameFrom), SameFrom: sameFrom, Other: wayNow);

            static (Vector2, Vector2) placeOf(CatchHitObject note)
                => (new Vector2(note.EffectiveX, 0), new Vector2(note.NestedHitObjects.OfType<CatchHitObject>().LastOrDefault()?.EffectiveX ?? note.EffectiveX, 0));
        }

        /// <summary>
        /// Makes another pattern of the fruits that lead up to one: other distances, as fast all in all, and as many turns at other places.
        /// </summary>
        /// <param name="notes">The fruits and juice streams, as the map has them.</param>
        /// <param name="times">When each of them starts.</param>
        /// <param name="last">The last one of the lead-in. It and what comes after it are as they were to each other.</param>
        /// <param name="nearby">How far apart the ones before them are in the map, and how much time there is for it.</param>
        /// <param name="random">What makes the pattern.</param>
        public static Note[] OtherLeadIn(IReadOnlyList<Note> notes, IReadOnlyList<double> times, int last, IReadOnlyList<(float length, double time)> nearby, Random random)
        {
            var result = notes.ToArray();
            float[] lengths = OtherLengths(waysOf(notes.Take(last + 1).ToArray(), times), nearby, random);

            float way(int note) => notes[note].Start - notes[note - 1].End;

            // Whether it turns around after each of them.
            bool[] turned = Enumerable.Range(1, last).Select(i => i + 1 < notes.Count && way(i) * way(i + 1) < 0).ToArray();
            random.Shuffle(turned);

            int side = last + 1 < notes.Count && way(last + 1) != 0 ? Math.Sign(way(last + 1)) : random.Next(2) == 0 ? 1 : -1;

            for (int i = last; i > 0; i--)
            {
                if (turned[i - 1])
                    side = -side;

                float end = result[i].Start - side * lengths[i - 1];
                result[i - 1] = notes[i - 1] with { Start = end - (notes[i - 1].End - notes[i - 1].Start), End = end };
            }

            return result;
        }

        private static (float length, double time)[] waysOf(IReadOnlyList<Note> notes, IReadOnlyList<double> times)
            => Enumerable.Range(1, Math.Max(0, notes.Count - 1)).Select(i => (Math.Abs(notes[i].Start - notes[i - 1].End), times[i] - times[i - 1])).ToArray();

        /// <summary>
        /// Finds other places for fruits that follow each other.
        /// </summary>
        /// <param name="notes">The fruits and juice streams, as the map has them.</param>
        /// <param name="last">Where they are now.</param>
        /// <param name="next">The one that comes after them and stays where it is: where the map has it, and where it is now.</param>
        /// <param name="width">How wide the catcher is.</param>
        /// <param name="random">What picks the places.</param>
        /// <returns>Where each one starts, and whether it's mirrored.</returns>
        public static (float start, bool mirrored)[] Find(IReadOnlyList<Note> notes, IReadOnlyList<float> last, (Note note, float start)? next, float width, Random random)
        {
            (float start, bool mirrored)[]? best = null;
            double least = double.PositiveInfinity;

            for (int i = 0; i < attempts; i++)
            {
                var places = new (float start, bool mirrored)[notes.Count];
                double cost = 0;

                // Where the fruit being placed ends, and which way round the jump out of it goes.
                bool other = random.Next(2) == 0;
                float end;

                if (next is var (after, start))
                {
                    float way = after.Start - notes[^1].End;

                    // After a big jump there's often no room on the other side, and then the one that was missed would be in the same place every time. So that jump, the only one, can be up to
                    // half as far again or half as far.
                    if (random.Next(2) == 0)
                    {
                        float changed = Math.Min(width, Math.Abs(way) / 2) * (0.5f + 0.5f * (float)random.NextDouble());
                        way += random.Next(2) == 0 ? changed : -changed;

                        // Only if it's worth it.
                        cost += changed / width / 2;
                    }

                    if (outside(start - turned(way, other)) > outside(start - turned(way, !other)))
                        other = !other;

                    end = keptIn(start - turned(way, other));
                }
                else
                    end = (float)random.NextDouble() * CatchPlayfield.WIDTH;

                for (int n = notes.Count - 1; n >= 0; n--)
                {
                    var note = notes[n];
                    float? way = n > 0 ? note.Start - notes[n - 1].End : null;

                    // How far out of the playfield it goes, or the one before it.
                    float outsideIf(bool m)
                    {
                        float at = end - turned(note.End - note.Start, m);
                        return Math.Max(Math.Max(outside(at - (m ? note.Right : note.Left)), outside(at + (m ? note.Left : note.Right))), way is float w ? outside(at - turned(w, m)) : 0);
                    }

                    if (random.Next(2) == 0)
                        other = !other;

                    if (outsideIf(other) > outsideIf(!other))
                        other = !other;

                    cost += outsideIf(other) / width;

                    // What doesn't fit either way is moved until it does, or as far as it goes for a juice stream as wide as that.
                    float left = other ? note.Right : note.Left, right = other ? note.Left : note.Right;
                    float at = Math.Max(left, Math.Min(CatchPlayfield.WIDTH - right, end - turned(note.End - note.Start, other)));

                    places[n] = (at, other);
                    cost += Math.Max(0, 1 - Math.Abs(at - last[n]) / width);

                    if (way is float into)
                        end = keptIn(at - turned(into, other));
                }

                // As many times as the map turns around.
                cost += Math.Abs(turns(notes.Select(n => (n.Start, n.End)), next?.note.Start)
                                 - turns(notes.Select((n, j) => (places[j].start, places[j].start + turned(n.End - n.Start, places[j].mirrored))), next?.start)) / 2.0;

                if (cost < least)
                    (least, best) = (cost, places);
            }

            return best!;

            static float turned(float way, bool mirrored) => mirrored ? -way : way;
            static float keptIn(float x) => Math.Clamp(x, 0, CatchPlayfield.WIDTH);
            static float outside(float x) => Math.Abs(x - keptIn(x)) is var by and > 0.01f ? by : 0;
        }

        private static int turns(IEnumerable<(float start, float end)> notes, float? next)
        {
            int count = 0, direction = 0;
            float? at = null;

            foreach (float x in notes.SelectMany(n => new[] { n.start, n.end }).Concat(next is float last ? new[] { last } : Array.Empty<float>()))
            {
                int way = at is float before && Math.Abs(x - before) > 0.5f ? Math.Sign(x - before) : 0;

                if (way != 0)
                {
                    if (direction == -way)
                        count++;

                    direction = way;
                }

                at = x;
            }

            return count;
        }

        private void move(CatchHitObject note, float start, bool mirror)
        {
            var (original, nestedInMap, points) = inTheMap[note];

            if (mirror)
                mirrored.Add(note);
            else
                mirrored.Remove(note);

            float now(float x) => start + (x - original.Start) * (mirror ? -1 : 1);

            if (note is JuiceStream stream)
            {
                stream.Path = new SliderPath(points.Select(p => new PathControlPoint(new Vector2(mirror ? -p.Position.X : p.Position.X, p.Position.Y), p.Type)).ToArray(), stream.Path.ExpectedDistance.Value ?? stream.Path.Distance);

                for (int i = 0; i < nestedInMap.Length; i++)
                    put((CatchHitObject)stream.NestedHitObjects[i], now(nestedInMap[i]));
            }

            put(note, start);
        }

        private static void put(CatchHitObject note, float x)
        {
            note.XOffset = 0;
            note.OriginalX = x;
        }

        private Note asInTheMap(CatchHitObject note)
        {
            if (inTheMap.TryGetValue(note, out var known))
                return known.note;

            float start = note.EffectiveX;
            float[] nested = note.NestedHitObjects.OfType<CatchHitObject>().Select(n => n.EffectiveX).ToArray();
            var points = (note as JuiceStream)?.Path.ControlPoints.Select(p => new PathControlPoint(p.Position, p.Type)).ToArray() ?? Array.Empty<PathControlPoint>();

            var original = new Note(start, nested.Length > 0 ? nested[^1] : start, start - nested.Append(start).Min(), nested.Append(start).Max() - start);
            inTheMap[note] = (original, nested, points);
            return original;
        }
    }
}
