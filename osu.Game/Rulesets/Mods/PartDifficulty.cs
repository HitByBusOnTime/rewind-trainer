// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Works out how hard each part of a map is next to the rest of it, from the map itself. Hitting the notes of an easy part then isn't taken as proof that the player
    /// can play all of the map that fast, and the map can be at the right speed before a hard part starts, also when it's played for the first time.
    /// </summary>
    /// <remarks>
    /// The measure and its numbers were chosen by how well they predicted the first tries of a player's 56 recorded plays, where a miss in the hardest tenth of the notes
    /// was more than four times as likely as in the easiest. It did better than the difficulty calculation for star ratings. What's hard for this player alone is for <see cref="HardPlaces"/>.
    /// </remarks>
    public class PartDifficulty
    {
        /// <summary>
        /// How much of the effort a note took still counts a second later. Notes are hard when they come after others, not by themselves.
        /// </summary>
        private const double left_after_a_second = 0.15;

        /// <summary>
        /// The share of the map's usual effort that even the easiest note takes.
        /// </summary>
        private const double least_effort = 0.15;

        /// <summary>
        /// How much harder a note gets with the effort. With twice the effort, a note has to be played at 2^-0.4 = 76% of the speed to be missed as often.
        /// </summary>
        public const double STRENGTH = 0.4;

        /// <summary>
        /// How long a passage with one speed is about, in milliseconds of the song. Otherwise the music would go faster and slower with every few notes.
        /// </summary>
        private const double passage = 1200;

        private readonly double[] demands;
        private readonly double[] speeds;

        /// <param name="starts">When the notes of the map start, in order, with those hit together as one.</param>
        /// <param name="weights">How much each of them says about the player's speed.</param>
        /// <param name="efforts">How much effort each of them takes by itself. Only how they compare with each other counts.</param>
        /// <param name="breaks">The notes that another piece of music starts with, where the speed may be any other at once.</param>
        /// <param name="mostChange">The most the speed changes by before each note, on the way to a hard part and after it. Any slower, and an easy part is over before it's a challenge.
        /// As much as it takes if there's none.</param>
        public PartDifficulty(double[] starts, double[] weights, double[] efforts, IEnumerable<int>? breaks = null, Func<int, double>? mostChange = null)
        {
            var newPart = (breaks ?? Array.Empty<int>()).ToHashSet();

            double[] recent = new double[starts.Length];

            for (int i = 0; i < starts.Length; i++)
            {
                // Nothing before the first note says how hard it is, and it isn't easier only because the map has just started: as if there had been usual ones before it.
                recent[i] = i == 0
                    ? middleOf(efforts.Length == 1 ? efforts : efforts[1..]) / (1 - left(MeasuredMapSpeed.MedianInterval(starts) ?? 1000))
                    : efforts[i] + recent[i - 1] * left(starts[i] - starts[i - 1]);
            }

            double usual = recent.Length == 0 ? 0 : middleOf(recent);

            if (usual <= 0 || weights.Sum() <= 0)
            {
                demands = Enumerable.Repeat(1d, starts.Length).ToArray();
                speeds = demands.ToArray();
                return;
            }

            double[] difficulties = recent.Select(r => STRENGTH * Math.Log(r + least_effort * usual)).ToArray();
            double average = averageOf(difficulties);
            Effort = average / STRENGTH;

            for (int i = 0; i < difficulties.Length; i++)
                difficulties[i] -= average;

            demands = difficulties.Select(Math.Exp).ToArray();
            speeds = difficulties.Select((_, i) => Math.Exp(-around(i))).ToArray();

            // Already slower when a hard part starts, and not faster than the player's speed before they've played anything.
            for (int i = speeds.Length - 2; i >= 0; i--)
            {
                if (!newPart.Contains(i + 1))
                    speeds[i] = Math.Min(speeds[i], speeds[i + 1] * (1 + (mostChange?.Invoke(i + 1) ?? double.PositiveInfinity)));
            }

            speeds[0] = Math.Min(speeds[0], 1);

            for (int i = 1; i < speeds.Length; i++)
            {
                if (!newPart.Contains(i))
                    speeds[i] = Math.Min(speeds[i], speeds[i - 1] * (1 + (mostChange?.Invoke(i) ?? double.PositiveInfinity)));
            }

            // The map as a whole still has to be missed as often as at one speed for all of it.
            double misses = averageOf(speeds.Select((s, i) => Math.Exp((Math.Log(s) + difficulties[i]) / SpeedPrediction.STEEPNESS)).ToArray());
            double correction = Math.Pow(misses, -SpeedPrediction.STEEPNESS);

            for (int i = 0; i < speeds.Length; i++)
                speeds[i] *= correction;

            static double middleOf(double[] values) => values.Order().ElementAt(values.Length / 2);

            static double left(double time) => Math.Pow(left_after_a_second, time / 1000);

            double averageOf(double[] values) => values.Select((v, i) => v * weights[i]).Sum() / weights.Sum();

            // How hard the passage around a note is. The hard notes of it count for more, by how often they're missed.
            double around(int note)
            {
                double sum = 0;
                double all = 0;

                for (int i = note; i >= 0 && starts[note] - starts[i] <= passage * 3; i--)
                {
                    add(i);

                    if (newPart.Contains(i))
                        break;
                }

                for (int i = note + 1; i < starts.Length && starts[i] - starts[note] <= passage * 3 && !newPart.Contains(i); i++)
                    add(i);

                return SpeedPrediction.STEEPNESS * Math.Log(sum / all);

                void add(int i)
                {
                    double distance = (starts[i] - starts[note]) / passage;
                    double worth = Math.Exp(-0.5 * distance * distance);

                    sum += worth * Math.Exp(difficulties[i] / SpeedPrediction.STEEPNESS);
                    all += worth;
                }
            }
        }

        /// <summary>
        /// How much effort the map's notes take on average, as a logarithm, to compare maps with each other. Null if there's nothing to tell it from.
        /// </summary>
        public double? Effort { get; }

        /// <summary>
        /// How hard a note is: how many times faster the map's usual notes have to be played to be missed as often.
        /// </summary>
        public double DemandOf(int note) => note < 0 || note >= demands.Length ? 1 : demands[note];

        /// <summary>
        /// The share of the map's speed to play a note at: about as much slower as its passage is harder, or on the way to or from one that's harder.
        /// </summary>
        public double SpeedAt(int note) => speeds.Length == 0 ? 1 : speeds[Math.Clamp(note, 0, speeds.Length - 1)];
    }
}
