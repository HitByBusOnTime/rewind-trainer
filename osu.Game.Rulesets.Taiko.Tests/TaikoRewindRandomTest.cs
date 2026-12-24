// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;

namespace osu.Game.Rulesets.Taiko.Tests
{
    [TestFixture]
    public class TaikoRewindRandomTest
    {
        [Test]
        public void TestColoursChangeAsOften()
        {
            var random = new Random(1);
            var layouts = new HashSet<string>();

            // Slow notes, a fast stream, and slow ones again.
            double[] gaps = { 0, 400, 400, 100, 100, 100, 100, 100, 100, 400, 400, 400 };
            double[] times = gaps.Select((_, i) => gaps.Take(i + 1).Sum()).ToArray();
            HitType[] map = "ddkdkkddkddk".Select(c => c == 'd' ? HitType.Centre : HitType.Rim).ToArray();
            HitType[] now = map;

            for (int i = 0; i < 100; i++)
            {
                var next = TaikoModRewindRandom.Find(map.Select((c, n) => (c, now[n], times[n])).ToArray(), random);

                Assert.That(changes(next, 100), Is.EqualTo(changes(map, 100)));
                Assert.That(changes(next, 400), Is.EqualTo(changes(map, 400)));
                Assert.That(next.Where((c, n) => c != now[n]).Count(), Is.GreaterThanOrEqualTo(map.Length / 2));

                now = next;
                layouts.Add(string.Concat(next.Select(c => c == HitType.Centre ? 'd' : 'k')));
            }

            Assert.That(layouts, Has.Count.GreaterThan(50));

            int changes(HitType[] colours, double gap) => Enumerable.Range(1, colours.Length - 1).Count(n => gaps[n] == gap && colours[n] != colours[n - 1]);
        }

        [Test]
        public void TestOneColourAndOneNote()
        {
            var random = new Random(2);

            Assert.That(TaikoModRewindRandom.Find(new[] { (HitType.Rim, HitType.Rim, 1000.0) }, random), Is.EqualTo(new[] { HitType.Centre }));
            Assert.That(TaikoModRewindRandom.Find(Enumerable.Range(0, 5).Select(i => (HitType.Rim, HitType.Rim, 100.0 * i)).ToArray(), random), Is.All.EqualTo(HitType.Centre));
        }
    }
}
