// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps.Timing;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Working out how slow a spot should be from how far the player gets in it.
    /// </summary>
    [TestFixture]
    public class MeasuredSpeedTest
    {
        private const int notes = 10;

        private static double speedAfterMissing(params int[] notesHit)
        {
            var measured = new MeasuredSpeed(notes);

            foreach (int hit in notesHit)
                measured.Missed(1, hit);

            return measured.Best(0.5);
        }

        [Test]
        public void TestGettingFurtherMeansFaster()
        {
            double atTheStart = speedAfterMissing(0, 1, 0, 0, 1);
            double halfway = speedAfterMissing(5, 4, 6, 5, 5);
            double atTheEnd = speedAfterMissing(9, 8, 9, 9, 9);

            Assert.That(atTheStart, Is.LessThan(halfway - 0.05));
            Assert.That(halfway, Is.LessThan(atTheEnd - 0.02));
            Assert.That(atTheStart, Is.InRange(0.5, 0.75));
            Assert.That(atTheEnd, Is.InRange(0.8, 1));
        }

        [Test]
        public void TestCleanPassesMakeItFasterAndMissesSlower()
        {
            var measured = new MeasuredSpeed(notes);

            for (int i = 0; i < 5; i++)
                measured.Missed(1, 3);

            double before = measured.Best(0.5);

            measured.Missed(before, 2);
            double afterMiss = measured.Best(0.5);
            Assert.That(afterMiss, Is.LessThan(before));

            for (int i = 0; i < 3; i++)
                measured.Passed(afterMiss);

            Assert.That(measured.Best(0.5), Is.GreaterThan(afterMiss));
        }

        /// <summary>
        /// A made-up player who plays the spot clean half the time at a known speed, so the measured one can be checked.
        /// </summary>
        [TestCase(0.7)]
        [TestCase(0.77)]
        [TestCase(0.85)]
        public void TestFindsTheSpeedOfAPlayer(double halfCleanSpeed)
        {
            var random = new Random(1);
            var found = new List<double>();

            for (int player = 0; player < 60; player++)
            {
                var measured = new MeasuredSpeed(notes);
                double speed = 1;

                // Few tries, because this player doesn't get better with practice, which the measuring expects.
                for (int i = 0; i < 10; i++)
                {
                    double eachNote = Math.Pow(1 / (1 + Math.Exp((speed - halfCleanSpeed) / 0.08)), 1d / notes);
                    int hit = 0;

                    while (hit < notes && random.NextDouble() < eachNote)
                        hit++;

                    if (hit == notes)
                        measured.Passed(speed);
                    else
                        measured.Missed(speed, hit);

                    speed = measured.Best(0.5);
                }

                found.Add(speed);
            }

            double median = found.Order().ElementAt(found.Count / 2);
            Assert.That(median, Is.EqualTo(halfCleanSpeed).Within(0.05));
        }

        [Test]
        public void TestStuckSpotUsesTheMeasuredSpeed()
        {
            // Ten circles, four a second, always missed at the last.
            var circles = Enumerable.Range(0, 10).Select(i => (HitObject)new HitCircle { StartTime = 5000 + i * 250 }).ToList();
            var spots = new StuckSpots(circles, Array.Empty<BreakPeriod>(), 500, 5, 0.75, 2, true);

            for (int i = 0; i < 5; i++)
            {
                if (spots.Missed(circles[^1].StartTime) == null)
                    spots.Landed(4500);
            }

            Assert.That(spots.Repeating);

            double first = spots.Speed;
            Assert.That(first, Is.InRange(0.5, 1));
            Assert.That(first, Is.Not.EqualTo(0.75));

            var speeds = new List<double> { first };

            while (spots.Played(20000) != null)
            {
                Assert.That(spots.Speed, Is.GreaterThanOrEqualTo(speeds[^1]));
                speeds.Add(spots.Speed);
                Assert.That(speeds, Has.Count.LessThan(12));
            }

            Assert.That(speeds.TakeLast(2), Is.EqualTo(new[] { 1d, 1d }), "two clean passes at full speed");
            Assert.That(spots.Speed, Is.EqualTo(1));
        }

        [Test]
        public void TestMissingNeverSpeedsUp()
        {
            var circles = Enumerable.Range(0, 10).Select(i => (HitObject)new HitCircle { StartTime = 5000 + i * 250 }).ToList();
            var spots = new StuckSpots(circles, Array.Empty<BreakPeriod>(), 500, 3, 0.75, 2, true);
            double last = 1;

            for (int i = 0; i < 40; i++)
            {
                spots.Missed(circles[i % 4 + 5].StartTime);
                Assert.That(spots.Speed, Is.LessThanOrEqualTo(last));
                last = spots.Speed;
            }

            Assert.That(last, Is.EqualTo(0.5));
        }
    }
}
