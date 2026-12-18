// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// How long to hold after a rewind before play goes on: what's set, or longer for a player who isn't ready by then.
    /// </summary>
    /// <remarks>
    /// Missing the first note after a pause says it was too short, unless the notes there are just hard. The second note tells that apart: it's about as hard, but there's time to get ready for it.
    /// So missing that one takes back what a miss of the first added, and only missing the first more often makes the pause longer. Otherwise it goes back down a little each time.
    /// It never gets shorter than what's set, 0.75 s normally: with that, the user who this was made for missed both notes equally often, 3.3% of 1,600 times each.
    /// It was let down to 0.25 s for a day. They couldn't see where to start any more, and missed the first note after 28% of the pauses under 0.45 s.
    /// </remarks>
    public class GetReadyPause
    {
        /// <summary>
        /// How much shorter it gets each time. Together with <see cref="longer"/>, the first note may be missed 13% more often than the second:
        /// that costs less than a longer pause every time. Bigger steps would let a few misses by chance make it long.
        /// </summary>
        private const double shorter = 0.02;

        private const double longer = 0.15;

        /// <summary>
        /// Notes this close together are one, like a chord.
        /// </summary>
        private const double same_time = 10;

        private readonly double[] starts;
        private readonly double shortest;
        private readonly double longest;

        private double? first;
        private double? second;

        /// <summary>
        /// How long to hold now.
        /// </summary>
        public double Length { get; private set; }

        /// <param name="starts">When the notes of the map start.</param>
        /// <param name="usual">The pause that was set, the shortest it gets. The longest is twice that.</param>
        /// <param name="last">The pause at the end of the last play.</param>
        public GetReadyPause(IEnumerable<double> starts, double usual, double? last = null)
        {
            this.starts = starts.Distinct().OrderBy(t => t).ToArray();
            shortest = usual;
            longest = usual * 2;
            Length = Math.Clamp(last ?? usual, shortest, longest);
        }

        /// <summary>
        /// Call when play goes on from somewhere after a pause.
        /// </summary>
        public void Landed(double time)
        {
            first = starts.Cast<double?>().FirstOrDefault(t => t >= time);
            second = starts.Cast<double?>().FirstOrDefault(t => t > first + same_time);
        }

        /// <summary>
        /// Call when the player goes back again, with the time of what was missed. Null after a pass without a miss.
        /// </summary>
        public void WentBack(double? missed)
        {
            if (first == null)
                return;

            double change = -shorter;

            if (missed <= first + same_time)
                change += longer;
            else if (missed <= second + same_time)
                change -= longer;

            Length = Math.Clamp(Length * Math.Exp(change), shortest, longest);
            first = second = null;
        }
    }
}
