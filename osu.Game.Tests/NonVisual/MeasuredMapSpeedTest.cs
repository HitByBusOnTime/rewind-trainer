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
                    speed.Missed();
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
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, 1.8).Speed, Is.EqualTo(1));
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

            Assert.That(average, Is.EqualTo(real).Within(real * 0.08));
            Assert.That(misses, Is.GreaterThan(5));
            Assert.That(jump, Is.LessThan(1.021), "the music doesn't lurch");
        }

        [Test]
        public void TestHardMapStaysAtNormalSpeed()
        {
            Assert.That(play(0.8, 300).average, Is.EqualTo(1).Within(0.01));
        }

        [Test]
        public void TestNeverBelowNormalSpeed()
        {
            var speed = new MeasuredMapSpeed(notes(50), between_misses);

            for (int i = 0; i < 40; i++)
                speed.Missed();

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
            single.Missed();

            Assert.That(single.Speed, Is.EqualTo(1).Within(0.01));
        }
    }
}
