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
    /// When a Practice map is made again in the middle of a play (2026-12-24: "make it so the practice map can do a update if it find it that it needs one after the end of a section").
    /// </summary>
    [TestFixture]
    public class PracticeMapUpdateTest
    {
        private const double part_length = 4000;

        private static readonly DateTime first_day = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime today = first_day.AddDays(8);

        /// <summary>
        /// Parts the player always misses at the first try ("hard...") or always passes ("easy..."), with a few exceptions, for eight days.
        /// </summary>
        private static PartPrediction learnt()
        {
            var lines = new List<string>();
            var random = new Random(1);
            string[] maps = Enumerable.Range(0, 20).SelectMany(i => new[] { $"hard{i}", $"easy{i}" }).ToArray();

            for (int day = 0; day < 8; day++)
            {
                string id = $"day{day}";
                var shown = maps.Select((m, i) => (map: m, at: 1000 + i * 6000d, missed: random.NextDouble() < (m.StartsWith("hard", StringComparison.Ordinal) ? 0.9 : 0.15))).ToList();

                lines.Add(JsonConvert.SerializeObject(new
                {
                    t = "play", id, at = first_day.AddDays(day), ruleset = "osu", map = "practice",
                    parts = shown.Select(p => new { p.map, start = 10000.0, end = 10000 + part_length, p.at, shape = (string?)null }),
                }));

                foreach (var p in shown.Where(p => p.missed))
                    lines.Add(JsonConvert.SerializeObject(new { t = "rewind", id, missed = p.at + 2000, first = true }));

                lines.Add(JsonConvert.SerializeObject(new { t = "end", id, reached = shown[^1].at + part_length, finished = true }));
            }

            return PartPrediction.Fit(lines);
        }

        private static PracticePart[] partsOf(params string[] maps) => maps.Select((m, i) => new PracticePart(m, 10000, 10000 + part_length, 1000 + i * 6000d, new BeatmapDifficulty())).ToArray();

        /// <summary>
        /// A play of ten seconds a part, where these parts were missed at the first try.
        /// </summary>
        private static PracticeMapUpdate.Played played(PracticePart[] parts, int over, params int[] missed)
            => new PracticeMapUpdate.Played("osu", today, over * 10, parts[over - 1].At + part_length, parts, missed.Select(i => parts[i].At + 2000).ToArray(), Array.Empty<double>());

        private static double gained(PracticeMapUpdate.Played play, int over) => PracticeMapUpdate.SecondsGained(new[] { play }, play.Parts[over - 1].At + part_length, learnt(), today);

        [Test]
        public void TestGainsWhatIsLikelierMissed()
        {
            // As good as what's ahead: nothing to gain. One that's surely missed instead of one that never is: a whole part.
            Assert.That(PracticeMapUpdate.PartsGained(new[] { 0.9, 0.9 }, new[] { 0.9, 0.9, 0.9 }), Is.Zero);
            Assert.That(PracticeMapUpdate.PartsGained(new[] { 0.9, 0.9 }, new[] { 0.5 }), Is.Zero);
            Assert.That(PracticeMapUpdate.PartsGained(new[] { 1.0, 0 }, new[] { 1.0 }), Is.EqualTo(1).Within(1e-9));
            Assert.That(PracticeMapUpdate.PartsGained(Array.Empty<double>(), new[] { 1.0 }), Is.Zero);
        }

        [Test]
        public void TestMissedPartsMakeRoomForEasyOnesAhead()
        {
            Assert.That(learnt().Chooses, Is.True);

            var easyAhead = partsOf("hard0", "hard1", "hard2", "easy0", "easy1", "easy2");
            var hardAhead = partsOf("hard0", "hard1", "hard2", "hard3", "hard4", "hard5");

            double withEasyAhead = gained(played(easyAhead, 3, 0, 1, 2), 3);
            double withHardAhead = gained(played(hardAhead, 3, 0, 1, 2), 3);

            Assert.That(withEasyAhead, Is.InRange(10, 30), "three parts of ten seconds that would hardly teach anything");
            Assert.That(withHardAhead, Is.LessThan(withEasyAhead / 4), "what's ahead is as hard");
        }

        [Test]
        public void TestNothingToBringBack()
        {
            Assert.That(gained(played(partsOf("easy3", "easy4", "easy5", "easy0", "easy1", "easy2"), 3), 3), Is.Zero, "nothing was missed");
            Assert.That(gained(played(partsOf("hard0", "hard1", "easy0", "hard0", "hard1", "easy1"), 3, 0, 1), 3), Is.Zero, "what was missed comes again by itself");
            Assert.That(gained(played(partsOf("hard0", "hard1", "hard2"), 3, 0, 1, 2), 3), Is.Zero, "the map is over, so the next round comes anyway");
        }

        [Test]
        public void TestANewPartComesBackOnlyIfTheyGotStuck()
        {
            var parts = partsOf("new0", "new1", "easy0", "easy1");
            parts[0] = parts[0] with { Chosen = "1234" };
            parts[1] = parts[1] with { Chosen = "1234", Timing = true };

            var missed = played(parts, 2, 0, 1);
            var stuck = missed with { StuckAt = new[] { parts[0].At + 3000, parts[1].At + 3000 } };

            Assert.That(parts.Take(2).Select(missed.ComesBack), Is.EqualTo(new[] { false, false }));
            Assert.That(parts.Take(2).Select(stuck.ComesBack), Is.EqualTo(new[] { true, false }), "not the one for timing");
            Assert.That(gained(missed, 2), Is.Zero);
            Assert.That(gained(stuck, 2), Is.GreaterThan(5));
        }

        /// <summary>
        /// One that waits for tomorrow wouldn't be in the new map, so there's nothing to gain by it (<see cref="SameDayTrial"/>).
        /// </summary>
        [Test]
        public void TestNotForWhatWaits()
        {
            var play = played(partsOf("hard0", "hard1", "hard2", "easy0", "easy1", "easy2"), 3, 0, 1, 2);

            double without(params string[] waiting) => PracticeMapUpdate.SecondsGained(new[] { play }, play.Parts[2].At + part_length, learnt(), today, (ruleset, part) => ruleset == "osu" && waiting.Contains(part.Map));

            Assert.That(without(), Is.EqualTo(gained(play, 3)));
            Assert.That(without("hard0", "hard1"), Is.GreaterThan(0), "one is left");
            Assert.That(without("hard0", "hard1", "hard2"), Is.Zero);
        }

        [Test]
        public void TestThePlaySoFarCounts()
        {
            var parts = partsOf("easy0", "easy1", "easy2", "easy3");
            var prediction = learnt();

            double chanceOf(PartPrediction.Chances chances) => chances.Of(parts[0])!.Value;

            double before = chanceOf(prediction.In("osu", today));
            Assert.That(chanceOf(prediction.After(played(parts, 2, 0), today)), Is.GreaterThan(before), "missed in this play");
            Assert.That(chanceOf(prediction.In("osu", today)), Is.EqualTo(before), "what it learnt stays as it was");
        }
    }
}
