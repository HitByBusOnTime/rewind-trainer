// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Objects;
using osuTK;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: where the cursor or the catcher would have been, now that a <see cref="ModRewindRandom"/> took the notes somewhere else. What it did wrong is shown on the notes as they are
    /// now (2026-12-25: "make the mistake visual indicators still visible as normal but to change position and visuals so it makes sense with the new orientation of the circles", "cause its still
    /// the same patern but place elswere").
    /// </summary>
    /// <remarks>
    /// It goes from note to note as before: a click short of a circle is as short of it on the new way there, one past it as far past, and one to the side is on the same side as seen from the
    /// way, or on the other one if the pattern is mirrored.
    /// </remarks>
    public class MovedWay
    {
        /// <summary>
        /// How much of the time at a note, in the song's milliseconds, goes from the way to it over to the way from it. They can be turned differently, and the cursor isn't right in the middle.
        /// </summary>
        private const double over_a_note = 50;

        /// <summary>
        /// A note and where it was and is, in the playfield's units.
        /// </summary>
        /// <param name="HitObject">The note.</param>
        /// <param name="Was">Where it started and ended.</param>
        /// <param name="Is">Where it starts and ends now.</param>
        /// <param name="Turn">How it's turned from how it was: takes a direction along it to the one now.</param>
        public record Note(HitObject HitObject, (Vector2 start, Vector2 end) Was, (Vector2 start, Vector2 end) Is, Func<Vector2, Vector2> Turn);

        /// <summary>
        /// A piece of the way: to a note, or along one.
        /// </summary>
        private readonly record struct Piece(double From, double To, Func<Vector2, Vector2> Now);

        private readonly IReadOnlyList<Note> notes;
        private readonly List<Piece> pieces = new List<Piece>();

        /// <param name="notes">All notes that moved and those between them, in order, with the one before them and the one after them if there are any.</param>
        /// <param name="sameFrom">From which note on it's still the same pattern, if what leads up to that is another one: nobody moved like that through it, so it's all as seen from that note.</param>
        public MovedWay(IReadOnlyList<Note> notes, double? sameFrom = null)
        {
            this.notes = notes;

            int first = 0;

            while (first < notes.Count - 1 && notes[first].HitObject.StartTime < sameFrom - 1)
                first++;

            for (int i = first; i < notes.Count; i++)
            {
                int note = i;
                double start = notes[i].HitObject.StartTime, end = notes[i].HitObject.GetEndTime();

                if (i == first)
                    pieces.Add(new Piece(double.NegativeInfinity, end, at => along(note, at)));
                else
                {
                    pieces.Add(new Piece(notes[i - 1].HitObject.GetEndTime(), start, at => into(note, at)));

                    if (end > start + 1)
                        pieces.Add(new Piece(start, end, at => along(note, at)));
                }
            }

            if (notes.Count > 0)
                pieces.Add(new Piece(notes[^1].HitObject.GetEndTime(), double.PositiveInfinity, at => along(notes.Count - 1, at)));
        }

        /// <summary>
        /// Where something next to a note is now.
        /// </summary>
        /// <param name="note">The note. For a slider's first circle it's about the way to it, for the slider itself or anything else on it about the slider.</param>
        /// <param name="at">Where it was, in the playfield's units.</param>
        public Vector2 Near(HitObject note, Vector2 at)
        {
            int index = indexOf(note);

            if (index < 0)
                return at;

            var whole = notes[index].HitObject;
            bool onIt = whole.GetEndTime() > whole.StartTime + 1 && (note == whole || note.StartTime > whole.StartTime + 1);
            return onIt ? along(index, at) : into(index, at);
        }

        /// <summary>
        /// Where the cursor would have been at a time.
        /// </summary>
        /// <param name="time">When, in the song's time.</param>
        /// <param name="at">Where it was, in the playfield's units.</param>
        /// <param name="click">The click it leads up to, if there's one: what note it was for and when. It ends where that's shown (<see cref="Near"/>).</param>
        public Vector2 At(double time, Vector2 at, (HitObject note, double time)? click = null)
        {
            int index = pieces.FindIndex(p => time <= p.To);

            if (index < 0)
                return at;

            Vector2 now = pieces[index].Now(at);

            foreach (int other in new[] { index - 1, index + 1 })
            {
                if (other < 0 || other >= pieces.Count)
                    continue;

                double half = Math.Min(over_a_note / 2, Math.Min(pieces[index].To - pieces[index].From, pieces[other].To - pieces[other].From) / 3);
                double away = other < index ? time - pieces[index].From : pieces[index].To - time;

                // Half of each right at the note.
                if (away < half)
                    now = Vector2.Lerp(now, pieces[other].Now(at), (float)(0.5 - 0.5 * away / half));
            }

            // It can come so early that the note before isn't over, and so late that it's nearer to the next one.
            if (click is var (note, clicked))
                now = Vector2.Lerp(Near(note, at), now, (float)Math.Clamp((clicked - time) / over_a_note, 0, 1));

            return now;
        }

        private int indexOf(HitObject note)
        {
            for (int i = 0; i < notes.Count; i++)
            {
                if (notes[i].HitObject == note || notes[i].HitObject.NestedHitObjects.Contains(note))
                    return i;
            }

            return -1;
        }

        private Vector2 along(int index, Vector2 at) => notes[index].Is.start + notes[index].Turn(at - notes[index].Was.start);

        /// <summary>
        /// The way to a note, from the end of the one before it: turned as that way is turned, and as much longer or shorter as it is. Most often that's not at all, only the way to the first note
        /// that moved can be another one.
        /// </summary>
        private Vector2 into(int index, Vector2 at)
        {
            var note = notes[index];

            if (index == 0)
                return along(index, at);

            Vector2 was = note.Was.start - notes[index - 1].Was.end;
            Vector2 now = note.Is.start - notes[index - 1].Is.end;

            // There's no way to speak of between notes on top of each other.
            if (was.Length < 1 || now.Length < 1)
                return along(index, at);

            Vector2 before = Vector2.Normalize(was), after = Vector2.Normalize(now);
            Vector2 off = at - note.Was.start;

            // A turn that isn't one in a mirror takes a right angle to a right angle the same way round.
            Vector2 x = note.Turn(Vector2.UnitX), y = note.Turn(Vector2.UnitY);
            float side = x.X * y.Y - x.Y * y.X < 0 ? -1 : 1;

            float forward = Vector2.Dot(off, before);
            float toTheSide = Vector2.Dot(off, before.PerpendicularLeft) * side;

            // From 1 at the note before to 0 at this one.
            float left = Math.Clamp(-forward / was.Length, 0, 1);

            return note.Is.start + after * (forward + left * (was.Length - now.Length)) + after.PerpendicularLeft * toTheSide;
        }
    }
}
