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
    /// Slowing down the spots a play gets stuck at: when it starts, how it speeds up again, and when the map goes on.
    /// </summary>
    [TestFixture]
    public class StuckSpotsTest
    {
        /// <summary>
        /// A circle every second, from 1 s to 20 s.
        /// </summary>
        private static List<HitObject> circles() => Enumerable.Range(1, 20).Select(i => (HitObject)new HitCircle { StartTime = i * 1000 }).ToList();

        private static StuckSpots create(int rewinds = 3, double slow = 0.75, int clean = 2, List<HitObject>? objects = null, params BreakPeriod[] breaks)
            => new StuckSpots(objects ?? circles(), breaks, 500, rewinds, slow, clean);

        private static StuckSpots stuckAt(double time, int rewinds = 3, double slow = 0.75, int clean = 2)
        {
            var spots = create(rewinds, slow, clean);

            for (int i = 0; i < rewinds; i++)
                spots.Missed(time);

            Assert.That(spots.Repeating);
            return spots;
        }

        [Test]
        public void TestFewMissesRewindAsUsual()
        {
            var spots = create();

            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Repeating, Is.False);
            Assert.That(spots.Speed, Is.EqualTo(1));
            Assert.That(spots.Played(20000), Is.Null, "nothing to repeat");
        }

        /// <summary>
        /// For someone who keeps up 140%, a spot goes slower than that and back up to it, just as it does with 100% for others.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestWorksTheSameFromAFasterFullSpeed(bool measureSpeed)
        {
            List<double> repeat(double own)
            {
                var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), 500, 3, 0.75, 2, measureSpeed);
                var speeds = new List<double>();

                for (int i = 0; i < 3; i++)
                    spots.Missed(5000, own, own);

                for (int i = 0; i < 20 && spots.Repeating; i++)
                {
                    speeds.Add(spots.Speed);
                    spots.Played(5800);
                }

                Assert.That(spots.Repeating, Is.False);
                Assert.That(spots.FullSpeed, Is.EqualTo(own));
                return speeds;
            }

            var normal = repeat(1);
            var fast = repeat(1.4);

            Assert.That(normal[0], Is.LessThan(0.95));
            Assert.That(normal.TakeLast(2), Is.All.EqualTo(1));
            Assert.That(fast.TakeLast(2), Is.All.EqualTo(1.4));
            Assert.That(fast, Is.EqualTo(normal.Select(s => s * 1.4)).Within(0.0051));
        }

        [Test]
        public void TestFullSpeedIsNoFasterThanThePlayerCameThereOrKeepsUp()
        {
            var spots = create();

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, 1.2, 1.5);

            Assert.That(spots.FullSpeed, Is.EqualTo(1.2));

            spots = create();

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, 1.5, 1.3);

            Assert.That(spots.FullSpeed, Is.EqualTo(1.3));
        }

        [TestCase(1.2, 0.5)]
        [TestCase(1, 0.5)]
        [TestCase(null, 1)]
        public void TestFullSpeedComesDownIfItStaysTooHard(double? own, double lowest)
        {
            var spots = create(clean: 2);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, own ?? 1, own);

            // Clean at every speed but full speed.
            for (int i = 0; i < 200; i++)
            {
                if (spots.Speed < spots.FullSpeed)
                    spots.Played(5800);
                else
                    spots.Missed(5000);
            }

            Assert.That(spots.Repeating);
            Assert.That(spots.FullSpeed, Is.EqualTo(lowest));
            Assert.That(spots.Speed, Is.InRange(0.5, 1));
        }

        [Test]
        public void TestGettingStuckSlowsDown()
        {
            var spots = create();

            spots.Missed(5000);
            spots.Missed(5000);

            Assert.That(spots.Missed(5000), Is.EqualTo(4500), "rewinds to before the spot");
            Assert.That(spots.Repeating);
            Assert.That(spots.Speed, Is.EqualTo(0.75));
        }

        [Test]
        public void TestMissesAllOverTheMapDoNotSlowDown()
        {
            var spots = create();

            foreach (int time in new[] { 1000, 3000, 5000, 7000, 9000, 11000 })
                Assert.That(spots.Missed(time), Is.Null);

            Assert.That(spots.Speed, Is.EqualTo(1));
        }

        [Test]
        public void TestNeighbouringMissesAreOneSpot()
        {
            var spots = create();

            spots.Missed(5000);
            spots.Missed(6000);

            Assert.That(spots.Missed(5000), Is.EqualTo(4500), "starts before the earliest");
            Assert.That(spots.Played(6400), Is.Null, "still going after the latest");
            Assert.That(spots.Played(6500), Is.EqualTo(4500));
        }

        [Test]
        public void TestSpeedsUpWithEachCleanPassThenPlaysOn()
        {
            var spots = stuckAt(5000);
            var speeds = new List<double> { spots.Speed };

            while (spots.Played(5500) is double back)
            {
                Assert.That(back, Is.EqualTo(4500));
                Assert.That(spots.Played(4600), Is.Null, "not at the end of the spot yet");
                speeds.Add(spots.Speed);
                Assert.That(speeds, Has.Count.LessThan(20));
            }

            Assert.That(speeds, Is.EqualTo(new[] { 0.75, 0.85, 0.95, 1, 1 }));
            Assert.That(spots.Repeating, Is.False);
            Assert.That(spots.Speed, Is.EqualTo(1));
        }

        [Test]
        public void TestMissAtFullSpeedStartsTheCleanPassesAgain()
        {
            var spots = stuckAt(5000, slow: 0.95);

            Assert.That(spots.Played(5500), Is.Not.Null);
            Assert.That(spots.Speed, Is.EqualTo(1));
            Assert.That(spots.Played(5500), Is.Not.Null, "one clean pass of two");
            Assert.That(spots.CleanPasses, Is.EqualTo(1));

            Assert.That(spots.Missed(5000), Is.EqualTo(4500));
            Assert.That(spots.CleanPasses, Is.Zero);
            Assert.That(spots.Speed, Is.EqualTo(1), "one miss doesn't slow it down again");

            Assert.That(spots.Played(5500), Is.Not.Null);
            Assert.That(spots.Played(5500), Is.Null);
            Assert.That(spots.Repeating, Is.False);
        }

        [Test]
        public void TestStillStuckGetsSlowerButNeverBelowHalfSpeed()
        {
            var spots = stuckAt(5000);
            var speeds = new List<double>();

            for (int i = 0; i < 30; i++)
            {
                spots.Missed(5000);
                if (speeds.LastOrDefault() != spots.Speed)
                    speeds.Add(spots.Speed);
            }

            Assert.That(speeds, Is.EqualTo(new[] { 0.75, 0.65, 0.55, 0.5 }));

            // And one clean pass is enough to get faster again, however long it was stuck for.
            spots.Played(5500);
            Assert.That(spots.Speed, Is.EqualTo(0.55));
        }

        [Test]
        public void TestLearntSpotTakesAsManyRewindsToSlowDownAgain()
        {
            var spots = stuckAt(5000, clean: 1, slow: 0.95);

            spots.Played(5500);
            spots.Played(5500);
            Assert.That(spots.Repeating, Is.False);

            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Missed(5000), Is.EqualTo(4500));
        }

        [Test]
        public void TestRewindIntoALearntSpotGoesToItsStart()
        {
            var spots = stuckAt(5000, clean: 1, slow: 0.95);

            Assert.That(spots.FromStartOfLearnt(5200), Is.EqualTo(5200), "not learnt yet");

            spots.Played(5500);
            spots.Played(5500);

            Assert.That(spots.FromStartOfLearnt(5200), Is.EqualTo(4500));
            Assert.That(spots.FromStartOfLearnt(5600), Is.EqualTo(5600), "after the spot");
            Assert.That(spots.FromStartOfLearnt(3000), Is.EqualTo(3000), "before the spot");
        }

        [Test]
        public void TestRewindFarIntoALongLearntSpotStaysWhereItIs()
        {
            var spots = create(clean: 1, slow: 0.95, objects: new List<HitObject> { new Spinner { StartTime = 4000, EndTime = 9000 }, new HitCircle { StartTime = 15000 } });

            for (int i = 0; i < 3; i++)
                spots.Missed(5000);

            spots.Played(9500);
            spots.Played(9500);

            Assert.That(spots.Repeating, Is.False);
            Assert.That(spots.FromStartOfLearnt(8000), Is.EqualTo(8000), "not back over all of it");
        }

        [Test]
        public void TestPassEndsBeforeABreak()
        {
            var spots = create(objects: new List<HitObject> { new HitCircle { StartTime = 5000 }, new HitCircle { StartTime = 20000 } },
                breaks: new BreakPeriod(5300, 19000));

            for (int i = 0; i < 3; i++)
                spots.Missed(5000);

            Assert.That(spots.Played(5299), Is.Null);
            Assert.That(spots.Played(5300), Is.Not.Null);
        }

        [Test]
        public void TestPassAtTheEndOfTheMapEndsBeforeTheResults()
        {
            var spots = stuckAt(20000);

            Assert.That(spots.Played(20100), Is.Null, "a late hit still counts");
            Assert.That(spots.Played(20300), Is.Not.Null);
        }

        [Test]
        public void TestMissInsideALongObjectRepeatsAllOfIt()
        {
            var spots = create(objects: new List<HitObject> { new HitCircle { StartTime = 1000 }, new Spinner { StartTime = 4000, EndTime = 7000 }, new HitCircle { StartTime = 12000 } });

            for (int i = 0; i < 2; i++)
                spots.Missed(6500);

            Assert.That(spots.Missed(5000), Is.EqualTo(3500));
            Assert.That(spots.Played(7400), Is.Null);
            Assert.That(spots.Played(7500), Is.EqualTo(3500));
        }
    }
}
