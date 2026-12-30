// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// How accurate each part of a Practice map has to be played (2026-12-24: "it uses diferent levels of acuracy to cound a miss based on something for the sections").
    /// </summary>
    [TestFixture]
    public class PracticeAccuracyTest
    {
        private const double window = 120;

        /// <summary>
        /// Hits up to 100 ms off, more of them close than far.
        /// </summary>
        private static double[] hits(double furthest = 100, int count = 1000) => Enumerable.Range(1, count).Select(i => furthest * Math.Pow((double)i / count, 2)).ToArray();

        private static PracticeAccuracy player(double[]? offs = null, double missed = 0.05, params (double, bool)[] predictions) => new PracticeAccuracy(offs ?? hits(), missed, predictions, 30);

        [Test]
        public void TestStricterWhereItsEasier()
        {
            var accuracy = player();

            double?[] levels = new[] { 0.5, 0.45, 0.3, 0.05 }.Select(predicted => accuracy.Level(predicted, 6, window)).ToArray();

            Assert.That(levels, Has.All.Not.Null.And.All.InRange(0.05, 0.6));
            Assert.That(levels, Is.Ordered);
            Assert.That(levels[^1], Is.GreaterThan(levels[0]!.Value + 0.05));
        }

        /// <summary>
        /// Where they don't get through half of the time any hit will do until something is missed (2026-12-30: "at 7% accuracy i find it that i dont do no mistakes because of accuracy").
        /// </summary>
        [Test]
        public void TestAnyHitWillDoWhereItsHard()
        {
            var accuracy = player();

            foreach (double predicted in new[] { 0.51, 0.7, 0.85, 1 })
            {
                Assert.That(accuracy.IsHard(predicted, 8));
                Assert.That(accuracy.Level(predicted, 8, window), Is.Null);
            }

            Assert.That(accuracy.IsHard(0.4, 8), Is.False);
            Assert.That(accuracy.IsHard(null, 40), Is.False, "one that's for their timing, however long");
            Assert.That(accuracy.Level(null, 40, window), Is.Not.Null);
        }

        private static PracticeAccuracy after(params double[] worstInPasses) => new PracticeAccuracy(hits(), 0.05, Array.Empty<(double, bool)>(), 30, worstInPasses: worstInPasses);

        /// <summary>
        /// Getting past what was missed takes a pass as close as half of theirs are, whatever that is for them.
        /// </summary>
        [TestCase(0.5)]
        [TestCase(1)]
        [TestCase(1.5)]
        public void TestHalfOfTheirPassesAreCloseEnough(double howFar)
        {
            double[] worst = Enumerable.Range(1, 60).Select(i => 20 + i * howFar).Reverse().ToArray();
            double level = after(worst).AfterMiss(window)!.Value;

            Assert.That(worst.Count(w => !PracticeAccuracy.IsTooFarOff(level, w / window)), Is.InRange(29, 32));
        }

        [Test]
        public void TestAFewPassesDontMakeItStrict()
        {
            Assert.That(after().AfterMiss(window), Is.Null, "nothing known");
            Assert.That(after(30).AfterMiss(window), Is.LessThan(after(30, 30, 30, 30).AfterMiss(window)));
            Assert.That(after(30, 30, 30, 30).AfterMiss(window), Is.EqualTo(1 - 30 / window).Within(1e-9));
            Assert.That(after(200, 180, 150).AfterMiss(window), Is.Null, "they need the whole window");
            Assert.That(after(30).AfterMiss(0), Is.Null, "nothing to hit in time");
        }

        /// <summary>
        /// It's for the notes up to what was missed, or for all of a spot when the pass can be its last one, and asks for less each time it wasn't enough.
        /// </summary>
        [Test]
        public void TestThePassThatGetsPastIt()
        {
            var pass = new AccuratePass();

            Assert.That(pass.Counts(1000, null), Is.False, "nothing was missed");

            pass.Missed(2000);
            Assert.That(pass.Counts(1000, null));
            Assert.That(pass.Counts(2000, null));
            Assert.That(pass.Counts(2300, null), Is.False, "not tried before");
            Assert.That(pass.Now(0.6), Is.EqualTo(0.6));

            pass.TooFarOff();
            Assert.That(pass.Now(0.6), Is.EqualTo(0.3));
            pass.Hit(2000, false);
            Assert.That(pass.Now(0.6), Is.EqualTo(0.3), "still on it");
            pass.TooFarOff();
            Assert.That(pass.Now(0.6), Is.EqualTo(0.15).Within(1e-9));

            pass.Missed(1500);
            Assert.That(pass.Counts(2000, null), "missed before it: that one isn't got past either");

            Assert.That(pass.Counts(1000, false), Is.False, "a spot that's still slow");
            Assert.That(pass.Counts(2300, true), "all of its last pass");
            pass.Hit(2300, true);
            Assert.That(pass.Counts(1000, null), "the spot isn't done yet");

            pass.Hit(2300, false);
            Assert.That(pass.Counts(1000, null), Is.False, "got past it");
            Assert.That(pass.Now(0.6), Is.EqualTo(0.6), "the next one starts anew");
        }

        /// <summary>
        /// No part gets so strict that they can't get through any more, however long it is.
        /// </summary>
        [Test]
        public void TestStillPassable()
        {
            double[] offs = hits();
            var accuracy = player(offs);

            foreach (double predicted in new[] { 0.05, 0.2, 0.4, 0.6, 0.8, 0.95 })
            {
                foreach (int notes in new[] { 3, 8, 20, 40 })
                {
                    if (accuracy.Level(predicted, notes, window) is not double level)
                        continue;

                    double within = offs.Count(o => !PracticeAccuracy.IsTooFarOff(level, o / window)) / (double)offs.Length;
                    double passed = accuracy.PassedAt(predicted, notes);
                    double now = passed * Math.Pow(within, notes);

                    Assert.That(now, Is.GreaterThan(passed * 0.35), $"{predicted}, {notes} notes: {level}");
                    Assert.That(within, Is.GreaterThan(0.75));
                }
            }
        }

        [Test]
        public void TestGoesUpAsTheyGetSteadier()
        {
            double[] levels = new[] { 110.0, 90, 70, 50 }.Select(furthest => player(hits(furthest)).Level(0.5, 8, window) ?? 0).ToArray();

            Assert.That(levels, Is.Ordered.And.Unique);
        }

        [Test]
        public void TestNoLevel()
        {
            Assert.That(player(Array.Empty<double>()).Level(0.5, 8, window), Is.Null, "nothing known");
            Assert.That(player(hits(count: 10)).Level(0.5, 8, window), Is.Null, "too little");
            Assert.That(player(hits(200)).Level(0.5, 8, window), Is.Null, "they use the whole window");
            Assert.That(player().Level(0.5, 0, window), Is.Null, "nothing to hit in time");
        }

        [Test]
        public void TestAnyNumber()
        {
            // "why should it not be 11% or some shit" (2026-12-29)
            double[] levels = Enumerable.Range(0, 60).Select(i => player(hits(60 + i)).Level(0.5, 8, window)).OfType<double>().ToArray();

            Assert.That(levels, Has.Length.GreaterThan(55).And.Ordered.Descending.And.Unique);
            Assert.That(levels.Select(PracticeAccuracy.Shown).Distinct().Count(), Is.GreaterThan(20), "not only a few of them");
            Assert.That(levels, Has.Some.LessThan(0.1), "a small one is one too");
            Assert.That(levels, Has.All.GreaterThanOrEqualTo(0.005), "but not one that says 0%");
        }

        /// <summary>
        /// A steady player gets more than the best hits of an easy map ask for.
        /// </summary>
        [Test]
        public void TestNoLimit() => Assert.That(player(hits(10)).Level(0.5, 8, window), Is.InRange(0.9, 0.99));

        /// <summary>
        /// One hit in thirty may be too far off where the part is passed half of the time or more, and it's as exact as that.
        /// </summary>
        [Test]
        public void TestExact()
        {
            double[] offs = hits();
            double level = player(offs, 0).Level(null, 30, window)!.Value;

            Assert.That(offs.Count(o => PracticeAccuracy.IsTooFarOff(level, o / window)) / (double)offs.Length, Is.EqualTo(1 / 30d).Within(0.001));
        }

        /// <summary>
        /// Parts that are passed more often than predicted get stricter, and the other way round.
        /// </summary>
        [Test]
        public void TestLearnsFromHowPartsWent()
        {
            double passed(int missedOf20) => player(null, 0.05, Enumerable.Range(0, 20).Select(i => (0.8, i < missedOf20)).ToArray()).PassedAt(0.8, 8);

            Assert.That(player().PassedAt(0.8, 8), Is.EqualTo(0.2).Within(0.001));
            Assert.That(passed(16), Is.InRange(0.15, 0.3));
            Assert.That(passed(6), Is.InRange(0.55, 0.75));
            Assert.That(passed(20), Is.LessThan(0.1));
        }

        /// <summary>
        /// Parts played with Hidden get as strict as the others until they turn out to be missed more ("10% acuracy hidden when its needed", 2026-12-26).
        /// </summary>
        [Test]
        public void TestMilderWithHiddenWhenItsHarder()
        {
            double? level(bool hidden, params (double, bool)[] withHidden) => new PracticeAccuracy(hits(), 0.05, Array.Empty<(double, bool)>(), 30, withHidden).Level(0.3, 6, window, hidden);

            var missedMore = Enumerable.Range(0, 20).Select(i => (0.3, i < 14)).ToArray();

            Assert.That(level(true), Is.EqualTo(level(false)), "none played yet");
            Assert.That(level(true, missedMore) ?? 0, Is.LessThan(level(false)));
            Assert.That(level(false, missedMore), Is.EqualTo(level(false)), "the others stay as they were");
        }

        [TestCase(null, 1.0, false)]
        [TestCase(0.35, 0.65, false)]
        [TestCase(0.35, 0.66, true)]
        [TestCase(0.35, null, false)]
        public void TestTooFarOff(double? level, double? off, bool expected) => Assert.That(PracticeAccuracy.IsTooFarOff(level, off), Is.EqualTo(expected));

        [TestCase(0.35, "Accuracy 35%")]
        [TestCase(0.11111030904, "Accuracy 11%")]
        [TestCase(0.006, "Accuracy 1%")]
        public void TestSaidInWords(double level, string says) => Assert.That(PracticeAccuracy.Describe(level), Is.EqualTo(says));

        /// <summary>
        /// The whole way: from the player's record to the level of a part, kept in the map. By chance half of the hard ones have one for after a miss.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestFromTheRecord(bool half)
        {
            PracticeHalves.InTests = half;

            try
            {
                fromTheRecord(half);
            }
            finally
            {
                PracticeHalves.InTests = null;
            }
        }

        private static void fromTheRecord(bool half)
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = Enumerable.Range(0, 40).Select(i => (HitObject)new HitCircle { StartTime = 1000 + i * 300, Position = new Vector2(100 + i % 5 * 40, 200) }).ToList(),
            };

            foreach (var hitObject in beatmap.HitObjects)
                hitObject.ApplyDefaults(beatmap.ControlPointInfo, new BeatmapDifficulty { OverallDifficulty = 5 });

            var lines = new List<string> { JsonConvert.SerializeObject(new { t = "play", id = "a", ruleset = "osu", map = "song", at = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc), stars = 4, start = 1000, end = 12700 }) };
            var noteLines = new[]
            {
                JsonConvert.SerializeObject(new
                {
                    t = "notes", id = "a", ruleset = "osu",
                    // At a slower speed, and as often early as late. In the song's time they're up to 100 ms off.
                    tries = hits().Select((off, i) => new object?[] { 1000 + i * 300, off * (i % 2 == 0 ? 2 : -2), 0, 0.5 }),
                    // Passes over notes played before, the worst hit 60 ms off, in the song's time. The first note after going back was further off, and what was missed or is too short says nothing.
                    again = Enumerable.Repeat(new[]
                    {
                        new object?[] { 1000, 280, 0, 0.5 }, new object?[] { 1300, 40, 0, 0.5 }, new object?[] { 1600, -120, 0, 0.5 }, new object?[] { 1900, 20, 0, 0.5 },
                        new object?[] { 1000, 0, 0, 0.5 }, new object?[] { 1300, 10, 0, 0.5 }, new object?[] { 1600, 10, 0, 0.5 }, new object?[] { 1900, null, 1, 0.5 },
                        new object?[] { 1600, 0, 0, 0.5 }, new object?[] { 1900, 10, 0, 0.5 },
                    }, 5).SelectMany(p => p),
                }),
            };

            var spots = new PracticeSpots(lines, "osu", 0, _ => new PracticeSpots.Map(beatmap, beatmap));
            var accuracy = spots.Accuracy(noteLines);
            var easy = new PracticeSpots.Spot("song", 1000, 2500, default, Predicted: 0.1);

            var (found, afterMiss) = spots.AccuracyIn(accuracy, easy, beatmap);
            double level = found!.Value;
            Assert.That(afterMiss, Is.Null, "from the start");

            // A 50 can be 150 ms off there.
            Assert.That(level, Is.InRange(0.3, 0.6));
            Assert.That(spots.AccuracyIn(accuracy, easy with { Predicted = 0.2 }, beatmap).level, Is.LessThan(level));
            Assert.That(spots.AccuracyIn(accuracy, easy with { Foundation = true }, beatmap), Is.EqualTo(((double?)null, (bool?)null)), "that needs an SS");

            var hard = spots.AccuracyIn(accuracy, easy with { Predicted = 0.95 }, beatmap);
            Assert.That(hard.afterMiss, Is.EqualTo(half));

            if (half)
                Assert.That(hard.level, Is.EqualTo(1 - 60 / 150d).Within(0.01));
            else
                Assert.That(hard.level, Is.Null);

            var part = new PracticePart("song", 1000, 2500, 5000, new BeatmapDifficulty(), Accuracy: hard.level, AccurateAfterMiss: hard.afterMiss);
            Assert.That((PracticePart.Decode(part.Encode()).Accuracy, PracticePart.Decode(part.Encode()).AccurateAfterMiss), Is.EqualTo((hard.level, hard.afterMiss)));
            Assert.That(PracticePart.Decode(new PracticePart("song", 1000, 2500, 5000, new BeatmapDifficulty(), Accuracy: level).Encode()).Accuracy, Is.EqualTo(level), "kept exactly");
        }
    }
}
