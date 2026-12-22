// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Works out the speed at which the player would play a spot clean about half the time, from what they've done there:
    /// how many of its notes they hit in a row before missing, and at what speed. Someone who always gets to the last note
    /// needs it only a little slower, someone who misses the first needs it a lot slower.
    /// </summary>
    /// <remarks>
    /// Keeps how likely each possible speed is, and updates that with every try (the QUEST method used to measure thresholds in few tries).
    /// Assumed: the chance of a clean pass falls off around that speed with <see cref="slope"/>, and is shared equally by the notes.
    /// How fast it falls off, how often a slow pass still fails and how much players change were fitted to over a thousand recorded tries at stuck spots.
    /// Guesses from before that expected half of the passes to be clean when two in five were, so spots were played too fast.
    /// </remarks>
    public class MeasuredSpeed
    {
        private const double lowest = 0.05;
        private const double highest = 1.5;
        private const double grid = 0.01;

        /// <summary>
        /// Before any tries: a little under full speed, give or take a lot. The player just got stuck, but not by much is most common.
        /// </summary>
        private const double expected = 0.95;

        private const double expected_spread = 0.2;

        private const double slope = 0.17;

        /// <summary>
        /// The chance of a clean pass however slow it gets. Everyone slips now and then, and more at a spot they're stuck at.
        /// </summary>
        private const double best_chance = 0.85;

        /// <summary>
        /// How likely a clean pass should be at the speed to play at. Hard enough to improve, but not failed over and over.
        /// </summary>
        private const double wanted_chance = 0.6;

        /// <summary>
        /// How likely a clean pass should be at the speed which is good enough to go on with the map. A bit harder than practising,
        /// or the spot would never be learnt at much more than its slow speed. Harder still teaches more, but takes much longer.
        /// </summary>
        private const double goal_chance = 0.55;

        /// <summary>
        /// Every try teaches something, so the speed rises by about this much with each, and older tries count for less.
        /// </summary>
        private const double learning = 0.0025;

        private const double learning_spread = 0.03;
        private const int learning_reach = 12;

        private readonly int notes;
        private readonly double[] likelihood;
        private readonly double[] drift;

        /// <param name="notes">How many notes the spot has.</param>
        public MeasuredSpeed(int notes)
        {
            this.notes = Math.Max(notes, 1);

            likelihood = Enumerable.Range(0, (int)Math.Round((highest - lowest) / grid) + 1).Select(i => bell(speedAt(i) - expected, expected_spread)).ToArray();
            drift = Enumerable.Range(-learning_reach, learning_reach * 2 + 1).Select(d => bell(d * grid - learning, learning_spread)).ToArray();

            normalise(likelihood);
            normalise(drift);
        }

        /// <summary>
        /// The player missed after hitting <paramref name="notesHit"/> notes of the spot.
        /// </summary>
        public void Missed(double speed, int notesHit)
        {
            notesHit = Math.Clamp(notesHit, 0, notes - 1);

            update(speed, clean =>
            {
                double eachNote = Math.Pow(clean, 1d / notes);
                return Math.Pow(eachNote, notesHit) * (1 - eachNote);
            });
        }

        /// <summary>
        /// The player hit every note of the spot.
        /// </summary>
        public void Passed(double speed) => update(speed, clean => clean);

        /// <summary>
        /// How likely a clean pass is at a speed.
        /// </summary>
        public double ChanceAt(double speed) => likelihood.Select((l, i) => l * ChanceFor(speed, speedAt(i))).Sum();

        /// <summary>
        /// The best estimate of the speed at which half of the passes would be clean.
        /// </summary>
        public double HalfCleanSpeed => likelihood.Select((l, i) => l * speedAt(i)).Sum();

        /// <summary>
        /// How unsure the <see cref="HalfCleanSpeed"/> still is, as a standard deviation.
        /// </summary>
        public double Unsure
        {
            get
            {
                double middle = HalfCleanSpeed;
                return Math.Sqrt(likelihood.Select((l, i) => l * (speedAt(i) - middle) * (speedAt(i) - middle)).Sum());
            }
        }

        /// <summary>
        /// The fastest speed with a fair chance of a clean pass.
        /// </summary>
        public double Best(double slowest) => fastestWith(wanted_chance, slowest);

        /// <summary>
        /// The speed that's good enough for someone who has been at the spot for long.
        /// </summary>
        public double Goal(double slowest) => fastestWith(goal_chance, slowest);

        private double fastestWith(double wantedChance, double slowest)
        {
            for (int percent = 100; percent > slowest * 100; percent--)
            {
                double slower = percent / 100d;

                if (ChanceAt(slower) < wantedChance)
                    continue;

                if (percent == 100)
                    return slower;

                double faster = slower + 0.01;

                for (int i = 0; i < 20; i++)
                {
                    double middle = (slower + faster) / 2;

                    if (ChanceAt(middle) >= wantedChance)
                        slower = middle;
                    else
                        faster = middle;
                }

                return slower;
            }

            return slowest;
        }

        private void update(double speed, Func<double, double> probability)
        {
            double[] updated = new double[likelihood.Length];

            for (int i = 0; i < likelihood.Length; i++)
            {
                double l = likelihood[i] * probability(ChanceFor(speed, speedAt(i)));

                for (int d = 0; d < drift.Length; d++)
                    updated[Math.Clamp(i + d - learning_reach, 0, updated.Length - 1)] += l * drift[d];
            }

            normalise(updated);
            updated.CopyTo(likelihood, 0);
        }

        /// <summary>
        /// How likely a clean pass is at a speed for someone who'd play half of them clean at another.
        /// </summary>
        public static double ChanceFor(double speed, double halfCleanSpeed) => best_chance / (1 + Math.Exp((speed - halfCleanSpeed) / slope));

        private static double speedAt(int index) => lowest + index * grid;

        private static double bell(double distance, double spread) => Math.Exp(-0.5 * distance * distance / (spread * spread));

        private static void normalise(double[] values)
        {
            double sum = values.Sum();

            for (int i = 0; i < values.Length; i++)
                values[i] /= sum;
        }
    }
}
