// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// The parts missed most come again a few parts later (2026-12-24: "make for the practice maps the section that replays the parts that i mised the most at the end they can apear after i finished
    /// a section because the practice maps can be made out of 100 parts and so most dont reach the end").
    /// </summary>
    [TestFixture]
    public class MissedPartsReturnTest
    {
        /// <param name="name">Its map.</param>
        /// <param name="missed">How likely it's missed.</param>
        private static PracticeSpots.Spot spot(string name, double missed = 0.5) => new PracticeSpots.Spot(name, 10000, 13000, default, Predicted: missed);

        private static string[] names(IEnumerable<PracticeSpots.Spot> parts) => parts.Select(p => p.Map).ToArray();

        private static string[] arranged(int after, params PracticeSpots.Spot[] parts) => names(MissedPartsReturn.Arrange(parts, after, p => p));

        /// <summary>
        /// A map as they were: everything new first, and what comes again at the end.
        /// </summary>
        [Test]
        public void TestComeAgainDuringTheMap()
        {
            var firsts = Enumerable.Range(0, 20).Select(i => spot($"part{i}")).ToArray();
            string[] order = arranged(4, firsts.Concat(firsts.Take(6)).ToArray());

            Assert.That(order, Has.Length.EqualTo(26));
            Assert.That(order.Distinct(), Is.EqualTo(names(firsts)), "the others keep their order");
            Assert.That(order.Take(5), Is.EqualTo(new[] { "part0", "part1", "part2", "part3", "part0" }), "after four parts, not after all twenty");

            for (int i = 0; i < 6; i++)
            {
                int[] at = Enumerable.Range(0, order.Length).Where(p => order[p] == $"part{i}").ToArray();
                Assert.That(at, Has.Length.EqualTo(2));
                Assert.That(at[1] - at[0], Is.InRange(4, 10), $"part {i}");
            }

            Assert.That(order.Zip(order.Skip(1)).All(p => p.First != p.Second));
        }

        [Test]
        public void TestNewPartsComeInBetween()
        {
            var firsts = Enumerable.Range(0, 20).Select(i => spot($"part{i}")).ToArray();
            string[] order = arranged(2, firsts.Concat(firsts).Concat(firsts).ToArray());

            var seen = new HashSet<string>();
            bool[] again = order.Select(p => !seen.Add(p)).ToArray();
            int lastNew = Array.LastIndexOf(again, false);

            Assert.That(again.Take(lastNew).Zip(again.Skip(1)).Any(p => p.First && p.Second), Is.False, "never two that come again in a row while there are new ones");
        }

        [Test]
        public void TestTheOneMissedMostFirst()
        {
            string[] order = afterPlaying(spot("easy", 0.2), spot("hard", 0.9), spot("usual"));

            Assert.That(order.Where(p => !p.StartsWith("new", StringComparison.Ordinal)), Is.EqualTo(new[] { "hard", "usual", "easy" }));
        }

        /// <summary>
        /// The places for timing aren't missed, so they come after the ones that are.
        /// </summary>
        [Test]
        public void TestTheOnesForTimingLater()
        {
            string[] order = afterPlaying(spot("timing", 0.9) with { Timing = true }, spot("missed"));

            Assert.That(order.Where(p => !p.StartsWith("new", StringComparison.Ordinal)), Is.EqualTo(new[] { "missed", "timing" }));
        }

        /// <summary>
        /// Parts that were played long enough ago that any of them could come again, with four new ones.
        /// </summary>
        private static string[] afterPlaying(params PracticeSpots.Spot[] again)
        {
            var just = again.Select(s => s.Map).Concat(new[] { "other0", "other1" }).Select((m, i) => new PracticePart(m, 10000, 13000, i * 5000, new BeatmapDifficulty())).ToArray();
            return names(MissedPartsReturn.Arrange(again.Concat(Enumerable.Range(0, 4).Select(i => spot($"new{i}"))).ToArray(), 2, p => p, just));
        }

        /// <summary>
        /// A map made again after a part: what was just played comes again after a few others, the last one played not first.
        /// </summary>
        [Test]
        public void TestWhatWasJustPlayedComesAgainToo()
        {
            var just = new[] { "a", "b", "c" }.Select((m, i) => new PracticePart(m, 10000, 13000, i * 5000, new BeatmapDifficulty())).ToArray();
            string[] order = names(MissedPartsReturn.Arrange(new[] { "c", "b", "a", "x", "y", "z" }.Select(n => spot(n)).ToArray(), 3, p => p, just));

            Assert.That(order[0], Is.EqualTo("a"), "two others came after it, so it's time");
            Assert.That(order[1], Is.EqualTo("x"), "then a new one");
            Assert.That(Array.IndexOf(order, "c"), Is.GreaterThan(Array.IndexOf(order, "b")));

            order = names(MissedPartsReturn.Arrange(new[] { "c", "b", "a" }.Select(n => spot(n)).ToArray(), 3, p => p, just));
            Assert.That(order, Is.EqualTo(new[] { "a", "b", "c" }), "nothing else left: in the order they were played");
        }

        [Test]
        public void TestNothingToCompare()
        {
            Assert.That(arranged(4), Is.Empty);
            Assert.That(arranged(4, spot("a"), spot("a"), spot("a")), Is.EqualTo(new[] { "a", "a", "a" }));
            Assert.That(MissedPartsReturn.After(Array.Empty<string>()), Is.EqualTo(MissedPartsReturn.USUAL));
            Assert.That(MissedPartsReturn.After(play(0, 200, 0)), Is.EqualTo(MissedPartsReturn.USUAL), "no part finished");
        }

        /// <summary>
        /// It comes from the player: soon enough that they still get there, but after a few minutes, as it does no good before.
        /// </summary>
        [Test]
        public void TestWhenComesFromHowTheyPlay()
        {
            // 40 seconds a part, up to 20 of them: about 3 minutes later is best.
            int long_ones = MissedPartsReturn.After(Enumerable.Range(0, 10).SelectMany(i => play(i, 800, 20)).ToList());
            Assert.That(long_ones, Is.EqualTo(5));

            // They stop after four: they'd never get to the fifth later.
            int short_ones = MissedPartsReturn.After(Enumerable.Range(0, 10).SelectMany(i => play(i, 160, 4)).ToList());
            Assert.That(short_ones, Is.EqualTo(2));

            // Slower ones, fewer in between.
            int slow = MissedPartsReturn.After(Enumerable.Range(0, 10).SelectMany(i => play(i, 2000, 20)).ToList());
            Assert.That(slow, Is.EqualTo(2));
        }

        /// <summary>
        /// The map of every mode is recorded as a play of each, all at once.
        /// </summary>
        [Test]
        public void TestAMapOfEveryModeIsOnePlay()
        {
            var every = Enumerable.Range(0, 10).SelectMany(i => play(i, 800, 10, "map-0", "osu").Concat(play(i, 800, 10, "map-3", "mania"))).ToList();
            Assert.That(MissedPartsReturn.After(every), Is.EqualTo(5));
        }

        private static IEnumerable<string> play(int number, double seconds, int finished, string map = "practice", string ruleset = "osu")
        {
            string id = $"{map}{number}";
            var parts = Enumerable.Range(0, 100).Select(i => new { map = $"song{i}", start = 1000, end = 4000, at = i * 5000 });

            yield return JsonConvert.SerializeObject(new { t = "play", id, ruleset, map, parts });
            yield return JsonConvert.SerializeObject(new { t = "end", id, real = seconds, reached = finished * 5000 - 1000 });
        }
    }
}
