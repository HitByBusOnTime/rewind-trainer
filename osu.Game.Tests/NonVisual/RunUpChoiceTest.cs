// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class RunUpChoiceTest
    {
        [SetUp]
        public void SetUp() => RunUpChoice.AlwaysInTests = null;

        [TearDown]
        public void TearDown() => RunUpChoice.AlwaysInTests = 4;

        private static RunUpChoice create(int seed) => new RunUpChoice(1550, 10, new Random(seed));

        private static int choose(RunUpChoice choice, double place, double gap = 200, int available = int.MaxValue) => choice.NotesFor(place, notes => place - Math.Min(notes, available) * gap, gap, 1);

        /// <summary>
        /// Plays places of made-up players who learn more from one run-up than from the others, and counts how often each was chosen.
        /// </summary>
        private static Dictionary<int, int> play(int seed, int places, Func<int, double> rightNextTime, Func<int, double> gotThrough, int countFrom = 0)
        {
            var player = new Random(seed + 1000);
            var choice = create(seed);
            var counts = RunUpChoice.OPTIONS.ToDictionary(o => o, _ => 0);

            for (int i = 0; i < places; i++)
            {
                int notes = choose(choice, i * 5000);

                if (i >= countFrom)
                    counts[notes]++;

                choice.TryWent(notes, player.NextDouble() < gotThrough(notes));
                choice.NextPlayWent(notes, player.NextDouble() < rightNextTime(notes));
            }

            return counts;
        }

        private static double share(Dictionary<int, int> counts, int notes) => (double)counts[notes] / counts.Values.Sum();

        [TestCase(2)]
        [TestCase(4)]
        [TestCase(8)]
        public void TestFindsWhatTeachesTheMost(int best)
        {
            var all = Enumerable.Range(0, 20).Select(seed => play(seed, 800, n => n == best ? 0.9 : 0.6, _ => 0.7, 400)).ToArray();

            Assert.That(all.Average(c => share(c, best)), Is.GreaterThan(0.8));
        }

        /// <summary>
        /// If none teaches more than the others, the time is better spent on more places.
        /// </summary>
        [Test]
        public void TestShortIsBestWhenAllTeachTheSame()
        {
            var all = Enumerable.Range(0, 20).Select(seed => play(seed, 1200, _ => 0.78, n => n == 2 ? 0.84 : n == 4 ? 0.7 : 0.55, 600)).ToArray();

            Assert.That(all.Average(c => share(c, 8)), Is.LessThan(0.15));
            Assert.That(all.Average(c => share(c, 2)), Is.GreaterThan(0.6));
        }

        /// <summary>
        /// Without knowing anything, all of them get a chance.
        /// </summary>
        [Test]
        public void TestTriesAllAtFirst()
        {
            var chosen = Enumerable.Range(0, 300).Select(seed => choose(create(seed), 1000000)).ToArray();

            foreach (int notes in RunUpChoice.OPTIONS)
                Assert.That(chosen.Count(c => c == notes), Is.GreaterThan(15), $"{notes} notes");
        }

        [Test]
        public void TestAPlaceKeepsItsRunUp()
        {
            for (int seed = 0; seed < 30; seed++)
            {
                var choice = create(seed);
                int first = choose(choice, 10000);

                Assert.That(choice.ChosenFor(10000), Is.EqualTo(first));
                Assert.That(choice.ChosenFor(13000), Is.Null);
                Assert.That(choose(choice, 10600), Is.EqualTo(first));
                Assert.That(choose(choice, 10000), Is.EqualTo(first));
            }
        }

        /// <summary>
        /// Near the start of the song a long run-up is no longer than a short one, so it can't count as a long one.
        /// </summary>
        [Test]
        public void TestNotMoreThanThereIs()
        {
            Assert.That(Enumerable.Range(0, 100).Select(seed => choose(create(seed), 1000, available: 2)), Is.All.EqualTo(2));
            Assert.That(Enumerable.Range(0, 100).Select(seed => choose(create(seed), 1000, available: 3)), Has.None.EqualTo(8));
        }

        /// <summary>
        /// Eight slow notes take much longer than eight fast ones.
        /// </summary>
        [Test]
        public void TestWorthDependsOnTheTimeItTakes()
        {
            var choice = create(0);

            Assert.That(choice.LearntPerMinute(0.8, 0.7, 200, 100), Is.GreaterThan(choice.LearntPerMinute(0.8, 0.7, 800, 100)));
            Assert.That(choice.LearntPerMinute(0.8, 0.9, 800, 100), Is.GreaterThan(choice.LearntPerMinute(0.8, 0.5, 800, 100)));
            Assert.That(choice.LearntPerMinute(0.9, 0.7, 800, 100), Is.GreaterThan(choice.LearntPerMinute(0.6, 0.7, 200, 100)));
        }

        [Test]
        public void TestClosestOption()
            => Assert.That(new[] { 0, 1, 2, 3, 4, 5, 6, 8, 30 }.Select(RunUpChoice.OptionFor), Is.EqualTo(new[] { 2, 2, 2, 4, 4, 4, 8, 8, 8 }));
    }
}
