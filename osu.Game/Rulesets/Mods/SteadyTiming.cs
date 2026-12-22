// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Tells when the player only just gets to the notes: they still hit them, but further from the beat than they usually do. The map doesn't get any faster then.
    /// </summary>
    /// <remarks>
    /// From 99 recorded plays: where the timing was looser than the player's own usual on the same map by as much as chance rarely does, 3.0% of the notes were missed, and where it was as much tighter 1.2%.
    /// It's compared in real time, as how far off the hits are hardly depends on the speed. How steady somebody is differs between maps, so it's never compared with a fixed number.
    /// </remarks>
    public class SteadyTiming
    {
        /// <summary>
        /// How many of the latest hits to look at.
        /// </summary>
        private const int latest = 30;

        /// <summary>
        /// Fewer hits than this say nothing.
        /// </summary>
        private const int least = 10;

        /// <summary>
        /// How many standard errors looser it has to be. Chance does that about once in 40 times.
        /// </summary>
        private const double surely = 2;

        /// <summary>
        /// How many hits on this map the player's timing on all maps counts for.
        /// </summary>
        private const double worth_of_others = 60;

        /// <summary>
        /// How much a change of speed may move a note, as a share of how far off the player's hits are anyway. They can't tell that from their own timing then.
        /// In the record of 2026-12-22 (13,000 notes with a time) hits came later by 14 +- 16% of what a change had moved the note, and of the notes it had moved by 0.35 to 0.6 of the
        /// player's spread 3.3% were missed, against 4.5% of those hardly moved.
        /// </summary>
        private const double share_of_spread = 0.5;

        /// <summary>
        /// Until the player's own is known, and where nothing is timed: a steady player's, so it's careful.
        /// </summary>
        private const double expected_spread = 20;

        private readonly Queue<double> recent = new Queue<double>();

        private double squares;
        private double hits;

        /// <param name="here">How far from the middle the hits were on this map so far, as a standard deviation in real milliseconds, and how many. None if it wasn't played yet.</param>
        /// <param name="anywhere">The same for all maps.</param>
        public SteadyTiming((double spread, double hits)? here = null, (double spread, double hits)? anywhere = null)
        {
            add(anywhere, worth_of_others);
            add(here, double.PositiveInfinity);

            void add((double spread, double hits)? known, double most)
            {
                if (known is not var (spread, count))
                    return;

                count = Math.Min(count, most);
                squares += spread * spread * count;
                hits += count;
            }
        }

        /// <summary>
        /// Call for each hit, with how far off it was in real milliseconds.
        /// </summary>
        public void Hit(double offset)
        {
            recent.Enqueue(offset);

            if (recent.Count <= latest)
                return;

            // Part of what's usual once newer ones take its place. Always early or late by as much is steady too, and depends on the player's settings.
            double old = recent.Dequeue() - recent.Average();
            squares += old * old;
            hits++;
        }

        /// <summary>
        /// How far from the middle the player's hits usually are, as a standard deviation in real milliseconds, or null while there's too little to tell.
        /// </summary>
        public double? Spread => hits < least || squares <= 0 ? null : Math.Sqrt(squares / hits);

        /// <summary>
        /// The most the speed can change by before a note without throwing the player off. The same change moves a note by more the longer it is after the last one.
        /// </summary>
        /// <param name="timing">The player's timing, if there's any.</param>
        /// <param name="interval">How long the note is after the one before it, in real milliseconds.</param>
        public static double MostChange(SteadyTiming? timing, double interval) => share_of_spread * (timing?.Spread ?? expected_spread) / interval;

        /// <summary>
        /// How many times as far from the middle the latest hits are as usual, or null while there's too little to tell.
        /// </summary>
        public double? Looseness
        {
            get
            {
                if (recent.Count < least || hits < least || squares <= 0)
                    return null;

                double average = recent.Average();

                return Math.Sqrt(recent.Sum(o => (o - average) * (o - average)) / (recent.Count - 1) / (squares / hits));
            }
        }

        /// <summary>
        /// Whether the timing is looser than it usually is for this player, by more than chance would do.
        /// </summary>
        public bool IsLoose => Looseness is double looseness && Math.Log(looseness) > surely / Math.Sqrt(2 * (recent.Count - 1));
    }
}
