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
                Assert.That(speed.Speed, Is.GreaterThanOrEqualTo(before), "a hit never slows down");
                jump = Math.Max(jump, speed.Speed / before);
                speeds.Add(speed.Speed);
                i++;
            }

            return (speeds.Skip(count / 2).Average(), misses, jump);
        }

        [Test]
        public void TestStartsAtNormalSpeed()
        {
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses).Speed, Is.EqualTo(1));
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 0.7).Speed, Is.EqualTo(1));
        }

        [Test]
        public void TestStartsAtTheSpeedOfTheLastPlay()
        {
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 1.8).Speed, Is.EqualTo(1.8));
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 0.7, 1.35).Speed, Is.EqualTo(1.35), "what was kept up says more than how it ended");
        }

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

            // However long it goes well after that.
            hit(speed, 70, 900);
            Assert.That(speed.Speed, Is.EqualTo(kept).Within(0.0051));
            Assert.That(speed.AtTopSpeed, Is.True);
            Assert.That(speed.KeptUp, Is.EqualTo(kept).Within(0.0051));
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

            speed.Learnt(1.4);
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
            var speed = new MeasuredMapSpeed(notes(1000), between_misses, 0.9, 1.3);
            Assert.That(speed.Speed, Is.EqualTo(1.3));
            Assert.That(speed.KeptUp, Is.EqualTo(1.3));

            hit(speed, 0, 500);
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

        [Test]
        public void TestHardMapStaysAtNormalSpeed()
        {
            Assert.That(play(0.8, 300).average, Is.EqualTo(1).Within(0.01));
        }

        [Test]
        public void TestNeverBelowNormalSpeed()
        {
            var speed = new MeasuredMapSpeed(notes(500), between_misses);

            for (int i = 0; i < 40; i++)
                speed.Missed(1000 + i * 2000);

            Assert.That(speed.Speed, Is.EqualTo(1));
            Assert.That(speed.Estimate, Is.LessThan(0.8));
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
