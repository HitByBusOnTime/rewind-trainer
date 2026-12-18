// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Predicts how often a player misses at any speed, from every note they hit or missed and how fast it was played.
    /// </summary>
    /// <remarks>
    /// Keeps how likely each possible speed of the player is. Speeds are compared by their ratio: 200% is as far from 100% as 50% is.
    /// The numbers were chosen by how well they predicted each miss of a player's 61 recorded plays, with only what came before it.
    /// </remarks>
    public class SpeedPrediction
    {
        // The range only says which answers are looked at. Nobody plays ten times as fast.
        private const double lowest = 0.005;
        private const double highest = 10;
        private const double grid = 0.01;

        /// <summary>
        /// How much faster (as a ratio) makes misses e times as common.
        /// </summary>
        public const double STEEPNESS = 0.2;

        /// <summary>
        /// How many of the notes are missed by a slip. That happens at any speed, also in easy parts, so it says nothing about it.
        /// </summary>
        private const double slips_per_note = 0.01;

        /// <summary>
        /// The share of the misses at the player's speed that are slips.
        /// </summary>
        private static double slipsIn(int notesBetweenMisses) => Math.Min(0.5, slips_per_note * notesBetweenMisses);

        /// <summary>
        /// How much the player's speed may change from one note to the next. Hardly at all: with how hard each part is known, following every few good or bad notes
        /// predicted the next ones worse, and made the map too fast after a lucky run.
        /// </summary>
        private const double spread_per_note = 0.002;

        /// <summary>
        /// How likely the player is much faster than expected, with any speed above it as likely as the other. Otherwise it took whole maps to find out about them,
        /// as not missing says little. Somebody much slower is found out by their misses right away.
        /// </summary>
        private const double unexpected = 0.01;

        private readonly int notesBetweenMisses;
        private double[] likelihood;

        /// <param name="notesBetweenMisses">How many notes there should be between misses, on average.</param>
        /// <param name="expected">The speed to expect of the player before any notes.</param>
        /// <param name="spread">How far off that may be, as a logarithm.</param>
        public SpeedPrediction(int notesBetweenMisses, double expected, double spread)
        {
            this.notesBetweenMisses = notesBetweenMisses;

            likelihood = Enumerable.Range(0, (int)Math.Round((Math.Log(highest) - Math.Log(lowest)) / grid) + 1).Select(i => bell(logSpeedAt(i) - Math.Log(expected), spread)).ToArray();
            normalise();

            int above = Enumerable.Range(0, likelihood.Length).Count(i => logSpeedAt(i) > Math.Log(expected));
            likelihood = likelihood.Select((l, i) => (1 - unexpected) * l + (i >= likelihood.Length - above ? unexpected / above : 0)).ToArray();
            normalise();
        }

        /// <summary>
        /// The speed at which the player is predicted to miss once in the chosen number of notes. The less is known about them, the further it's below what's most likely,
        /// as too fast costs many more misses than too slow saves.
        /// </summary>
        public double Speed => Math.Exp(-STEEPNESS * Math.Log(likelihood.Select((l, i) => l * Math.Exp(-logSpeedAt(i) / STEEPNESS)).Sum()));

        /// <summary>
        /// How likely the player is to miss a note.
        /// </summary>
        /// <param name="speed">The speed it's played at, as it would be for one of the map's usual notes.</param>
        /// <param name="weight">How much the note says, from 0 to 1.</param>
        public double ChanceOfMissing(double speed, double weight = 1) => likelihood.Select((l, i) => l * (1 - Math.Exp(-weight * missesAt(speed, i)))).Sum();

        /// <summary>
        /// Call for a note that was tried.
        /// </summary>
        /// <param name="speed">The speed it was played at, as it would be for one of the map's usual notes.</param>
        /// <param name="missed">Whether it was missed.</param>
        /// <param name="weight">How much the note says, from 0 to 1.</param>
        public void Tried(double speed, bool missed, double weight = 1)
        {
            for (int i = 0; i < likelihood.Length; i++)
            {
                double hit = Math.Exp(-weight * missesAt(speed, i));
                likelihood[i] *= missed ? 1 - hit : hit;
            }

            MayHaveChanged(spread_per_note);
        }

        /// <summary>
        /// Call for a note that counted as hit, when something went wrong with it after all.
        /// </summary>
        /// <param name="speed">The speed it was played at, as it would be for one of the map's usual notes.</param>
        /// <param name="weight">How much the note says, from 0 to 1.</param>
        public void WasMissed(double speed, double weight = 1)
        {
            for (int i = 0; i < likelihood.Length; i++)
                likelihood[i] *= Math.Exp(weight * missesAt(speed, i)) - 1;

            normalise();
        }

        /// <summary>
        /// Call when the player's speed may be another one than before.
        /// </summary>
        /// <param name="spread">By how much, as a logarithm.</param>
        public void MayHaveChanged(double spread)
        {
            // Spreading to the two next ones a few times comes to the same, however small the change is.
            double variance = spread * spread / (grid * grid);
            int times = (int)Math.Ceiling(variance / 0.5);

            for (int t = 0; t < times; t++)
            {
                double moved = variance / times / 2;
                double[] before = likelihood;

                likelihood = before.Select((l, i) => l + moved * (before[Math.Max(0, i - 1)] + before[Math.Min(before.Length - 1, i + 1)] - 2 * l)).ToArray();
            }

            normalise();
        }

        private double missesAt(double speed, int index) => MissesAt(Math.Log(speed) - logSpeedAt(index), notesBetweenMisses);

        /// <summary>
        /// How many misses a note has on average.
        /// </summary>
        /// <param name="over">How far over the player's own speed it's played, as a logarithm.</param>
        /// <param name="notesBetweenMisses">How many notes there are between misses at that speed.</param>
        public static double MissesAt(double over, int notesBetweenMisses)
        {
            double slips = slipsIn(notesBetweenMisses);

            return Math.Min((slips + (1 - slips) * Math.Exp(over / STEEPNESS)) / notesBetweenMisses, 50);
        }

        /// <summary>
        /// How many times as fast somebody plays who misses once in one number of notes when they miss once in another.
        /// </summary>
        public static double FasterAt(int notesBetweenMisses, int before)
            => notesBetweenMisses == before ? 1 : Math.Pow((1 - slipsIn(notesBetweenMisses)) / notesBetweenMisses / ((1 - slipsIn(before)) / before), STEEPNESS);

        private static double logSpeedAt(int index) => Math.Log(lowest) + index * grid;

        private static double bell(double distance, double spread) => Math.Exp(-0.5 * distance * distance / (spread * spread));

        private void normalise()
        {
            double sum = likelihood.Sum();

            for (int i = 0; i < likelihood.Length; i++)
                likelihood[i] /= sum;
        }
    }
}
