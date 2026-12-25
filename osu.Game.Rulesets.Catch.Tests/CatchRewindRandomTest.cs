// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.UI;

namespace osu.Game.Rulesets.Catch.Tests
{
    [TestFixture]
    public class CatchRewindRandomTest
    {
        /// <summary>
        /// "Introduce different lead-in patterns", "if its partialy then make it fully" (2026-12-25).
        /// </summary>
        [Test]
        public void TestOtherPatternsLeadIn()
        {
            var random = new Random(2);
            double far = 0, farInMap = 0;
            int same = 0, all = 0;

            for (int i = 0; i < 300; i++)
            {
                var map = Enumerable.Range(0, 6 + random.Next(6)).Select(_ => (float)random.NextDouble() * CatchPlayfield.WIDTH).Select(x => new CatchModRewindRandom.Note(x, x, 0, 0)).ToArray();
                double[] times = map.Select((_, n) => 1000 + 300.0 * n).ToArray();
                int last = map.Length - 2;

                var pattern = CatchModRewindRandom.OtherLeadIn(map, times, last, Array.Empty<(float, double)>(), random);

                Assert.That(pattern[last..], Is.EqualTo(map[last..]), "what was missed stays the same move");

                for (int n = 1; n <= last; n++)
                {
                    float length = Math.Abs(pattern[n].Start - pattern[n - 1].End), inMap = Math.Abs(map[n].Start - map[n - 1].End);
                    far += length;
                    farInMap += inMap;
                    all++;

                    if (Math.Abs(length - inMap) < 5)
                        same++;
                }
            }

            TestContext.Out.WriteLine($"{100 * far / farInMap:N0}% as far to move, {100.0 * same / all:N0}% of the ways as they were");
            Assert.That(far / farInMap, Is.InRange(0.9, 1.05), "neither easier nor harder");
            Assert.That(same, Is.LessThan(all * 0.3));
        }

        [TestCase(100)]
        [TestCase(250)]
        [TestCase(512)]
        public void TestFruitsStayAsFarApart(float furthest)
        {
            var random = new Random(1);
            int jumps = 0, same = 0, notes = 0, moved = 0, missed = 0, big = 0;

            for (int i = 0; i < 300; i++)
            {
                var map = new List<CatchModRewindRandom.Note>();
                float at = (float)random.NextDouble() * CatchPlayfield.WIDTH;

                for (int n = 0; n < 3 + random.Next(8); n++)
                {
                    // Some of them juice streams, of which some go further out than where they end.
                    float end = random.Next(4) == 0 ? near(at, 100) : at;
                    float left = Math.Min(at, end), right = Math.Max(at, end);

                    if (end != at)
                        (left, right) = (Math.Max(0, left - random.Next(30)), Math.Min(CatchPlayfield.WIDTH, right + random.Next(30)));

                    map.Add(new CatchModRewindRandom.Note(at, end, at - left, right - at));
                    at = near(end, furthest);
                }

                var next = new CatchModRewindRandom.Note(at, at, 0, 0);
                var places = CatchModRewindRandom.Find(map, map.Select(n => n.Start).ToArray(), (next, next.Start), 106, random);

                for (int n = 0; n < map.Count; n++)
                {
                    float x = places[n].start;
                    float left = places[n].mirrored ? map[n].Right : map[n].Left, right = places[n].mirrored ? map[n].Left : map[n].Right;

                    Assert.That(x - left, Is.GreaterThan(-0.1));
                    Assert.That(x + right, Is.LessThan(CatchPlayfield.WIDTH + 0.1));

                    float to = n + 1 < map.Count ? places[n + 1].start : next.Start;
                    float toInMap = n + 1 < map.Count ? map[n + 1].Start : next.Start;

                    float jump = Math.Abs(to - (x + (map[n].End - map[n].Start) * (places[n].mirrored ? -1 : 1)));
                    float jumpInMap = Math.Abs(toInMap - map[n].End);

                    // The jump to the first one that isn't moved can be a little different.
                    if (n + 1 == map.Count)
                    {
                        Assert.That(jump, Is.LessThan(jumpInMap * 1.5 + 0.1));

                        if (jumpInMap > 106)
                        {
                            big++;

                            if (Math.Abs(x - map[n].Start) > 20)
                                missed++;
                        }
                    }
                    else
                    {
                        jumps++;

                        if (Math.Abs(jump - jumpInMap) < 0.1)
                            same++;
                    }

                    notes++;

                    if (Math.Abs(x - map[n].Start) > 20)
                        moved++;
                }

                float near(float from, float distance)
                {
                    while (true)
                    {
                        float x = (float)random.NextDouble() * CatchPlayfield.WIDTH;

                        if (Math.Abs(x - from) <= distance)
                            return x;
                    }
                }
            }

            TestContext.Out.WriteLine($"{100.0 * same / jumps:N1}% as far, {100.0 * moved / notes:N0}% somewhere else, {missed} of {big} last ones before a big jump");
            Assert.That(same, Is.GreaterThan(jumps * 0.9));
            Assert.That(moved, Is.GreaterThan(notes * 0.6));

            // It's the one that was missed.
            Assert.That(missed, Is.GreaterThanOrEqualTo(big * 0.9));
        }
    }
}
