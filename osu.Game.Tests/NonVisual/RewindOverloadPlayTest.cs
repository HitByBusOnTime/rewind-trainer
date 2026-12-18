// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps.Timing;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Whole plays with <see cref="MeasuredMapSpeed"/> and <see cref="StuckSpots"/> working together, by made-up players.
    /// </summary>
    [TestFixture]
    public class RewindOverloadPlayTest
    {
        private const double interval = 200;

        private class Play
        {
            public double Minutes;
            public int Rewinds;
            public int Spots;
            public double LongestSpot;
            public double? KeptUp;
            public readonly List<double> MapSpeeds = new List<double>();
            public readonly List<double> SpotSpeeds = new List<double>();
            public readonly List<(double full, double next)> Learnt = new List<(double full, double next)>();
        }

        /// <param name="limit">The speed at which the player misses once in thirty notes.</param>
        /// <param name="hardSpot">How much harder, as a speed, ten notes in the middle are.</param>
        /// <param name="keptUp">What they kept up last time.</param>
        /// <param name="seed">For the luck.</param>
        /// <param name="uneven">How much parts of the map differ.</param>
        private static Play play(double limit, double hardSpot, double? keptUp, int seed, double uneven = 0)
        {
            const int count = 400;
            var random = new Random(seed);
            var objects = Enumerable.Range(0, count).Select(i => new HitObject { StartTime = 2000 + i * interval }).ToList();
            double[] parts = Enumerable.Range(0, count / 25 + 1).Select(_ => Math.Exp(uneven * (random.NextDouble() + random.NextDouble() + random.NextDouble() - 1.5) * 2)).ToArray();
            double[] ability = Enumerable.Range(0, count).Select(i => limit * parts[i / 25] / (i >= 200 && i < 210 ? hardSpot : 1)).ToArray();

            var map = new MeasuredMapSpeed(objects, 30, keptUp, expectedFor: _ => keptUp * 1.1);
            var spots = new StuckSpots(objects, Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 5, 0.75, 2, true);
            var result = new Play();
            double spotStarted = 0;

            for (int i = 0; i < count && result.Minutes < 60;)
            {
                double speed = spots.Repeating ? spots.Speed : map.Speed;
                (spots.Repeating ? result.SpotSpeeds : result.MapSpeeds).Add(speed);
                result.Minutes += interval / speed / 60000;

                bool missed = random.NextDouble() < 1 - Math.Exp(-Math.Exp(Math.Log(speed / ability[i]) / 0.12) / 30);

                // Practice helps.
                ability[i] *= 1.004;

                if (missed)
                {
                    bool repeating = spots.Repeating;
                    double? target = spots.Missed(objects[i].StartTime, speed, map.Speed);

                    if (!repeating)
                        map.Missed(objects[i].StartTime);

                    if (spots.Repeating && !repeating)
                    {
                        result.Spots++;
                        spotStarted = result.Minutes;
                    }

                    back(target ?? objects[i].StartTime - 500 * Math.Max(1, speed));
                    result.Rewinds++;
                    continue;
                }

                if (!spots.Repeating)
                    map.Hit(objects[i].StartTime);

                i++;

                if (!spots.Repeating)
                    continue;

                double? again = spots.Played(2000 + i * interval);

                if (again != null)
                    back(again.Value);
                else if (!spots.Repeating)
                {
                    map.Learnt(spots.FullSpeed);
                    result.Learnt.Add((spots.FullSpeed, map.Speed));
                    result.LongestSpot = Math.Max(result.LongestSpot, result.Minutes - spotStarted);
                }

                void back(double time)
                {
                    spots.Landed(time);
                    i = Math.Max(0, (int)Math.Ceiling((time - 2000) / interval));
                    result.Minutes += 1.25 / 60;
                }
            }

            result.KeptUp = map.KeptUp;
            return result;
        }

        private static List<Play> plays(double limit, double hardSpot, double? keptUp, double uneven = 0) => Enumerable.Range(0, 60).Select(seed => play(limit, hardSpot, keptUp, seed, uneven)).ToList();

        /// <summary>
        /// Someone who plays the map at 140% gets a spot that's too hard slower, and then back up to 140%. The rest of the map stays fast.
        /// </summary>
        [TestCase(0.7, 0.7)]
        [TestCase(1, 1)]
        [TestCase(1.4, 1.4)]
        [TestCase(2, 2)]
        public void TestHardSpotGoesBackUpToTheirOwnSpeed(double limit, double keptUp)
        {
            var all = plays(limit, 1.5, keptUp);
            var learnt = all.SelectMany(p => p.Learnt).ToList();

            Assert.That(learnt, Has.Count.GreaterThan(40));
            Assert.That(learnt.Average(l => l.full), Is.InRange(limit * 0.76, limit * 1.05));
            Assert.That(learnt.Select(l => l.next - l.full), Is.All.EqualTo(0).Within(0.011), "the map goes on as fast as the spot was learnt");

            Assert.That(all.Average(p => p.MapSpeeds.Average()), Is.InRange(limit * 0.93, limit * 1.08));
            Assert.That(all.Where(p => p.Spots > 0).Average(p => p.SpotSpeeds.Min()), Is.LessThan(limit * 0.92));
        }

        /// <summary>
        /// Having played it much faster another day doesn't keep anyone at a spot forever.
        /// </summary>
        [Test]
        public void TestNotKeptAtASpeedThatsTooFast()
        {
            var all = plays(1.2, 1.3, 1.6);

            Assert.That(all.Average(p => p.Minutes), Is.LessThan(8));
            Assert.That(all.Max(p => p.Minutes), Is.LessThan(20));
            Assert.That(all.Average(p => p.KeptUp), Is.InRange(1.1, 1.4));
        }

        [Test]
        public void TestFirstPlayAndUnevenMaps()
        {
            foreach (var p in plays(1.4, 1.3, null, 0.15))
                Assert.That(p.Minutes, Is.LessThan(45));
        }
    }
}
