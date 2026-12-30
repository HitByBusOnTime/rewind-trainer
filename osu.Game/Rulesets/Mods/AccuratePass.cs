// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// In a hard part of a Practice map any hit will do until something is missed. The pass that gets the player past that has to be an accurate one
    /// (2026-12-30: "whouldnt the accuracy be in this to make more mistakes to learn more so why its so insenificant", <see cref="Beatmaps.PracticePart.AccurateAfterMiss"/>).
    /// </summary>
    /// <remarks>
    /// In the record this was made on, notes that were missed and then got past with a hit far off were missed again on a later day twice as often as with a close one (10% against 5%, about 120 of each).
    /// While a spot is repeated slower it's still being learnt, so only the pass counts that can be its last one. Being too far off is no miss: nothing gets slower for it.
    /// </remarks>
    public class AccuratePass
    {
        /// <summary>
        /// The last thing that was missed and isn't got past yet.
        /// </summary>
        private double until = double.NegativeInfinity;

        private int tooFarOff;

        /// <summary>
        /// Call for each miss that's gone back for, with the time of what was missed.
        /// </summary>
        public void Missed(double time) => until = Math.Max(until, time);

        /// <summary>
        /// Call when it goes back only because a hit was too far off.
        /// </summary>
        public void TooFarOff() => tooFarOff++;

        /// <summary>
        /// Call for each hit that was good enough.
        /// </summary>
        /// <param name="time">The time of the note.</param>
        /// <param name="repeating">Whether a spot is being repeated. That's over when its passes are (<see cref="Passed"/>).</param>
        public void Hit(double time, bool repeating)
        {
            if (!repeating && time > until + 1)
                Passed();
        }

        /// <summary>
        /// Call when the player got past it.
        /// </summary>
        public void Passed()
        {
            until = double.NegativeInfinity;
            tooFarOff = 0;
        }

        /// <summary>
        /// Whether a note has to be hit accurately now.
        /// </summary>
        /// <param name="time">The time of the note.</param>
        /// <param name="canBeLast">While a spot is repeated, whether the map goes on after this pass (<see cref="StuckSpots.NextCanBeLast"/>). Null while none is.</param>
        public bool Counts(double time, bool? canBeLast) => canBeLast ?? time <= until + 1;

        /// <summary>
        /// How accurate it has to be now: half as much more each time it wasn't enough, so nobody is kept at one place for this.
        /// </summary>
        /// <param name="level">How accurate at first.</param>
        public double Now(double level) => level / Math.Pow(2, tooFarOff);
    }
}
