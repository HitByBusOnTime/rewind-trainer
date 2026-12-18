// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class SpotWaysTest
    {
        private static (double start, double end, bool later)[] none => Array.Empty<(double, double, bool)>();

        [Test]
        public void TestHalfOfThePlacesEach()
        {
            for (int seed = 0; seed < 20; seed++)
            {
                var random = new Random(seed);
                var ways = new SpotWays(none, () => random.Next(2) == 0);
                bool[] all = Enumerable.Range(0, 10).Select(i => ways.ComesBackLater(i * 1000, i * 1000 + 500)).ToArray();

                Assert.That(all.Count(later => later), Is.EqualTo(5));
            }
        }

        [Test]
        public void TestWhichOneFirstIsUpToChance()
        {
            Assert.That(Enumerable.Range(0, 200).Count(_ => new SpotWays(none).ComesBackLater(0, 1000)), Is.InRange(50, 150));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TestPlaceKeepsItsWay(bool later)
        {
            var ways = new SpotWays(new[] { (1000d, 3000d, later), (3000d, 5000d, !later) }, () => throw new InvalidOperationException("not up to chance"));

            Assert.That(ways.ComesBackLater(1000, 3000), Is.EqualTo(later));
            Assert.That(ways.ComesBackLater(1500, 3200), Is.EqualTo(later), "nearly the same place");
            Assert.That(ways.ComesBackLater(2900, 4800), Is.EqualTo(!later), "mostly the other one");
        }

        [Test]
        public void TestPlacesPractisedOftenCountOnce()
        {
            var ways = new SpotWays(Enumerable.Repeat((1000d, 2000d, true), 5), () => throw new InvalidOperationException("not up to chance"));

            Assert.That(ways.ComesBackLater(5000, 6000), Is.False);
            Assert.That(new SpotWays(Enumerable.Repeat((1000d, 2000d, true), 5).Append((5000d, 6000d, false)), () => true).ComesBackLater(8000, 9000));
        }
    }
}
