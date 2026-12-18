// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class GetReadyPauseTest
    {
        private static GetReadyPause pause(double usual = 750, double? last = null) => new GetReadyPause(Enumerable.Range(0, 50).Select(i => 1000d + i * 300), usual, last);

        /// <param name="pause">The pause.</param>
        /// <param name="missesFirst">How often the first note is missed, depending on how long the pause is.</param>
        /// <param name="missesSecond">How often the second note is missed.</param>
        private static double settled(GetReadyPause pause, Func<double, double> missesFirst, double missesSecond)
        {
            var random = new Random(1);
            double sum = 0;

            for (int i = 0; i < 4000; i++)
            {
                pause.Landed(3900);
                pause.WentBack(random.NextDouble() < missesFirst(pause.Length) ? 4000 : random.NextDouble() < missesSecond ? 4300 : 5200);

                if (i >= 2000)
                    sum += pause.Length / 2000;
            }

            return sum;
        }

        [Test]
        public void TestNeverShorterThanWhatsSet()
        {
            var p = pause();

            for (int i = 0; i < 20; i++)
            {
                p.Landed(3900);
                p.WentBack(i % 2 == 0 ? null : 5200);
            }

            Assert.That(p.Length, Is.EqualTo(750));
        }

        [Test]
        public void TestHardNotesDontMakeItLonger()
            => Assert.That(settled(pause(), _ => 0.15, 0.15), Is.LessThan(900));

        /// <summary>
        /// For someone who needs 1.1 seconds, it stays around that.
        /// </summary>
        [Test]
        public void TestSettlesWhereThePlayerIsReady()
            => Assert.That(settled(pause(), length => 0.04 + (length < 1100 ? 0.3 : 0), 0.04), Is.InRange(950, 1250));

        [Test]
        public void TestLongerWhenTheFirstNoteIsMissed()
        {
            var p = pause();
            p.Landed(3900);
            p.WentBack(4000);
            Assert.That(p.Length, Is.InRange(850, 870));

            p.WentBack(4000);
            Assert.That(p.Length, Is.InRange(850, 870), "only once for each time");

            for (int i = 0; i < 10; i++)
            {
                p.Landed(3900);
                p.WentBack(4000);
            }

            Assert.That(p.Length, Is.EqualTo(1500));
        }

        [Test]
        public void TestGoesOnFromTheLastPlay()
        {
            Assert.That(pause(last: 1000).Length, Is.EqualTo(1000));
            Assert.That(pause(last: 250).Length, Is.EqualTo(750), "from when it could get too short");
            Assert.That(pause(last: 5000).Length, Is.EqualTo(1500));
            Assert.That(pause(usual: 0, last: 400).Length, Is.Zero, "turned off in the settings");
        }

        [Test]
        public void TestNothingLeftToPlay()
        {
            var p = pause();
            p.Landed(99999);
            p.WentBack(99999);
            Assert.That(p.Length, Is.EqualTo(750));
        }
    }
}
