// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Osu.Utils;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Osu.Mods
{
    /// <summary>
    /// The circles and sliders that are played again are somewhere else, the jump to the missed one as long and its turn as sharp as before, and after another pattern (<see cref="RewindLayout"/>).
    /// </summary>
    public class OsuModRewindRandom : ModRewindRandom
    {
        private readonly Random random = new Random();

        /// <summary>
        /// Notes that were moved, as the map has them: every layout is made from that, so nothing gets off bit by bit.
        /// </summary>
        private readonly Dictionary<OsuHitObject, (RewindLayout.Note note, PathControlPoint[] points, double length)> inTheMap = new Dictionary<OsuHitObject, (RewindLayout.Note note, PathControlPoint[] points, double length)>();

        /// <summary>
        /// How each of those is turned now from how the map has it.
        /// </summary>
        private readonly Dictionary<OsuHitObject, RewindLayout.Turn> turns = new Dictionary<OsuHitObject, RewindLayout.Turn>();

        /// <summary>
        /// How many other lead-ins are tried, when there's no room for one. If none fits they only go another way.
        /// </summary>
        private const int lead_ins = 4;

        public override NotesMoved? Move(DrawableRuleset ruleset, IBeatmap beatmap, double from, double to, double missed, OtherWay? other = null)
        {
            var objects = beatmap.HitObjects.OfType<OsuHitObject>().OrderBy(o => o.StartTime).ToArray();
            var again = Enumerable.Range(0, objects.Length).Where(i => objects[i].StartTime >= from && objects[i].StartTime <= to).ToArray();

            if (again.Length == 0)
                return null;

            bool moved = false;
            double? sameFrom = null;
            string? wayNow = null;

            // With the ones next to them, as the way to the first and from the last is another one too.
            var near = objects[Math.Max(0, again[0] - 1)..Math.Min(objects.Length, again[^1] + 2)];
            var before = near.Select(n => (place: placeOf(n), turn: turnOf(n))).ToArray();

            for (int start = again[0]; start <= again[^1];)
            {
                // Spinners are in the middle, and nothing leads to them or on from them.
                if (objects[start] is Spinner)
                {
                    start++;
                    continue;
                }

                int end = start;

                while (end < again[^1] && follows(end + 1))
                    end++;

                int first = start;

                while (first > 0 && start - first < NEARBY && follows(first))
                    first--;

                moved |= move(objects[start..(end + 1)], objects[first..start], objects.Skip(end + 1).TakeWhile((_, i) => follows(end + 1 + i)).TakeWhile(o => o.StartTime - objects[end].StartTime <= o.TimePreempt), missed,
                    other, ref sameFrom, ref wayNow);
                start = end + 1;
            }

            return moved
                ? new NotesMoved(objects[again[0]], Way: new MovedWay(near.Select((n, i) =>
                {
                    var (was, now) = (before[i].turn, turnOf(n));
                    return new MovedWay.Note(n, before[i].place, placeOf(n), v => now.Apply(was.Undo(v)));
                }).ToArray(), sameFrom), SameFrom: sameFrom, Other: wayNow)
                : null;

            (Vector2, Vector2) placeOf(OsuHitObject note) => (note.StackedPosition, note.StackedEndPosition);

            RewindLayout.Turn turnOf(OsuHitObject note) => turns.GetValueOrDefault(note);

            bool follows(int index) => index < objects.Length && objects[index] is not Spinner && SamePart(beatmap, objects[index].StartTime, objects[index - 1].StartTime);
        }

        private bool move(OsuHitObject[] notes, OsuHitObject[] before, IEnumerable<OsuHitObject> next, double missed, OtherWay? other, ref double? sameFrom, ref string? wayNow)
        {
            var inMap = notes.Select(asInTheMap).ToArray();
            var nearby = before.Select(asInTheMap).ToArray();
            var now = notes.Select(n => n.Position).ToArray();
            var after = next.Select(n => (asInTheMap(n), n.Position)).ToArray();
            float radius = (float)notes[0].Radius;

            int last = LastOfLeadIn(notes, missed);
            RewindLayout.Place[]? places = null;

            if (other != null && last >= 0 && last + 1 < notes.Length && notes[last + 1].StartTime <= missed + 1)
            {
                var ways = nearby.Concat(inMap[..(last + 2)]).ToArray();
                var known = Enumerable.Range(1, ways.Length - 1).Select(i => ((ways[i].Start - ways[i - 1].End).Length, ways[i].StartTime - ways[i - 1].StartTime)).ToArray();

                if (OtherLength(known[^1], known, radius / 2, other.Longer, other.OffBy * radius, float.PositiveInfinity, random) is float length)
                {
                    for (int i = 0; i < lead_ins && places == null; i++)
                        places = find(RewindLayout.WithJump(RewindLayout.OtherLeadIn(inMap, last, nearby, radius, random), last, length, random));

                    if (places != null)
                        wayNow = FormattableString.Invariant($"{length:0}/{known[^1].Item1:0}");
                }
            }

            for (int i = 0; i < lead_ins && last > 0 && places == null; i++)
                places = find(RewindLayout.OtherLeadIn(inMap, last, nearby, radius, random));

            if (places != null)
                sameFrom = last > 0 ? notes[last].StartTime : null;
            else
                places = find(inMap);

            if (places == null)
                return false;

            RewindLayout.Place[]? find(RewindLayout.Note[] pattern) => RewindLayout.Find(pattern, now, after, OsuPlayfield.BASE_SIZE, radius, notes[0].TimePreempt, random);

            for (int i = 0; i < notes.Length; i++)
            {
                var (_, points, length) = inTheMap[notes[i]];
                var turn = places[i].Turn;

                if (notes[i] is Slider slider)
                    slider.Path = new SliderPath(points.Select(p => new PathControlPoint(turn.Apply(p.Position), p.Type)).ToArray(), length);

                notes[i].Position = places[i].Start;
                turns[notes[i]] = turn;
            }

            return true;
        }

        private RewindLayout.Note asInTheMap(OsuHitObject note)
        {
            if (inTheMap.TryGetValue(note, out var known))
                return known.note;

            Vector2[] shape = { Vector2.Zero };
            PathControlPoint[] points = Array.Empty<PathControlPoint>();
            double length = 0;

            if (note is Slider slider)
            {
                shape = Enumerable.Range(0, 11).Select(i => slider.Path.PositionAt(i / 10.0)).ToArray();
                points = slider.Path.ControlPoints.Select(p => new PathControlPoint(p.Position, p.Type)).ToArray();
                length = slider.Path.Distance;
            }

            var original = new RewindLayout.Note(note.Position, note.EndPosition, shape, note.StartTime);
            inTheMap[note] = (original, points, length);
            return original;
        }
    }
}
