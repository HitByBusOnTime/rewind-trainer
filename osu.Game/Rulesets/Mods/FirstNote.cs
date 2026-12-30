// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Tells when a miss says nothing about how fast the player is, because it was the first note after a rewind. Dropped into the middle of a map, anybody can miss that one.
    /// It's still gone back for, but nothing gets slower.
    /// </summary>
    /// <remarks>
    /// In the record of the user who this was made for, playing slower didn't make it happen less: at spots that were repeated they missed it
    /// after 8.6% of the rewinds at 40 to 60% speed, and 3.9% at 80 to 100%.
    /// </remarks>
    public class FirstNote
    {
        /// <summary>
        /// When the notes start, in order, with those hit together as one.
        /// </summary>
        private readonly double[] starts;

        private readonly double[] ends;
        private readonly int mostInARow;

        /// <summary>
        /// The first note after the last rewind, if there was one.
        /// </summary>
        private int? first;

        /// <summary>
        /// The last note missed that did count.
        /// </summary>
        private int? practised;

        private int inARow;

        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="mostInARow">After how many times in a row it isn't down to the rewind any more.</param>
        public FirstNote(IEnumerable<HitObject> objects, int mostInARow)
        {
            this.mostInARow = mostInARow;

            var notes = objects.GroupBy(o => o.StartTime).OrderBy(g => g.Key).ToArray();
            starts = notes.Select(g => g.Key).ToArray();
            ends = notes.Select(g => g.Max(o => o.GetEndTime())).ToArray();
        }

        /// <summary>
        /// Call when the map goes back, with where it goes on from.
        /// </summary>
        public void Landed(double time)
        {
            int index = Array.FindIndex(starts, s => s >= time);
            first = index < 0 ? null : index;
        }

        /// <summary>
        /// Call after a pass without a miss.
        /// </summary>
        public void Passed() => inARow = 0;

        /// <summary>
        /// Call for each miss that's gone back for.
        /// </summary>
        /// <param name="time">The time of what was missed, or of a press that wasn't for any note.</param>
        /// <returns>Whether it was only the first note after a rewind, so it doesn't count.</returns>
        public bool Missed(double time)
        {
            int note = noteAt(time);

            // Without any notes before it, like at the start of the map, it's the one being practised.
            if (note > first || first == null || first == practised)
            {
                practised = note;
                inARow = 0;
                return false;
            }

            // Over and over, the rewind isn't why. The player would never get away from a start which is too fast for them otherwise.
            return ++inARow < mostInARow;
        }

        /// <summary>
        /// Whether something is only the first note after a rewind, and not the one being practised.
        /// </summary>
        /// <param name="time">Its time.</param>
        public bool IsOnlyFirst(double time) => first is int note && note != practised && noteAt(time) <= note;

        /// <summary>
        /// When the note that something belongs to starts, like the slider of a tick.
        /// </summary>
        public double StartOf(double time) => starts.Length == 0 ? time : starts[noteAt(time)];

        private int noteAt(double time)
        {
            int note = Math.Max(0, Array.FindLastIndex(starts, s => s <= time + 1));

            // A press that wasn't for any note is nearest to the one it was meant for.
            if (note + 1 < starts.Length && time > ends[note] + 1 && starts[note + 1] - time < time - starts[note])
                note++;

            return note;
        }
    }
}
