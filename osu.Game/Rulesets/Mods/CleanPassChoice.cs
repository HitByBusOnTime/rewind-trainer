// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Development;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Chooses how many times in a row a spot that's being repeated has to be played clean at full speed before the map goes on: as many as are worth the time they take.
    /// </summary>
    /// <remarks>
    /// It was always two. In the record, 120 spots were left that way, and the next time only half of them went right at the first try. After one clean pass, the next one was clean too in 4 to 9 of 10 cases,
    /// depending on the spot. So two in a row take ten seconds at one spot and minutes at another, and prove little.
    /// Nothing recorded says how much more passes help, as it was always the same number. So what's known about that is kept as a range, each spot gets the number that's best for a random value from it,
    /// and how the spot goes the next time narrows it down (Bayesian logistic regression with Thompson sampling).
    /// </remarks>
    public class CleanPassChoice
    {
        /// <summary>
        /// The most clean passes in a row it ever asks for.
        /// </summary>
        public const int MOST = 10;

        /// <summary>
        /// Off in tests, so they know how many passes a spot needs.
        /// </summary>
        public static bool Enabled { get; set; } = !DebugUtils.IsNUnitRunning;

        /// <summary>
        /// How often a spot would go right the next time without practising it. It only gets repeated after missing it several times in a row, so that's rare.
        /// </summary>
        private const double right_anyway = 0.2;

        /// <summary>
        /// How long it takes to get from one spot to the next, in milliseconds, for someone without a record. And how many spots that counts for once there is one.
        /// </summary>
        private const double usual_time = 130000;

        private const double like_usual = 10;

        /// <summary>
        /// What to expect before anything is known, for each of <see cref="describe"/>. Remembering more after more passes is what's found in general, less and less with each.
        /// The others are from the record.
        /// </summary>
        private static readonly double[] expected = { 0, 0.3, -0.3, 0.5, 0 };

        private static readonly double[] expected_spread = { 1, 0.3, 0.3, 0.5, 0.15 };

        private readonly double lostPerPass;
        private readonly Random random;

        private readonly List<(double[] spot, bool right)> known = new List<(double[] spot, bool right)>();

        private double timePlayed = usual_time * like_usual;
        private double spotsPlayed = like_usual;

        /// <summary>
        /// The likeliest weights of what's described, and how far they can be off. Null when there's something new to take into account.
        /// </summary>
        private (double[] weights, double[,] spread)? fit;

        /// <param name="lostPerPass">How long it takes to get back to the start of a spot, in real time.</param>
        /// <param name="random">Where the chances come from.</param>
        public CleanPassChoice(double lostPerPass, Random? random = null)
        {
            this.lostPerPass = lostPerPass;
            this.random = random ?? Random.Shared;
        }

        /// <summary>
        /// Adds how a spot went in the next play.
        /// </summary>
        /// <param name="passes">How many times in a row it had been played clean at full speed. None if it was left before that.</param>
        /// <param name="misses">How many passes were missed there.</param>
        /// <param name="chance">The <see cref="MeasuredSpeed.ChanceAt"/> full speed before those clean passes.</param>
        /// <param name="right">Whether nothing in it was missed at the first try.</param>
        public void NextPlayWent(int passes, int misses, double chance, bool right)
        {
            known.Add((describe(passes, misses, chance), right));
            fit = null;
        }

        /// <summary>
        /// Adds how long plays took, and how many spots were repeated in them.
        /// </summary>
        /// <param name="time">In milliseconds of real time.</param>
        /// <param name="spots">How many spots.</param>
        public void Played(double time, int spots)
        {
            timePlayed += time;
            spotsPlayed += spots;
        }

        /// <summary>
        /// Call when a spot starts being repeated.
        /// </summary>
        public Spot NextSpot() => new Spot(this, draw());

        /// <summary>
        /// What's believed about how passes help while at one spot. It stays the same there, so the number doesn't change back and forth.
        /// </summary>
        public class Spot
        {
            private readonly CleanPassChoice choice;
            private readonly double[] weights;

            internal Spot(CleanPassChoice choice, double[] weights)
            {
                this.choice = choice;
                this.weights = weights;
            }

            /// <summary>
            /// How many clean passes in a row are worth it.
            /// </summary>
            /// <param name="misses">How many passes were missed there.</param>
            /// <param name="chance">The <see cref="MeasuredSpeed.ChanceAt"/> full speed.</param>
            /// <param name="length">How long a pass takes, in real time.</param>
            public int PassesFor(int misses, double chance, double length)
                => Enumerable.Range(1, MOST).MaxBy(passes => choice.LearntPerMinute(rightAfter(weights, describe(passes, misses, chance)), PassesUntil(passes, ReallyClean(chance)), length));
        }

        /// <summary>
        /// How many more spots go right the next time for each minute of playing.
        /// </summary>
        /// <param name="rightNextTime">The chance that a spot goes right at the first try in the next play.</param>
        /// <param name="passes">How many passes it takes, with the missed ones.</param>
        /// <param name="length">How long a pass takes, in real time.</param>
        public double LearntPerMinute(double rightNextTime, double passes, double length)
            => Math.Max(0.01, rightNextTime - right_anyway) / (timePlayed / spotsPlayed + passes * (length + lostPerPass)) * 60000;

        /// <summary>
        /// How many passes it takes on average until some in a row are clean.
        /// </summary>
        public static double PassesUntil(int inARow, double chance)
        {
            double all = Math.Pow(chance, inARow);
            return (1 - all) / (all * (1 - chance));
        }

        /// <summary>
        /// How often a pass at full speed really is clean. Who gets there has just got better at the spot, and <see cref="MeasuredSpeed"/> is careful about that:
        /// of 369 recorded passes it expected 46% to be clean, and 62% were. It was right about which ones are likelier.
        /// </summary>
        public static double ReallyClean(double expectedChance) => Math.Clamp(logistic(1.6 * logit(expectedChance) + 0.7), 0.05, 0.97);

        /// <summary>
        /// What's known about a spot: how many clean passes in a row it had, how many missed ones, how likely it was to be clean, and whether passes help more or less at one that was missed often.
        /// Around zero for a usual spot.
        /// </summary>
        private static double[] describe(int passes, int misses, double chance)
        {
            double practised = Math.Log2(1 + passes) - Math.Log2(3);
            double hard = Math.Log2(1 + misses) - 2.3;

            return new[] { 1, practised, hard, logit(ReallyClean(chance)) - 0.4, practised * hard };
        }

        private static double rightAfter(double[] weights, double[] spot) => logistic(weights.Zip(spot, (w, s) => w * s).Sum());

        private static double logistic(double value) => 1 / (1 + Math.Exp(-value));

        private static double logit(double chance) => Math.Log(chance / (1 - chance));

        /// <summary>
        /// What's known so far, for the game's log.
        /// </summary>
        public string Description
        {
            get
            {
                (double[] weights, double[,] spread) = fit ??= learn();

                // How unsure it is about the passes: the length of their row.
                double unsure = Math.Sqrt(Enumerable.Range(0, weights.Length).Sum(i => spread[1, i] * spread[1, i]));
                var usual = new Spot(this, weights);

                return $"from {known.Count} spots: twice the clean passes make the odds to go right the next time {Math.Exp(weights[1]):N2} times as good ({Math.Exp(weights[1] - 2 * unsure):N2} to {Math.Exp(weights[1] + 2 * unsure):N2}). "
                       + $"Best for an easy spot {usual.PassesFor(1, 0.65, 2500)}, a usual one {usual.PassesFor(4, 0.45, 2500)}, a hard one {usual.PassesFor(15, 0.35, 4000)}";
            }
        }

        /// <summary>
        /// A random one of the weights that are still possible, the likelier the better they fit what's known.
        /// </summary>
        private double[] draw()
        {
            (double[] weights, double[,] spread) = fit ??= learn();

            double[] normal = weights.Select(_ => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble())).ToArray();

            return weights.Select((w, i) => w + normal.Select((n, j) => spread[i, j] * n).Sum()).ToArray();
        }

        /// <summary>
        /// Finds the weights that fit best to what's known and what was expected before, with Newton's method.
        /// </summary>
        /// <returns>The weights, and a matrix that turns independent normal values into how far they can be off.</returns>
        private (double[] weights, double[,] spread) learn()
        {
            int size = expected.Length;
            double[] weights = expected.ToArray();
            double[,] spread = new double[size, size];
            double changed = double.PositiveInfinity;

            for (int step = 0; step < 20 && changed > 0.0001; step++)
            {
                double[] slope = new double[size];
                double[,] curve = new double[size, size];

                for (int i = 0; i < size; i++)
                {
                    double sure = 1 / (expected_spread[i] * expected_spread[i]);
                    slope[i] = (expected[i] - weights[i]) * sure;
                    curve[i, i] = sure;
                }

                foreach (var (spot, right) in known)
                {
                    double chance = rightAfter(weights, spot);

                    for (int i = 0; i < size; i++)
                    {
                        slope[i] += ((right ? 1 : 0) - chance) * spot[i];

                        for (int j = 0; j < size; j++)
                            curve[i, j] += chance * (1 - chance) * spot[i] * spot[j];
                    }
                }

                spread = rootOfInverse(curve);

                // The inverse is the root times itself turned over.
                double[] turned = Enumerable.Range(0, size).Select(j => Enumerable.Range(0, size).Sum(i => spread[i, j] * slope[i])).ToArray();

                double[] change = Enumerable.Range(0, size).Select(i => Enumerable.Range(0, size).Sum(j => spread[i, j] * turned[j])).ToArray();
                changed = change.Max(Math.Abs);

                for (int i = 0; i < size; i++)
                    weights[i] += change[i];
            }

            return (weights, spread);
        }

        /// <summary>
        /// A matrix that gives the inverse of another one when it's multiplied by itself turned over: the inverse of its Cholesky decomposition, turned over.
        /// </summary>
        private static double[,] rootOfInverse(double[,] matrix)
        {
            int size = matrix.GetLength(0);
            double[,] lower = new double[size, size];

            for (int i = 0; i < size; i++)
            {
                for (int j = 0; j <= i; j++)
                {
                    double left = matrix[i, j];

                    for (int k = 0; k < j; k++)
                        left -= lower[i, k] * lower[j, k];

                    lower[i, j] = i == j ? Math.Sqrt(left) : left / lower[j, j];
                }
            }

            double[,] result = new double[size, size];

            // Column by column of the inverse of the lower one, which are the rows of the result.
            for (int column = 0; column < size; column++)
            {
                for (int i = column; i < size; i++)
                {
                    double left = i == column ? 1 : 0;

                    for (int k = column; k < i; k++)
                        left -= lower[i, k] * result[column, k];

                    result[column, i] = left / lower[i, i];
                }
            }

            return result;
        }
    }
}
