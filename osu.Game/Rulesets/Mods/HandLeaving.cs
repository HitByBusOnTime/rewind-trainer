// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using osuTK;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: when the player's hand usually leaves a note for the next one, by the notes they hit in this play.
    /// </summary>
    /// <remarks>
    /// "What causes late hand movement" (2026-12-24): in the player's replays, 7 in 10 of the cursors that came too late had left the circle before too late, and weren't slower on the way.
    /// When they left a circle that was hit in time was about the same share of the time to the next one, however long that was (37% for gaps from 120 to 600 ms, 30% after sliders).
    /// </remarks>
    public class HandLeaving
    {
        /// <summary>
        /// Hits before it's known. Plays differ by 10% of the time to the next note and hits within a play by 21%, so by then a play says more about itself than all the others.
        /// </summary>
        public const int ENOUGH = 10;

        /// <summary>
        /// With more time than this to the next note there's no hurry to leave, in the song's milliseconds.
        /// </summary>
        public const double LONGEST = 900;

        private readonly Usual afterCircles = new Usual();
        private readonly Usual afterSliders = new Usual();

        /// <summary>
        /// A note was hit that the hand had to move to.
        /// </summary>
        /// <param name="slider">Whether it came from a slider.</param>
        /// <param name="share">When it left, as a share of the time from the end of the note before to this one.</param>
        public void Hit(bool slider, double share) => (slider ? afterSliders : afterCircles).Add(share);

        /// <summary>
        /// How much later than usual it left, as a share of the time to the next note. Null if it was no later than hits are too (more than one standard deviation), or if that isn't known yet.
        /// </summary>
        public double? LateBy(bool slider, double share) => (slider ? afterSliders : afterCircles).Above(share);

        /// <summary>
        /// When the cursor was last at a place before it got to another one.
        /// </summary>
        /// <param name="way">Where the cursor was, in order.</param>
        /// <param name="from">The place it left.</param>
        /// <param name="area">How far from that still counts as there.</param>
        /// <param name="to">Where it had to go.</param>
        /// <param name="radius">How big that is.</param>
        /// <param name="since">Anything before this isn't about these two.</param>
        /// <returns>Null if it wasn't there since.</returns>
        public static double? LeftAt(IReadOnlyList<(double time, Vector2 at)> way, Vector2 from, float area, Vector2 to, float radius, double since)
        {
            double? left = null;

            for (int i = firstAfter(way, since); i < way.Count; i++)
            {
                if (Vector2.Distance(way[i].at, to) <= radius)
                    break;

                if (Vector2.Distance(way[i].at, from) <= area)
                    left = way[i].time;
            }

            return left;
        }

        private static int firstAfter(IReadOnlyList<(double time, Vector2 at)> way, double since)
        {
            int i = way.Count;

            while (i > 0 && way[i - 1].time >= since)
                i--;

            return i;
        }

        private class Usual
        {
            private int count;
            private double sum, squares;

            public void Add(double share)
            {
                count++;
                sum += share;
                squares += share * share;
            }

            public double? Above(double share)
            {
                if (count < ENOUGH)
                    return null;

                double average = sum / count;
                double spread = Math.Sqrt(Math.Max(0, squares / count - average * average));
                return share - average > spread ? share - average : null;
            }
        }
    }
}
