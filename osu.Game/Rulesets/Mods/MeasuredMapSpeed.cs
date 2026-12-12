// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Works out how fast the player can play the map they're playing: the speed at which they'd miss about once in a chosen number of notes,
    /// from how many notes they hit between misses and how fast. The map then plays at that speed, never below normal speed and with no top speed.
    /// What's too hard at normal speed is for <see cref="StuckSpots"/>.
    /// </summary>
    /// <remarks>
    /// Works like <see cref="MeasuredSpeed"/>, for the map as it goes on instead of one spot: keeps how likely each possible speed is, and updates that
    /// with every note. Older notes count for less, as parts of a map differ. Speeds are compared by their ratio: 200% is as far from 100% as 50% is.
    /// </remarks>
    public class MeasuredMapSpeed
    {
        // The range only says which answers are looked at. Nobody plays ten times as fast.
        private const double lowest = 0.4;
        private const double highest = 10;
        private const double grid = 0.01;

        /// <summary>
        /// Before any notes: normal speed, give or take a lot.
        /// </summary>
        private const double expected_spread = 0.25;

        /// <summary>
        /// When an earlier play of the same map already showed a speed.
        /// </summary>
        private const double known_spread = 0.15;

        /// <summary>
        /// How much faster (as a ratio) makes misses e times as common.
        /// </summary>
        private const double steepness = 0.12;

        /// <summary>
        /// How much the right speed may change from one note to the next, and around a miss, which often means a harder part.
        /// </summary>
        private const double spread_per_note = 0.02;

        private const double spread_per_miss = 0.05;

        /// <summary>
        /// The most a single note speeds the music up by, so it doesn't lurch. Too small a change to hear.
        /// </summary>
        private const double most_faster_per_note = 0.01;

        private readonly int notesBetweenMisses;
        private readonly Dictionary<double, double> weights = new Dictionary<double, double>();

        private double[] likelihood;
        private double exactSpeed = 1;
        private double furthest = double.NegativeInfinity;

        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="notesBetweenMisses">How many notes there should be between misses, on average.</param>
        /// <param name="earlierEstimate">The <see cref="Estimate"/> at the end of the last play, if there was one. The map still starts at normal speed.</param>
        public MeasuredMapSpeed(IEnumerable<HitObject> objects, int notesBetweenMisses, double? earlierEstimate = null)
        {
            this.notesBetweenMisses = notesBetweenMisses;

            double expected = Math.Log(Math.Clamp(earlierEstimate ?? 1, lowest, highest));
            double spread = earlierEstimate == null ? expected_spread : known_spread;

            likelihood = Enumerable.Range(0, (int)Math.Round((Math.Log(highest) - Math.Log(lowest)) / grid) + 1).Select(i => bell(logSpeedAt(i) - expected, spread)).ToArray();
            normalise(likelihood);

            double[] starts = objects.Select(o => o.StartTime).Distinct().Order().ToArray();
            Interval = MedianInterval(starts);

            // A note after a long wait says little about how fast the player is.
            for (int i = 0; i < starts.Length; i++)
                weights[starts[i]] = i == 0 || Interval == null ? 1 : Math.Min(1, Interval.Value / (starts[i] - starts[i - 1]));
        }

        /// <summary>
        /// The time between notes in the middle of all of them, at normal speed.
        /// </summary>
        public double? Interval { get; }

        /// <summary>
        /// The speed to play at now, in whole percents, where 1 is normal speed.
        /// </summary>
        public double Speed => Math.Round(exactSpeed, 2);

        /// <summary>
        /// The speed at which the player would miss once in the chosen number of notes, by what they've done so far. Below 1 when the map is hard enough as it is.
        /// </summary>
        public double Estimate => Math.Exp(likelihood.Select((l, i) => l * logSpeedAt(i)).Sum());

        /// <summary>
        /// Call for each note hit, with its time. Notes hit together count as one, and ones already hit before a rewind don't count again.
        /// </summary>
        public void Hit(double time)
        {
            if (time <= furthest)
                return;

            furthest = time;

            double weight = weights.GetValueOrDefault(time, 1);
            update(misses => Math.Exp(-weight * misses), spread_per_note);

            exactSpeed = Math.Min(Math.Max(exactSpeed, Estimate), exactSpeed * (1 + most_faster_per_note));
        }

        /// <summary>
        /// Call for each miss.
        /// </summary>
        public void Missed()
        {
            update(misses => 1 - Math.Exp(-misses), spread_per_miss);

            exactSpeed = Math.Min(exactSpeed, Math.Max(1, Estimate));
        }

        public static double? MedianInterval(IReadOnlyList<double> starts)
        {
            var intervals = starts.Zip(starts.Skip(1), (a, b) => b - a).Order().ToList();

            return intervals.Count == 0 ? null : intervals[intervals.Count / 2];
        }

        /// <param name="probability">How likely what happened is, given how many misses a note has on average at a possible speed.</param>
        /// <param name="spread">How much the right speed may have changed since.</param>
        private void update(Func<double, double> probability, double spread)
        {
            double played = Math.Log(Speed);

            int reach = (int)Math.Ceiling(spread * 4 / grid);
            double[] drift = Enumerable.Range(-reach, reach * 2 + 1).Select(d => bell(d * grid, spread)).ToArray();
            normalise(drift);

            double[] updated = new double[likelihood.Length];

            for (int i = 0; i < likelihood.Length; i++)
            {
                double misses = Math.Min(Math.Exp((played - logSpeedAt(i)) / steepness) / notesBetweenMisses, 50);
                double l = likelihood[i] * probability(misses);

                for (int d = 0; d < drift.Length; d++)
                    updated[Math.Clamp(i + d - reach, 0, updated.Length - 1)] += l * drift[d];
            }

            normalise(updated);
            likelihood = updated;
        }

        private static double logSpeedAt(int index) => Math.Log(lowest) + index * grid;

        private static double bell(double distance, double spread) => Math.Exp(-0.5 * distance * distance / (spread * spread));

        private static void normalise(double[] values)
        {
            double sum = values.Sum();

            for (int i = 0; i < values.Length; i++)
                values[i] /= sum;
        }
    }
}
