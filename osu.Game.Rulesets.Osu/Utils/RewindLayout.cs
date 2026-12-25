// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Mods;
using osuTK;

namespace osu.Game.Rulesets.Osu.Utils
{
    /// <summary>
    /// Rewind Trainer: finds other places for a few notes that are as hard to play as where the map has them. Every jump is as long as it was and every turn as sharp, only it goes another way,
    /// and a pattern that keeps turning one way (a square, a star, a curved stream) stays that pattern. The jump to the note after them, which doesn't move, is as long as it was too.
    /// </summary>
    /// <remarks>
    /// It's built from that note backwards, which is the only place it's tied to. Where the playfield is in the way, a turn is made sharper or wider by as little as is needed.
    /// </remarks>
    public static class RewindLayout
    {
        /// <summary>
        /// How many layouts are looked at for the best one. Most often one of the first is as good as it gets.
        /// </summary>
        private const int attempts = 50;

        /// <summary>
        /// How finely directions are looked through where the playfield is in the way.
        /// </summary>
        private const int directions = 48;

        /// <summary>
        /// A note as the map has it.
        /// </summary>
        /// <param name="Start">Where it starts.</param>
        /// <param name="End">Where it ends: the same for a circle.</param>
        /// <param name="Shape">Points all along it, from its start.</param>
        /// <param name="StartTime">When it starts.</param>
        public record Note(Vector2 Start, Vector2 End, Vector2[] Shape, double StartTime)
        {
            /// <summary>
            /// Where the map has it, if <see cref="Start"/> is in another pattern (<see cref="OtherLeadIn"/>).
            /// </summary>
            public Vector2 InMap { get; init; } = Start;
        }

        /// <summary>
        /// Where a note is put.
        /// </summary>
        /// <param name="Start">Where it starts.</param>
        /// <param name="Turn">How it's turned from how the map has it, and with it the jump to it.</param>
        public readonly record struct Place(Vector2 Start, Turn Turn);

        /// <summary>
        /// Turned around by an angle, after being mirrored or not.
        /// </summary>
        public readonly record struct Turn(float Angle, bool Mirrored)
        {
            public Vector2 Apply(Vector2 v)
            {
                var (sin, cos) = MathF.SinCos(Angle);
                float y = Mirrored ? -v.Y : v.Y;
                return new Vector2(v.X * cos - y * sin, v.X * sin + y * cos);
            }

            public Vector2 Undo(Vector2 v)
            {
                var (sin, cos) = MathF.SinCos(-Angle);
                Vector2 turned = new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
                return Mirrored ? new Vector2(turned.X, -turned.Y) : turned;
            }

            /// <summary>
            /// This, seen in a mirror that lies in a direction.
            /// </summary>
            public Turn MirroredAlong(float direction) => new Turn(2 * direction - Angle, !Mirrored);

            public Turn Further(float angle) => this with { Angle = Angle + angle };
        }

        /// <summary>
        /// Makes another pattern of the notes that lead up to one: other jumps, as fast all in all, and other turns between them. It isn't in the playfield yet, <see cref="Find"/> takes it there.
        /// </summary>
        /// <param name="notes">The notes, as the map has them.</param>
        /// <param name="last">The last note of the lead-in. It and what comes after it are as they were to each other, only the way into it is another one.</param>
        /// <param name="before">Notes the map has before them, which say how it goes there.</param>
        /// <param name="radius">The radius of the circles.</param>
        /// <param name="random">What makes the pattern.</param>
        public static Note[] OtherLeadIn(IReadOnlyList<Note> notes, int last, IReadOnlyList<Note> before, float radius, Random random)
        {
            var result = notes.ToArray();

            if (last < 1)
                return result;

            var known = before.Concat(notes.Take(last + 1)).ToArray();
            float[] lengths = ModRewindRandom.OtherLengths(waysOf(notes.Take(last + 1).ToArray()), waysOf(before), random);
            float[] turns = turnsOf(known).ToArray();

            // Round and round, back and forth, or anything.
            int style = random.Next(3);
            int side = random.Next(2) == 0 ? 1 : -1;
            bool regular = style < 2;
            float? usual = null;

            Vector2 onward = last + 1 < notes.Count ? notes[last + 1].Start - notes[last].End : Vector2.Zero;

            for (int i = last; i > 0; i--)
            {
                float length = lengths[i - 1];
                float direction = directionOf(onward) ?? (float)(random.NextDouble() * 2 * Math.PI);

                // Where circles touch it's a stream, which only bends a little. In between jumps any turn can be done, but one the map has nearby is what it's about.
                bool jumps = length > 2 * radius && onward.Length > 2 * radius;
                float turn = regular && usual is float known_turn ? known_turn
                    : jumps && (turns.Length == 0 || random.Next(2) == 0) ? (float)(random.NextDouble() * Math.PI)
                    : (turns.Length > 0 ? turns[random.Next(turns.Length)] : 0) + (float)(random.NextDouble() - 0.5) * MathF.PI / 3;

                usual ??= turn;

                Vector2 into = length * directed(direction - side * turn);
                Vector2 along = notes[i - 1].End - notes[i - 1].Start;

                Vector2 end = result[i].Start - into;
                result[i - 1] = notes[i - 1] with { Start = end - along, End = end };

                side = style == 0 ? side : style == 1 ? -side : random.Next(2) == 0 ? 1 : -1;
                onward = into;
            }

            return result;

            static Vector2 directed(float angle) => new Vector2(MathF.Cos(angle), MathF.Sin(angle));

            static (float, double)[] waysOf(IReadOnlyList<Note> of)
                => Enumerable.Range(1, Math.Max(0, of.Count - 1)).Select(i => ((of[i].Start - of[i - 1].End).Length, of[i].StartTime - of[i - 1].StartTime)).ToArray();

            static IEnumerable<float> turnsOf(IReadOnlyList<Note> of)
            {
                for (int i = 1; i + 1 < of.Count; i++)
                {
                    if (directionOf(of[i].Start - of[i - 1].End) is float to && directionOf(of[i + 1].Start - of[i].End) is float from)
                        yield return MathF.Abs(MathF.IEEERemainder(from - to, 2 * MathF.PI));
                }
            }
        }

        /// <summary>
        /// Makes the jump to one note longer or shorter. Everything before it is as it was to each other, and so is everything from it on.
        /// </summary>
        /// <param name="notes">The notes.</param>
        /// <param name="last">The last one before the jump.</param>
        /// <param name="length">How long the jump is to be.</param>
        /// <param name="random">What picks where it goes, if it didn't go anywhere.</param>
        public static Note[] WithJump(IReadOnlyList<Note> notes, int last, float length, Random random)
        {
            Vector2 jump = notes[last + 1].Start - notes[last].End;
            float direction = directionOf(jump) ?? (float)(random.NextDouble() * 2 * Math.PI);
            Vector2 by = jump - length * new Vector2(MathF.Cos(direction), MathF.Sin(direction));

            return notes.Select((n, i) => i <= last ? n with { Start = n.Start + by, End = n.End + by } : n).ToArray();
        }

        /// <summary>
        /// Finds new places for notes that follow each other.
        /// </summary>
        /// <param name="notes">The notes, as the map has them.</param>
        /// <param name="last">Where they start now, which is where they shouldn't be again.</param>
        /// <param name="after">The notes that come next and stay where they are: where the map has them, and where they are now. None if the notes don't lead to another one, as before a spinner.</param>
        /// <param name="field">The size of the playfield.</param>
        /// <param name="radius">The radius of the circles.</param>
        /// <param name="shownFor">How long a note is on the screen before it starts.</param>
        /// <param name="random">What picks the layouts.</param>
        /// <returns>A place for each of the notes, or null if there's no other way to put them.</returns>
        public static Place[]? Find(IReadOnlyList<Note> notes, IReadOnlyList<Vector2> last, IReadOnlyList<(Note note, Vector2 start)> after, Vector2 field, float radius, double shownFor, Random random)
        {
            Place[]? best = null;
            double least = double.PositiveInfinity;

            // Where the way into a note, or a slider, turns to the next one: the same way as at the note after it, or not.
            int[] sides = notes.Select((n, i) => i + 1 < notes.Count || after.Count > 0
                ? Math.Sign(cross(directionInto(notes, i), (i + 1 < notes.Count ? notes[i + 1] : after[0].note).Start - n.End))
                : 0).ToArray();

            for (int i = 0; i < attempts && least > 0.05; i++)
            {
                if (tryFind(notes, sides, after, field, random) is not var (places, bent))
                    continue;

                double cost = bent + samePlaces(places, last, radius) + covered(notes, places, after, radius, shownFor);

                if (cost < least)
                    (least, best) = (cost, places);
            }

            return best;
        }

        /// <summary>
        /// One layout, and by how much its turns had to be other ones, a right angle counting as one. Null if it got to a place there's no way on from.
        /// </summary>
        private static (Place[] places, double bent)? tryFind(IReadOnlyList<Note> notes, int[] sides, IReadOnlyList<(Note note, Vector2 start)> after, Vector2 field, Random random)
        {
            var places = new Place[notes.Count];
            double bent = 0;

            int at = notes.Count - 1;

            // Where the note being placed ends, how the jump out of it is turned, and where that goes.
            Vector2 end;
            Turn turn = new Turn((float)(random.NextDouble() * 2 * Math.PI), random.Next(2) == 0);
            float direction = (float)(random.NextDouble() * 2 * Math.PI);

            if (after.Count > 0)
            {
                Vector2 jump = after[0].note.Start - notes[at].End;
                int tries = 0;

                // Any way it can go from there is as good as another.
                while (!isInside(end = after[0].start - turn.Apply(jump), field, notes[at]))
                {
                    if (++tries > directions)
                        return null;

                    turn = turn.Further(2 * MathF.PI / directions);
                }

                direction = directionOf(turn.Apply(jump)) ?? direction;
            }
            else
                end = new Vector2((float)random.NextDouble() * field.X, (float)random.NextDouble() * field.Y);

            for (; at >= 0; at--)
            {
                Note note = notes[at];
                Vector2? jump = at > 0 ? note.Start - notes[at - 1].End : null;

                // A pattern that goes on turning the same way stays one. Everything else can go either way.
                bool other = at + 1 < notes.Count && sides[at] != sides[at + 1] && random.Next(2) == 0;
                Turn planned = other ? turn.MirroredAlong(direction) : turn;

                bool fits(Turn t)
                {
                    Vector2 start = end - t.Apply(note.End - note.Start);

                    return note.Shape.All(p => isInside(start + t.Apply(p), field, note))
                           && (jump is not Vector2 j || isInside(start - t.Apply(j), field, notes[at - 1]));
                }

                if (!fits(planned))
                {
                    Turn otherWay = planned.MirroredAlong(direction);
                    Turn? found = null;

                    for (int i = 0; i <= directions / 2 && found == null; i++)
                    {
                        float by = i * 2 * MathF.PI / directions * (random.Next(2) == 0 ? 1 : -1);

                        foreach (Turn t in new[] { otherWay.Further(by), planned.Further(by), otherWay.Further(-by), planned.Further(-by) })
                        {
                            if (!fits(t))
                                continue;

                            found = t;
                            bent += Math.Abs(by) / (Math.PI / 2);
                            break;
                        }
                    }

                    if (found == null)
                        return null;

                    planned = found.Value;
                }

                turn = planned;
                places[at] = new Place(end - turn.Apply(note.End - note.Start), turn);

                if (jump is Vector2 into)
                {
                    end = places[at].Start - turn.Apply(into);
                    direction = directionOf(turn.Apply(into)) ?? direction;
                }
            }

            return (places, bent);
        }

        /// <summary>
        /// How many of the notes are where they were, one that's half over its old place counting as a half.
        /// </summary>
        private static double samePlaces(IReadOnlyList<Place> places, IReadOnlyList<Vector2> last, float radius)
            => places.Select((p, i) => Math.Max(0, 1 - Vector2.Distance(p.Start, last[i]) / (2 * radius))).Sum();

        /// <summary>
        /// How many of the notes lie over another one that's there at the same time, more than the map has them: those are harder to read.
        /// </summary>
        private static double covered(IReadOnlyList<Note> notes, IReadOnlyList<Place> places, IReadOnlyList<(Note note, Vector2 start)> after, float radius, double shownFor)
        {
            double sum = 0;
            int count = notes.Count + after.Count;

            for (int i = 0; i < notes.Count; i++)
            {
                for (int j = i + 1; j < count; j++)
                {
                    Note other = j < notes.Count ? notes[j] : after[j - notes.Count].note;
                    Place at = j < notes.Count ? places[j] : new Place(after[j - notes.Count].start, default);

                    if (other.StartTime - notes[i].StartTime > shownFor)
                        break;

                    float before = distance(notes[i], new Place(notes[i].InMap, default), other, new Place(other.InMap, default));
                    float now = distance(notes[i], places[i], other, at);

                    sum += Math.Max(0, Math.Min(before, 2 * radius) - now) / (2 * radius);
                }
            }

            return sum;
        }

        private static float distance(Note a, Place placeOfA, Note b, Place placeOfB)
        {
            float least = float.PositiveInfinity;

            foreach (Vector2 p in a.Shape)
            {
                Vector2 at = placeOfA.Start + placeOfA.Turn.Apply(p) - placeOfB.Start;

                foreach (Vector2 q in b.Shape)
                    least = Math.Min(least, (at - placeOfB.Turn.Apply(q)).LengthSquared);
            }

            return MathF.Sqrt(least);
        }

        /// <summary>
        /// Whether a point of a note is in the playfield, or no further out than the map has that note.
        /// </summary>
        private static bool isInside(Vector2 point, Vector2 field, Note note)
            => outside(point, field) is float by && (by <= 0.01f || by <= note.Shape.Max(p => outside(note.InMap + p, field)) + 0.01f);

        private static float outside(Vector2 point, Vector2 field) => Math.Max(Math.Max(-point.X, point.X - field.X), Math.Max(-point.Y, point.Y - field.Y));

        private static float cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

        private static float? directionOf(Vector2 v) => v.LengthSquared < 1 ? null : MathF.Atan2(v.Y, v.X);

        /// <summary>
        /// Which way the hand goes when it's at the end of a note: along the slider, or on from the jump to it.
        /// </summary>
        private static Vector2 directionInto(IReadOnlyList<Note> notes, int index)
        {
            Vector2 along = notes[index].End - notes[index].Start;

            if (along.LengthSquared >= 1)
                return along;

            return index > 0 ? notes[index].Start - notes[index - 1].End : Vector2.Zero;
        }
    }
}
