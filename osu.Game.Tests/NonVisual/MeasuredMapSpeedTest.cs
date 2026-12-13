// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class MeasuredMapSpeedTest
    {
        private const int between_misses = 30;

        private static List<HitObject> notes(int count, double interval = 200) => Enumerable.Range(0, count).Select(i => new HitObject { StartTime = 1000 + i * interval }).ToList();

        /// <summary>
        /// Plays a map as someone who misses once in thirty notes at <paramref name="real"/> speed, trying again after each miss.
        /// </summary>
        private static (double average, int misses, double fastestJump) play(double real, int count, double? earlier = null, double steepness = 0.12)
        {
            var objects = notes(count);
            var speed = new MeasuredMapSpeed(objects, between_misses, earlier);
            var random = new Random(5);
            var speeds = new List<double>();
            int misses = 0;
            double jump = 0;

            for (int i = 0; i < count;)
            {
                double before = speed.Speed;
                double missesPerNote = Math.Exp(Math.Log(before / real) / steepness) / between_misses;

                if (random.NextDouble() < 1 - Math.Exp(-missesPerNote))
                {
                    speed.Missed(objects[i].StartTime);
                    Assert.That(speed.Speed, Is.LessThanOrEqualTo(before), "a miss never speeds up");
                    misses++;
                    continue;
                }

                speed.Hit(objects[i].StartTime);
                jump = Math.Max(jump, Math.Max(speed.Speed / before, before / speed.Speed));
                speeds.Add(speed.Speed);
                i++;
            }

            return (speeds.Skip(count / 2).Average(), misses, jump);
        }

        [Test]
        public void TestStartsAtNormalSpeed()
        {
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses).Speed, Is.EqualTo(1));
        }

        [Test]
        public void TestStartsAtTheSpeedOfTheLastPlay()
        {
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 1.8).Speed, Is.EqualTo(1.8));
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 0.7).Speed, Is.EqualTo(0.7), "also slower than normal");
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 0.7, 1.35).Speed, Is.EqualTo(0.7), "one easy part doesn't make the map easy");
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 1.9, 1.35).Speed, Is.EqualTo(1.35), "never faster than was kept up");
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 0.2).Speed, Is.EqualTo(0.5));
        }

        [TestCase(0.6, 0.12)]
        [TestCase(0.8, 0.12)]
        [TestCase(0.8, 0.08)]
        [TestCase(1, 0.12)]
        [TestCase(1.2, 0.12)]
        [TestCase(1.5, 0.12)]
        [TestCase(1.5, 0.08)]
        [TestCase(2, 0.12)]
        [TestCase(3.1, 0.12)]
        [TestCase(5, 0.12)]
        public void TestFindsHowFastThePlayerIs(double real, double steepness)
        {
            var (average, misses, jump) = play(real, 800, steepness: steepness);

            // A little under it, as the top speed is one they kept up.
            Assert.That(average, Is.InRange(real * 0.8, real * 1.08));
            Assert.That(misses, Is.GreaterThan(5));
            Assert.That(jump, Is.LessThan(1.021), "the music doesn't lurch");
        }

        private static MeasuredMapSpeed hit(MeasuredMapSpeed speed, int from, int count)
        {
            for (int i = from; i < from + count; i++)
                speed.Hit(1000 + i * 200);

            return speed;
        }

        [Test]
        public void TestStopsAtTheSpeedKeptUp()
        {
            var speed = hit(new MeasuredMapSpeed(notes(1000), between_misses), 0, 60);
            double kept = speed.KeptUp!.Value;

            Assert.That(kept, Is.InRange(1.1, speed.Speed));
            Assert.That(speed.AtTopSpeed, Is.False);

            speed.Missed(1000 + 60 * 200);
            hit(speed, 60, 10);
            speed.Missed(1000 + 70 * 200);

            hit(speed, 70, 85);
            Assert.That(speed.Speed, Is.EqualTo(kept).Within(0.0051));
            Assert.That(speed.AtTopSpeed, Is.True);
            Assert.That(speed.KeptUp, Is.EqualTo(kept).Within(0.0051));
        }

        /// <summary>
        /// The top speed may come from a part that was harder than the rest, so ninety notes in a row at it raise it a little. A miss starts that over.
        /// </summary>
        [Test]
        public void TestLongRunRaisesTheTopSpeedALittle()
        {
            var speed = hit(new MeasuredMapSpeed(notes(1000), between_misses), 0, 60);
            speed.Missed(1000 + 60 * 200);
            hit(speed, 60, 10);
            speed.Missed(1000 + 70 * 200);
            hit(speed, 70, 50);

            double top = speed.Speed;
            Assert.That(speed.AtTopSpeed, Is.True);

            speed.Missed(1000 + 120 * 200);
            hit(speed, 120, 85);
            Assert.That(speed.Speed, Is.LessThanOrEqualTo(top));

            hit(speed, 205, 60);
            Assert.That(speed.Speed, Is.EqualTo(top * 1.05).Within(0.011));
        }

        [Test]
        public void TestOneMissOrTheSameNoteAgainDoesntSetTheTopSpeed()
        {
            var speed = hit(new MeasuredMapSpeed(notes(1000), between_misses), 0, 60);
            double kept = speed.KeptUp!.Value;

            for (int i = 0; i < 3; i++)
                speed.Missed(1000 + 60 * 200);

            hit(speed, 60, 300);
            Assert.That(speed.Speed, Is.GreaterThan(kept + 0.1));
        }

        [Test]
        public void TestOneHardSpotDoesntSlowTheMapDownOverAndOver()
        {
            var speed = new MeasuredMapSpeed(notes(1000), between_misses, 1.4, 1.4);
            hit(speed, 0, 40);

            double before = speed.Speed;
            speed.Missed(1000 + 40 * 200);

            double after = speed.Speed;
            Assert.That(after, Is.InRange(1.3, before - 0.01));

            // The same note, one a little before it and one a little after.
            speed.Missed(1000 + 40 * 200);
            speed.Missed(1000 + 38 * 200);
            hit(speed, 40, 2);
            speed.Missed(1000 + 42 * 200);
            Assert.That(speed.Speed, Is.GreaterThanOrEqualTo(after));

            speed.Learnt(1.4, 5);
            Assert.That(speed.Speed, Is.EqualTo(1.4));
        }

        [Test]
        public void TestNotKeptUpForLongEnough()
        {
            var speed = new MeasuredMapSpeed(notes(1000), between_misses);

            for (int i = 0; i < 5; i++)
            {
                hit(speed, i * 20, 20);
                speed.Missed(1000 + (i + 1) * 20 * 200);
            }

            Assert.That(speed.KeptUp, Is.Null);
            Assert.That(speed.AtTopSpeed, Is.False);
        }

        [Test]
        public void TestNextPlayCanBeatTheTopSpeedByALittle()
        {
            var speed = new MeasuredMapSpeed(notes(1000), between_misses, 1.25, 1.3);
            Assert.That(speed.Speed, Is.EqualTo(1.25));
            Assert.That(speed.KeptUp, Is.EqualTo(1.3));

            hit(speed, 0, 90);
            Assert.That(speed.Speed, Is.EqualTo(1.43));
            Assert.That(speed.AtTopSpeed, Is.True);
            Assert.That(speed.KeptUp, Is.EqualTo(1.43).Within(0.001));
        }

        [Test]
        public void TestWorseDayLowersTheTopSpeed()
        {
            var speed = new MeasuredMapSpeed(notes(1000), between_misses, 1.8, 1.8);

            // Too fast today.
            for (int i = 0; i < 8; i++)
                speed.Missed(1000 + i * 10 * 200);

            hit(speed, 80, 35);
            speed.Missed(1000 + 115 * 200);
            speed.Missed(1000 + 125 * 200);

            Assert.That(speed.KeptUp, Is.LessThan(1.6));
            hit(speed, 126, 300);
            Assert.That(speed.Speed, Is.EqualTo(speed.KeptUp).Within(0.0051));
        }

        /// <summary>
        /// Normal speed is nothing special: everything goes the same from 70% as from 140%.
        /// </summary>
        [Test]
        public void TestSameAtEverySpeed()
        {
            List<double> speeds(double start)
            {
                var speed = new MeasuredMapSpeed(notes(1000), between_misses, start, start);
                var all = new List<double>();

                for (int i = 0; i < 300; i++)
                {
                    if (i % 45 == 44)
                        speed.Missed(1000 + i * 200);

                    speed.Timed(1000 + i * 200, i % 7 * 5 + (i % 50 > 40 ? i % 2 * 60 : 0));
                    speed.Hit(1000 + i * 200);
                    all.Add(speed.Speed / start);
                }

                return all;
            }

            Assert.That(speeds(0.7), Is.EqualTo(speeds(1.4)).Within(0.02));
            Assert.That(speeds(1), Is.EqualTo(speeds(1.4)).Within(0.02));
        }

        [Test]
        public void TestSlowsDownALittleAtATimeButNeverUnderHalfSpeed()
        {
            var speed = new MeasuredMapSpeed(notes(500), between_misses);

            for (int i = 0; i < 40; i++)
            {
                double before = speed.Speed;
                speed.Missed(1000 + i * 2000);
                Assert.That(speed.Speed, Is.InRange(before * 0.94, before));
            }

            Assert.That(speed.Speed, Is.EqualTo(0.5));
        }

        /// <summary>
        /// Timing gets less steady before notes are missed, so that's enough to slow down.
        /// </summary>
        [Test]
        public void TestShakyTimingSlowsDownWithoutAMiss()
        {
            var steady = new MeasuredMapSpeed(notes(500), between_misses, 1, 1);
            var shaky = new MeasuredMapSpeed(notes(500), between_misses, 1, 1);
            var random = new Random(3);

            for (int i = 0; i < 100; i++)
            {
                double time = 1000 + i * 200;
                double offset = (random.NextDouble() + random.NextDouble() + random.NextDouble() - 1.5) * 30;

                steady.Timed(time, offset);
                shaky.Timed(time, i < 70 ? offset : offset * 3);
                steady.Hit(time);
                shaky.Hit(time);

                if (i == 69)
                    Assert.That(shaky.Speed, Is.EqualTo(steady.Speed));
            }

            Assert.That(shaky.Estimate, Is.LessThan(steady.Estimate * 0.9));
            Assert.That(shaky.Speed, Is.LessThan(steady.Speed));
        }

        [Test]
        public void TestChordIsTimedOnce()
        {
            var single = new MeasuredMapSpeed(notes(500), between_misses);
            var chord = new MeasuredMapSpeed(notes(500), between_misses);

            for (int i = 0; i < 60; i++)
            {
                double offset = i > 40 && i % 3 == 0 ? 80 : i % 5 * 4;
                single.Timed(1000 + i * 200, offset);

                for (int n = 0; n < 4; n++)
                    chord.Timed(1000 + i * 200, offset);

                // The end of a long note isn't the start of anything.
                chord.Timed(1000 + i * 200 + 50, 150);
            }

            Assert.That(chord.Estimate, Is.EqualTo(single.Estimate));
        }

        [Test]
        public void TestEarlierPlayIsRemembered()
        {
            var objects = notes(60);
            var slower = new MeasuredMapSpeed(objects, between_misses, 1.05);
            var faster = new MeasuredMapSpeed(objects, between_misses, 1.6);

            foreach (var note in objects.Take(25))
            {
                slower.Hit(note.StartTime);
                faster.Hit(note.StartTime);
            }

            Assert.That(faster.Estimate, Is.GreaterThan(slower.Estimate + 0.1));
            Assert.That(faster.Speed, Is.GreaterThan(slower.Speed));
        }

        [Test]
        public void TestOnlyNewGroundCounts()
        {
            var objects = notes(60);
            var speed = new MeasuredMapSpeed(objects, between_misses);

            foreach (var note in objects.Take(20))
                speed.Hit(note.StartTime);

            double before = speed.Speed;

            for (int i = 0; i < 10; i++)
                speed.Hit(objects[18].StartTime);

            Assert.That(speed.Speed, Is.EqualTo(before));
        }

        [Test]
        public void TestChordCountsOnce()
        {
            var singles = notes(30);
            var chords = singles.SelectMany(n => Enumerable.Range(0, 4).Select(_ => new HitObject { StartTime = n.StartTime })).ToList();

            var single = new MeasuredMapSpeed(singles, between_misses);
            var chord = new MeasuredMapSpeed(chords, between_misses);

            foreach (var note in singles)
                single.Hit(note.StartTime);

            foreach (var note in chords)
                chord.Hit(note.StartTime);

            Assert.That(chord.Speed, Is.EqualTo(single.Speed));
        }

        [Test]
        public void TestSlowNotesSayLess()
        {
            // Thirty notes far apart, in a map which is mostly fast.
            var objects = notes(30, 2000).Concat(Enumerable.Range(0, 100).Select(i => new HitObject { StartTime = 100000 + i * 150 })).ToList();
            var slow = new MeasuredMapSpeed(objects, between_misses);
            var fast = new MeasuredMapSpeed(objects, between_misses);

            foreach (var note in objects.Take(30))
                slow.Hit(note.StartTime);

            foreach (var note in objects.Skip(30).Take(30))
                fast.Hit(note.StartTime);

            Assert.That(slow.Estimate, Is.LessThan(fast.Estimate - 0.05));
        }

        [Test]
        public void TestEmptyAndSingleNoteMaps()
        {
            Assert.That(new MeasuredMapSpeed(notes(0), between_misses).Interval, Is.Null);

            var single = new MeasuredMapSpeed(notes(1), between_misses);
            single.Hit(1000);
            single.Missed(1000);

            Assert.That(single.Speed, Is.EqualTo(1).Within(0.0151));
        }
    }
}
