// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Tells which slips are worth going back for. A slip is something that went wrong without missing a note, like pressing a key too many, or the notes of a chord one after another.
    /// Everyone does that now and then, and playing the notes before it once more doesn't change it. It's worth practising when it happens again:
    /// in the stretch that would be played again, or at the same note the next time it comes.
    /// </summary>
    /// <remarks>
    /// In a player's record of seven mania plays three in four rewinds were for slips, and most spots they went back for had nothing but slips.
    /// </remarks>
    public class Slips
    {
        /// <summary>
        /// When the notes start, in order, with those hit together as one.
        /// </summary>
        private readonly double[] starts;

        /// <summary>
        /// The notes where something went wrong since the last rewind.
        /// </summary>
        private readonly List<int> thisTry = new List<int>();

        /// <summary>
        /// The notes where something went wrong the last time they were played before that.
        /// </summary>
        private readonly List<int> lastTime = new List<int>();

        private double tryStart = double.NegativeInfinity;

        public Slips(IEnumerable<double> starts)
        {
            this.starts = starts.Distinct().Order().ToArray();
        }

        /// <summary>
        /// Call for each slip.
        /// </summary>
        /// <param name="time">The time of the note, or of a press that wasn't for any.</param>
        /// <param name="landing">Where a rewind would go back to.</param>
        /// <returns>Whether to go back for it.</returns>
        public bool IsAgain(double time, double landing)
        {
            int note = noteAt(time);

            // A press that wasn't for any note can be nearer to the next one.
            bool again = thisTry.Any(n => starts[n] >= landing) || lastTime.Any(n => Math.Abs(n - note) <= 1);

            thisTry.Add(note);
            return again;
        }

        /// <summary>
        /// Call for each miss, with the time of what was missed.
        /// </summary>
        public void Missed(double time) => thisTry.Add(noteAt(time));

        /// <summary>
        /// Call when the map goes back, after a miss or for another pass at a spot.
        /// </summary>
        /// <param name="from">How far it had got.</param>
        /// <param name="landing">Where it goes on from.</param>
        public void WentBack(double from, double landing)
        {
            lastTime.RemoveAll(n => starts[n] >= tryStart && starts[n] <= from);
            lastTime.AddRange(thisTry);
            thisTry.Clear();
            tryStart = landing;
        }

        /// <summary>
        /// The note at a time, or the last one before it.
        /// </summary>
        private int noteAt(double time)
        {
            int index = Array.BinarySearch(starts, time);
            return Math.Max(0, index < 0 ? ~index - 1 : index);
        }
    }
}
