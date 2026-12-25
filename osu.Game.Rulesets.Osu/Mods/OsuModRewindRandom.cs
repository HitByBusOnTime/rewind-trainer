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
    /// The circles and sliders that are played again are somewhere else, with jumps as long and turns as sharp as before (<see cref="RewindLayout"/>).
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

        public override NotesMoved? Move(DrawableRuleset ruleset, IBeatmap beatmap, double from, double to)
        {
            var objects = beatmap.HitObjects.OfType<OsuHitObject>().OrderBy(o => o.StartTime).ToArray();
            var again = Enumerable.Range(0, objects.Length).Where(i => objects[i].StartTime >= from && objects[i].StartTime <= to).ToArray();

            if (again.Length == 0)
                return null;

            bool moved = false;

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

                moved |= move(objects[start..(end + 1)], objects.Skip(end + 1).TakeWhile((_, i) => follows(end + 1 + i)).TakeWhile(o => o.StartTime - objects[end].StartTime <= o.TimePreempt));
                start = end + 1;
            }

            return moved
                ? new NotesMoved(objects[again[0]], Way: new MovedWay(near.Select((n, i) =>
                {
                    var (was, now) = (before[i].turn, turnOf(n));
                    return new MovedWay.Note(n, before[i].place, placeOf(n), v => now.Apply(was.Undo(v)));
                }).ToArray()))
                : null;

            (Vector2, Vector2) placeOf(OsuHitObject note) => (note.StackedPosition, note.StackedEndPosition);

            RewindLayout.Turn turnOf(OsuHitObject note) => turns.GetValueOrDefault(note);

            bool follows(int index) => index < objects.Length && objects[index] is not Spinner && SamePart(beatmap, objects[index].StartTime, objects[index - 1].StartTime);
        }

        private bool move(OsuHitObject[] notes, IEnumerable<OsuHitObject> next)
        {
            var places = RewindLayout.Find(notes.Select(asInTheMap).ToArray(), notes.Select(n => n.Position).ToArray(), next.Select(n => (asInTheMap(n), n.Position)).ToArray(),
                OsuPlayfield.BASE_SIZE, (float)notes[0].Radius, notes[0].TimePreempt, random);

            if (places == null)
                return false;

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
