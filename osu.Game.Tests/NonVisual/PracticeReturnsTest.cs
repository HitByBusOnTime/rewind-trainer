// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// The first time the player comes back to what they learnt in an earlier play: half of those places are no faster than they were learnt at, once
    /// (<see cref="PracticeHistory.FirstReturns"/>, <see cref="MeasuredMapSpeed.Returns"/>).
    /// </summary>
    [TestFixture]
    public class PracticeReturnsTest
    {
        private readonly List<string> lines = new List<string>();

        [SetUp]
        public void SetUp() => lines.Clear();

        private void add(object line) => lines.Add(JsonConvert.SerializeObject(line));

        /// <param name="reached">How far it got.</param>
        /// <param name="learnt">Where a spot was learnt, and at what speed.</param>
        private void play(double reached, params (double start, double end, double speed)[] learnt) => play(reached, false, "map", null, learnt);

        private void play(double reached, bool left, string map, object[]? parts, params (double start, double end, double speed)[] learnt)
        {
            string id = $"p{lines.Count}";

            add(new { t = "play", v = 26, id, at = "2026-01-01T12:00:00Z", ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } }, map, title = "song [hard]", start = 0, end = 60000, parts });

            foreach (var (start, end, speed) in learnt)
            {
                add(new { t = "rewind", id, missed = start + 100, speed = 1, first = true });
                add(new { t = "section", id, start, end });
                add(new { t = "clean", id, from = start, speed = speed / 2, next = (double?)speed });
                add(new { t = "clean", id, from = start, speed, next = (double?)null });

                if (left)
                    add(new { t = "left", id, start, end });
            }

            add(new { t = "end", id, reached, finished = true });
        }

        private IReadOnlyList<(double start, double end, double speed)> returns(string map = "map", IReadOnlyList<PracticePart>? parts = null)
            => PracticeHistory.FirstReturns(lines, map, "osu", new[] { "RO" }, parts: parts);

        [Test]
        public void TestLearntInTheLastPlay()
        {
            play(60000, (5000, 7000, 0.6), (20000, 21000, 0.9));
            Assert.That(returns(), Is.EqualTo(new[] { (5000d, 7000d, 0.6), (20000d, 21000d, 0.9) }));
        }

        [Test]
        public void TestOnlyTheFirstTimeItsComeBackTo()
        {
            play(60000, (5000, 7000, 0.6), (20000, 21000, 0.9));

            // It didn't get to the second one.
            play(10000);
            Assert.That(returns(), Is.EqualTo(new[] { (20000d, 21000d, 0.9) }));

            // Learnt once more doesn't make it the first time again.
            play(60000, (5200, 7100, 0.8));
            Assert.That(returns(), Is.Empty);
        }

        [Test]
        public void TestNotWhatWasOnlyEnoughForThen()
        {
            play(60000, true, "map", null, (5000, 7000, 0.6));
            Assert.That(returns(), Is.Empty);
        }

        [Test]
        public void TestLearntInAPracticeMap()
        {
            play(60000, false, "practice", new object[] { new { map = "map", start = 5000, end = 8000, at = 1000 } }, (1000, 3000, 0.7));
            Assert.That(returns(), Is.EqualTo(new[] { (5000d, 7000d, 0.7) }));
        }

        private static MeasuredMapSpeed speed(params (double start, double end, double speed)[] returns)
        {
            var objects = Enumerable.Range(0, 100).Select(i => new HitObject { StartTime = 1000 + i * 200 }).ToList();
            return new MeasuredMapSpeed(objects, 30, expectedFor: _ => 1.2) { Returns = returns };
        }

        private static double[] playAll(MeasuredMapSpeed map) => Enumerable.Range(0, 100).Select(i =>
        {
            double here = map.Speed;
            map.Hit(1000 + i * 200);
            return here;
        }).ToArray();

        /// <summary>
        /// At the speed it was learnt at, slowing down before it bit by bit, and back up after it the same way.
        /// </summary>
        [Test]
        public void TestNoFasterThanItWasLearntAt()
        {
            double[] usual = playAll(speed());
            double[] here = playAll(speed((1000 + 50 * 200, 1000 + 60 * 200, 0.7)));

            Assert.That(usual[50..61], Has.All.GreaterThan(0.9));
            Assert.That(here[50..61], Has.All.LessThanOrEqualTo(0.7 + 1e-9));
            Assert.That(here[50], Is.EqualTo(0.7).Within(0.01));
            Assert.That(here[..20], Is.EqualTo(usual[..20]).Within(0.001), "far before it");
            Assert.That(here[99], Is.GreaterThan(0.85), "well after it");
            Assert.That(here.Zip(here.Skip(1)).Max(p => p.First / p.Second), Is.LessThan(1.15), "never all at once");
            Assert.That(here[61..].Zip(here[62..]).Max(p => p.Second / p.First), Is.LessThan(1.15), "never all at once");
        }

        [Test]
        public void TestStartsAtItWhenItsFirst() => Assert.That(speed((1000, 3000, 0.5)).Speed, Is.EqualTo(0.5).Within(1e-9));

        /// <summary>
        /// A rewind back into it after it was passed is like any other.
        /// </summary>
        [Test]
        public void TestOnlyUntilItsPassed()
        {
            var map = speed((1000, 3000, 0.5));

            for (int i = 0; i < 60; i++)
                map.Hit(1000 + i * 200);

            map.Missed(1000 + 60 * 200);
            double before = map.Speed;
            map.Missed(2000);
            Assert.That(map.Speed, Is.EqualTo(before));
            Assert.That(before, Is.GreaterThan(0.6));
        }

        /// <summary>
        /// Never faster for it: someone who plays slower than that today plays at their own speed.
        /// </summary>
        [Test]
        public void TestNeverFaster() => Assert.That(playAll(speed((1000 + 50 * 200, 1000 + 60 * 200, 3))), Is.EqualTo(playAll(speed())));
    }
}
