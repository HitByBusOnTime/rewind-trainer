// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class SteadyTimingTest
    {
        /// <summary>
        /// Hits that are as far off on average as a player with a spread like this, but always the same ones.
        /// </summary>
        private static double offset(int hit, double spread) => spread * Math.Sqrt(2) * Math.Sin(hit * 2.4);

        [Test]
        public void TestLooserThanUsual()
        {
            var timing = new SteadyTiming((20, 200), (25, 2000));

            hit(timing, 0, 30, 20);
            Assert.That(timing.Looseness, Is.InRange(0.9, 1.1));
            Assert.That(timing.IsLoose, Is.False);

            hit(timing, 30, 30, 30);
            Assert.That(timing.IsLoose, Is.True);

            hit(timing, 60, 30, 20);
            Assert.That(timing.IsLoose, Is.False);
        }

        [Test]
        public void TestLooseForOneIsUsualForAnother()
        {
            var timing = new SteadyTiming((32, 200), (32, 2000));

            hit(timing, 0, 60, 30);
            Assert.That(timing.IsLoose, Is.False);
        }

        [Test]
        public void TestEarlyOrLateIsntLoose()
        {
            var timing = new SteadyTiming((20, 200));

            for (int i = 0; i < 30; i++)
                timing.Hit(-40 + offset(i, 20));

            Assert.That(timing.IsLoose, Is.False);
        }

        [Test]
        public void TestNothingToCompareWith()
        {
            var timing = new SteadyTiming();

            hit(timing, 0, 30, 60);
            Assert.That(timing.IsLoose, Is.False);
        }

        [Test]
        public void TestMapOnlyGetsFasterWhileItsSteady()
        {
            var objects = Enumerable.Range(0, 400).Select(i => new HitObject { StartTime = 1000 + i * 200 }).ToList();

            double speedAfter(double spread)
            {
                var speed = new MeasuredMapSpeed(objects, 10) { Timing = new SteadyTiming((20, 500)) };
                double highest = 0;

                for (int i = 0; i < 200; i++)
                {
                    speed.Timing!.Hit(offset(i, spread));
                    speed.Hit(objects[i].StartTime);

                    if (i == 40)
                        highest = speed.Speed;
                }

                return speed.Speed / highest;
            }

            Assert.That(speedAfter(20), Is.GreaterThan(1.2));
            Assert.That(speedAfter(32), Is.EqualTo(1).Within(0.02));
        }

        [Test]
        public void TestNotMoreWaitingThanPlaying()
        {
            double[] every(double interval) => Enumerable.Range(0, 100).Select(i => i * interval).ToArray();

            Assert.That(MeasuredMapSpeed.NotesBetweenMisses(every(300), 10, 1500), Is.EqualTo(10));
            Assert.That(MeasuredMapSpeed.NotesBetweenMisses(every(75), 10, 1500), Is.EqualTo(20));
            Assert.That(MeasuredMapSpeed.NotesBetweenMisses(every(75), 40, 1500), Is.EqualTo(40));
        }

        private static void hit(SteadyTiming timing, int from, int count, double spread)
        {
            for (int i = from; i < from + count; i++)
                timing.Hit(offset(i, spread));
        }

        /// <summary>
        /// How much the speed may change before a note: more for someone whose hits are further off anyway, and where notes are close together.
        /// </summary>
        [Test]
        public void TestMostChange()
        {
            Assert.That(SteadyTiming.MostChange(new SteadyTiming((35, 200)), 222), Is.EqualTo(0.079).Within(0.001));
            Assert.That(SteadyTiming.MostChange(new SteadyTiming((10, 200)), 222), Is.LessThan(SteadyTiming.MostChange(new SteadyTiming((35, 200)), 222)));
            Assert.That(SteadyTiming.MostChange(new SteadyTiming((35, 200)), 100), Is.GreaterThan(SteadyTiming.MostChange(new SteadyTiming((35, 200)), 222)));
            Assert.That(SteadyTiming.MostChange(null, 200), Is.EqualTo(SteadyTiming.MostChange(new SteadyTiming(), 200)), "until it's known");
        }
    }
}
