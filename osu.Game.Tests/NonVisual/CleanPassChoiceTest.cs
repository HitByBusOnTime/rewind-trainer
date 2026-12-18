// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class CleanPassChoiceTest
    {
        private static CleanPassChoice create(int seed) => new CleanPassChoice(1250, new Random(seed));

        private static double average(Func<CleanPassChoice.Spot, int> passesFor) => Enumerable.Range(0, 400).Select(seed => (double)passesFor(create(seed).NextSpot())).Average();

        /// <summary>
        /// More where they're quick to get, fewer where each takes many tries or a long time.
        /// </summary>
        [Test]
        public void TestDependsOnTheSpot()
        {
            double easy = average(s => s.PassesFor(1, 0.65, 2000));
            double usual = average(s => s.PassesFor(4, 0.45, 2500));
            double hard = average(s => s.PassesFor(15, 0.3, 2500));
            double slow = average(s => s.PassesFor(1, 0.65, 15000));

            Assert.That(easy, Is.InRange(2.8, 5));
            Assert.That(usual, Is.InRange(1.5, 2.6));
            Assert.That(hard, Is.InRange(1, 1.7));
            Assert.That(slow, Is.LessThan(easy - 0.7));
        }

        /// <summary>
        /// Nothing says yet how much more passes help, so it has to try different numbers at the same kind of spot.
        /// </summary>
        [Test]
        public void TestTriesDifferentNumbers()
        {
            int[] chosen = Enumerable.Range(0, 400).Select(seed => create(seed).NextSpot().PassesFor(4, 0.45, 2500)).ToArray();

            foreach (int passes in new[] { 1, 2, 3 })
                Assert.That(chosen.Count(c => c == passes), Is.GreaterThan(20), $"{passes} passes");

            Assert.That(chosen, Is.All.InRange(1, CleanPassChoice.MOST));
        }

        [Test]
        public void TestStaysTheSameAtASpot()
        {
            for (int seed = 0; seed < 50; seed++)
            {
                var spot = create(seed).NextSpot();
                Assert.That(Enumerable.Range(0, 5).Select(_ => spot.PassesFor(3, 0.5, 2500)).Distinct().Count(), Is.EqualTo(1));
            }
        }

        [TestCase(1, 0.6, 1 / 0.6)]
        [TestCase(2, 0.5, 6)]
        [TestCase(3, 0.5, 14)]
        public void TestPassesUntilSomeInARow(int inARow, double chance, double expected)
            => Assert.That(CleanPassChoice.PassesUntil(inARow, chance), Is.EqualTo(expected).Within(0.001));

        /// <summary>
        /// A made-up player gets stuck at spots, easy and hard ones, and remembers them the better the more clean passes they had.
        /// </summary>
        /// <param name="helps">How much twice the passes help.</param>
        /// <param name="seed">For the chances.</param>
        /// <param name="always">Always this many passes, instead of what's chosen.</param>
        /// <returns>How many passes there were on average, and how many spots were learnt in an hour, once it had time to find out.</returns>
        internal static (double passes, double learnt) Play(double helps, int seed, int? always = null, bool oracle = false)
        {
            const int spots = 1000;

            var player = new Random(seed + 1000);
            var choice = create(seed);
            double passes = 0, learnt = 0, time = 0;

            for (int i = 0; i < spots; i++)
            {
                int misses = player.Next(1, 16);
                double chance = Math.Clamp(0.6 - 0.018 * misses + 0.1 * (player.NextDouble() - 0.5), 0.2, 0.8);
                int needed = always ?? (oracle ? new CleanPassChoice.Spot(choice, new[] { 0, helps, -0.4, 0, 0 }) : choice.NextSpot()).PassesFor(misses, chance, 2500);

                double odds = helps * Math.Log2((1 + needed) / 3d) - 0.4 * (Math.Log2(1 + misses) - 2.3);
                double right = 1 / (1 + Math.Exp(-odds));
                double took = 130000 + CleanPassChoice.PassesUntil(needed, CleanPassChoice.ReallyClean(chance)) * 3750;

                if (always == null && !oracle)
                    choice.NextPlayWent(needed, misses, chance, player.NextDouble() < right);

                choice.Played(took, 1);

                if (i < spots / 2)
                    continue;

                passes += needed;
                learnt += right - 0.2;
                time += took;
            }

            return (passes / (spots / 2d), learnt / time * 3600000);
        }

        /// <summary>
        /// Whoever learns a lot from more passes gets more of them, and who learns nothing from them gets just one.
        /// </summary>
        [Test]
        public void TestFindsOutWhatHelpsThePlayer()
        {
            double nothing = Enumerable.Range(0, 8).Average(seed => Play(0, seed).passes);
            double some = Enumerable.Range(0, 8).Average(seed => Play(0.4, seed).passes);
            double much = Enumerable.Range(0, 8).Average(seed => Play(1.2, seed).passes);

            TestContext.Out.WriteLine($"passes on average: {nothing:N2} {some:N2} {much:N2}");

            Assert.That(nothing, Is.LessThan(1.6));
            Assert.That(some, Is.InRange(nothing + 0.3, much - 0.3));
            Assert.That(much, Is.GreaterThan(2.6));
        }

        /// <summary>
        /// Whatever is true for the player, they learn about as fast as with the best of the numbers that are the same for every spot, which nobody knows beforehand.
        /// </summary>
        [TestCase(0)]
        [TestCase(0.2)]
        [TestCase(0.4)]
        [TestCase(0.8)]
        [TestCase(1.2)]
        public void TestNotWorseThanAFixedNumber(double helps)
        {
            double chosen = Enumerable.Range(0, 8).Average(seed => Play(helps, seed).learnt);
            double[] always = Enumerable.Range(1, 5).Select(passes => Enumerable.Range(0, 8).Average(seed => Play(helps, seed, passes).learnt)).ToArray();

            TestContext.Out.WriteLine($"helps {helps}: chosen {chosen:N2} an hour, always 1 to 5: {string.Join(", ", always.Select(a => $"{a:N2}"))}");

            Assert.That(chosen, Is.GreaterThan(always.Max() * 0.93));
            Assert.That(chosen, Is.GreaterThan(always[1] * 0.96), "what it was before");
        }
    }
}
