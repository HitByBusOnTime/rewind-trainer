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
    [DefaultFloatingPointTolerance(0.0051)]
    public class HardPlacesTest
    {
        private const int count = 400;
        private const double interval = 200;

        private static readonly double[] starts = Enumerable.Range(0, count).Select(i => 1000 + i * interval).ToArray();

        /// <summary>
        /// A play of the whole map at one speed, with the notes that were missed.
        /// </summary>
        private static EarlierPlay play(double speed, double usual, params int[] missed)
        {
            var play = new EarlierPlay { PlayerSpeed = usual };
            play.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Speed, starts[0], speed));

            foreach (int note in missed)
                play.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Miss, starts[note], speed));

            play.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.End, starts[^1]));
            return play;
        }

        private static HardPlaces places(params EarlierPlay[] plays) => new HardPlaces(starts, starts.Select(_ => 1d).ToArray(), plays, mostChange: _ => 0.02);

        [Test]
        public void TestNothingKnown()
        {
            Assert.That(places().Places, Is.Empty);
            Assert.That(Enumerable.Range(0, count).Select(places().SpeedAt), Is.All.EqualTo(1));
            Assert.That(new HardPlaces(Array.Empty<double>(), Array.Empty<double>()).SpeedAt(0), Is.EqualTo(1));
        }

        /// <summary>
        /// Someone who keeps missing the same note while the rest goes as it should. The speed doesn't matter, only that it was their own.
        /// </summary>
        [TestCase(0.8)]
        [TestCase(1.4)]
        public void TestSamePlaceMissedEveryTime(double speed)
        {
            var hard = places(Enumerable.Range(0, 5).Select(i => play(speed, speed, 30 + i * 37, 200, 260 + i * 23)).ToArray());

            var place = hard.Places.Single();
            Assert.That((place.start, place.end), Is.EqualTo((starts[200], starts[200])).Using<(double, double)>((a, b) => Math.Abs(a.Item1 - b.Item1) <= 800 && Math.Abs(a.Item2 - b.Item2) <= 800));
            Assert.That(hard.HardnessOf(200), Is.InRange(0.7, 0.87));
            Assert.That(place.share, Is.EqualTo(Math.Sqrt(hard.HardnessOf(200))).Within(0.0001), "still harder than the rest");
            Assert.That(hard.Includes(starts[200]));
            Assert.That(hard.Includes(starts[100]), Is.False);

            // On the way there it goes down a little with each note, and it soon goes back up after it.
            for (int i = 1; i < count; i++)
                Assert.That(hard.SpeedAt(i) / hard.SpeedAt(i - 1), Is.InRange(0.98, 1.0301));

            Assert.That(hard.SpeedAt(200), Is.EqualTo(place.share));
            Assert.That(hard.SpeedAt(170), Is.EqualTo(1));
            Assert.That(hard.SpeedAt(220), Is.EqualTo(1));
        }

        /// <summary>
        /// The passage is missed every time, each time somewhere else.
        /// </summary>
        [Test]
        public void TestPassageMissedSomewhereElseEachTime()
        {
            var hard = places(Enumerable.Range(0, 6).Select(i => play(1, 1, 200 + i * 2, 202 + (i * 5) % 12)).ToArray());

            Assert.That(hard.Places.Any(p => p.start <= starts[206] && p.end >= starts[204]));
            Assert.That(hard.HardnessOf(100), Is.EqualTo(1));
        }

        [Test]
        public void TestMissesEverywhereSayLittle()
        {
            var random = new Random(1);

            // Thirteen misses in 400 notes is how often they should be.
            var hard = places(Enumerable.Range(0, 8).Select(_ => play(1, 1, Enumerable.Range(0, 13).Select(_ => random.Next(count)).Distinct().Order().ToArray())).ToArray());

            Assert.That(Enumerable.Range(0, count).Average(hard.SpeedAt), Is.GreaterThan(0.95));
            Assert.That(Enumerable.Range(0, count).Min(hard.SpeedAt), Is.GreaterThan(0.88));
        }

        /// <summary>
        /// A place that's hit at its slower speed goes faster again with each play.
        /// </summary>
        [Test]
        public void TestGetsFasterOnceItsHit()
        {
            var plays = Enumerable.Range(0, 3).Select(_ => play(1, 1, 200)).ToList();
            double last = places(plays.ToArray()).HardnessOf(200);

            Assert.That(last, Is.LessThan(0.9));

            for (int i = 0; i < 8; i++)
            {
                // As fast as it was slowed down to.
                plays.Add(play(Math.Sqrt(last), 1));
                double now = places(plays.ToArray()).HardnessOf(200);
                Assert.That(now, Is.GreaterThanOrEqualTo(last - 0.0001));
                last = now;
            }

            Assert.That(last, Is.GreaterThan(0.93));
        }

        [Test]
        public void TestTriesAtAStuckSpotCount()
        {
            EarlierPlay stuck(bool hard)
            {
                var p = play(1, 1);
                p.Events.Insert(1, new EarlierPlay.Event(EarlierPlay.EventType.Miss, starts[205], 1));
                p.Events.Insert(2, new EarlierPlay.Event(EarlierPlay.EventType.Spot, starts[200], End: starts[208]));

                for (int i = 0; i < 12; i++)
                    p.Events.Insert(3 + i, new EarlierPlay.Event(hard ? EarlierPlay.EventType.Miss : EarlierPlay.EventType.Clean, starts[205], hard ? 0.8 : 1));

                p.Events.Insert(15, new EarlierPlay.Event(EarlierPlay.EventType.Learnt, starts[208], hard ? 0.75 : 1));
                return p;
            }

            Assert.That(places(stuck(true)).HardnessOf(205), Is.LessThan(0.85));
            Assert.That(places(stuck(false)).HardnessOf(205), Is.EqualTo(1));
        }

        [Test]
        public void TestFastestPlayedIsFromThisPlay()
        {
            var speed = new MeasuredMapSpeed(starts.Select(s => new HitObject { StartTime = s }).ToList(), 30, 1.4, expectedFor: _ => 1.2);
            Assert.That(speed.FastestPlayed, Is.Null);
            double start = speed.Speed;

            // Too few in a row yet: how it went so far.
            speed.Hit(starts[0]);
            Assert.That(speed.FastestPlayed, Is.EqualTo(start).Within(0.001));

            for (int i = 1; i < 40; i++)
                speed.Hit(starts[i]);

            double best = speed.FastestPlayed!.Value;
            Assert.That(best, Is.InRange(1.2, speed.Speed));

            // Slower after it doesn't take it away.
            for (int i = 40; i < 60; i++)
                speed.Missed(starts[i]);

            for (int i = 60; i < 120; i++)
                speed.Hit(starts[i]);

            Assert.That(speed.FastestPlayed, Is.GreaterThanOrEqualTo(best));
        }

        [Test]
        public void TestMapSlowsDownForItAndGoesOn()
        {
            // A miss now and then, always somewhere else, and one that's always there.
            EarlierPlay[] plays(params int[] always) => Enumerable.Range(0, 5).Select(i => play(1.2, 1.2, Enumerable.Range(0, 12).Select(k => 5 + i * 6 + k * 33).Where(n => n < 180 || n > 220).Concat(always).Order().ToArray())).ToArray();

            var earlier = plays(200);
            var objects = starts.Select(s => new HitObject { StartTime = s }).ToList();
            var speed = new MeasuredMapSpeed(objects, 30, 1.2, earlier);
            var without = new MeasuredMapSpeed(objects, 30, 1.2, plays());
            var speeds = new List<double>();

            foreach (double start in starts)
            {
                speeds.Add(speed.Speed);
                speed.Hit(start);
                without.Hit(start);
            }

            Assert.That(speeds[0], Is.InRange(1.05, 1.2));
            Assert.That(speeds[200], Is.LessThan(speeds[180] * 0.95));
            Assert.That(speeds[230], Is.GreaterThanOrEqualTo(speeds[180]));

            // Never by more than throws the player off.
            for (int i = 1; i < speeds.Count; i++)
                Assert.That(Math.Abs(Math.Log(speeds[i] / speeds[i - 1])), Is.LessThanOrEqualTo(SteadyTiming.MostChange(null, (starts[i] - starts[i - 1]) / speeds[i - 1]) + 0.001));

            // It isn't held against them.
            Assert.That(speed.KeptUp, Is.EqualTo(without.KeptUp).Within(6).Percent);
            Assert.That(speed.UsualSpeed, Is.EqualTo(without.UsualSpeed).Within(6).Percent);
            Assert.That(speed.Estimate, Is.EqualTo(without.Estimate).Within(without.Estimate * 0.06));

            // But the score only counts what it really played at.
            Assert.That(speed.FastestPlayed, Is.LessThanOrEqualTo(speeds.Max()));

            Assert.That(speed.IsHardPlace(starts[200]));
            Assert.That(without.IsHardPlace(starts[200]), Is.False);
        }
    }
}
