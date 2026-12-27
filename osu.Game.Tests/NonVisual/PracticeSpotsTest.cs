// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Database;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Legacy;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class PracticeSpotsTest
    {
        private const int notes = 100;
        private const double gap = 300;

        private readonly List<string> lines = new List<string>();
        private readonly Dictionary<string, PracticeSpots.Map> maps = new Dictionary<string, PracticeSpots.Map>();

        /// <summary>
        /// The day of the latest play: each one is on a day of its own unless it's said to be on the same day.
        /// </summary>
        private int day;

        private static DateTime noonOf(int day) => new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day);

        [SetUp]
        public void SetUp()
        {
            day = 0;
            lines.Clear();
            maps.Clear();
            maps["a"] = map(1000);
            maps["b"] = map(1000, 40);
        }

        private static PracticeSpots.Map map(double start, float distance = 0)
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                // Not the same notes in both maps.
                HitObjects = Enumerable.Range(0, notes).Select(i => (HitObject)new HitCircle { StartTime = start + i * gap, Position = new Vector2(100 + i % 5 * 20 + distance, 100 + i % 7 * 20) }).ToList(),
            };

            return new PracticeSpots.Map(beatmap, beatmap);
        }

        private static double at(int note) => 1000 + note * gap;

        private void add(object line) => lines.Add(JsonConvert.SerializeObject(line));

        /// <param name="on">The map it's on.</param>
        /// <param name="missed">The notes that are missed on the first try.</param>
        /// <param name="stuck">The first and last note of a spot that's repeated.</param>
        /// <param name="speed">The speed of the whole play.</param>
        /// <param name="parts">What the map is made of: the first and last note in the map it's from, and when that starts here.</param>
        /// <param name="seed">The seed of the mod Random, if it's on.</param>
        /// <param name="partsRandom">Where that had put the notes of the parts.</param>
        /// <param name="real">How long it took, in seconds.</param>
        /// <param name="reached">The last note that was played, or the time in a map with parts.</param>
        /// <param name="sameDay">On the same day as the play before, a few minutes later.</param>
        private void play(string on = "a", int[]? missed = null, (int first, int last)? stuck = null, double speed = 1, (string map, int first, int last, double at)[]? parts = null, string mod = "RO", int? seed = null,
                          RandomPlacement? partsRandom = null, double? real = null, double? reached = null, bool finished = true, bool sameDay = false)
        {
            string id = $"p{lines.Count}";

            if (!sameDay)
                day++;
            double shift(int note) => parts == null ? 0 : parts.Where(p => note >= p.first && note <= p.last).Select(p => p.at - at(p.first)).First();

            add(new
            {
                t = "play",
                v = 15,
                id,
                at = noonOf(day).AddMinutes(lines.Count),
                ruleset = "osu",
                mod,
                mods = seed == null ? new object[] { new { acronym = mod } } : new object[] { new { acronym = mod }, new { acronym = "RD", settings = new { seed } } },
                map = on,
                title = $"song {on} [hard]",
                stars = 4,
                start = at(0),
                end = at(notes - 1),
                speedsUp = true,
                parts = parts?.Select(p => new { map = p.map, start = at(p.first), end = at(p.last), at = p.at, random = partsRandom == null ? null : new { map = partsRandom.Map, settings = new JRaw(partsRandom.Settings) } }),
            });

            add(new { t = "speed", id, at = 0, speed });

            foreach (int note in (missed ?? Array.Empty<int>()).Order())
                add(new { t = "rewind", id, missed = at(note) + shift(note), speed, hit = 4 });

            if (stuck is var (first, last))
            {
                add(new { t = "section", id, start = at(first) + shift(first), end = at(last) + shift(last) + 1 });
                add(new { t = "clean", id, from = at(first) + shift(first), speed, next = (double?)null });
            }

            add(new { t = "end", id, real, reached = reached ?? (parts == null ? at(notes - 1) : 1e6), finished });
        }

        /// <summary>
        /// A play without a rewind mod (<see cref="Screens.Play.NormalPlayRecord"/>): every miss a slip, at the map's own speed.
        /// </summary>
        private void normal(string[] mods, int[]? missed = null, string ruleset = "osu")
        {
            string id = $"n{lines.Count}";
            day++;

            add(new
            {
                t = "play",
                v = 20,
                id,
                at = noonOf(day).AddMinutes(lines.Count),
                ruleset,
                mod = (string?)null,
                mods = mods.Select(m => new { acronym = m }),
                map = "a",
                title = "song a [hard]",
                stars = 4,
                start = at(0),
                end = at(notes - 1),
                speedsUp = false,
            });

            foreach (int note in (missed ?? Array.Empty<int>()).Order())
                add(new { t = "slip", id, from = at(note) + 100, missed = at(note), speed = 1, first = true, repeating = false });

            add(new { t = "end", id, reached = at(notes - 1), finished = true });
        }

        /// <summary>
        /// The Practice map learns from every play, whatever the mods, also without a rewind mod (2026-12-19: "make it get data for pratice maps using all the mods
        /// not just rewind oveload and just normal plays"). Before, only plays with the latest play's mods counted.
        /// </summary>
        [Test]
        public void TestPlaysWithAnyModsCount()
        {
            play(missed: new[] { 50 });
            normal(new[] { "DT" }, new[] { 50 });
            normal(new[] { "HR" }, new[] { 50 });

            Assert.That(found.Select(s => (s.Start - at(0)) / gap), Has.Some.InRange(45, 51), "missed in all three plays");
        }

        /// <summary>
        /// A mania map played with another number of keys is other notes: what was missed there says nothing about these.
        /// </summary>
        [Test]
        public void TestAnotherNumberOfKeysIsOtherNotes()
        {
            normal(new[] { "7K" }, new[] { 50 }, "mania");
            normal(new[] { "7K" }, new[] { 50 }, "mania");
            normal(new[] { "4K" }, new[] { 50 }, "mania");

            Assert.That(new PracticeSpots(lines, "mania", 3, hash => maps.GetValueOrDefault(hash)).Find(), Is.Empty);

            normal(new[] { "4K" }, new[] { 50 }, "mania");
            normal(new[] { "4K" }, new[] { 50 }, "mania");
            Assert.That(new PracticeSpots(lines, "mania", 3, hash => maps.GetValueOrDefault(hash)).Find(), Is.Not.Empty, "missed as often with 4 keys");
        }

        private PracticeSpots spots => new PracticeSpots(lines, "osu", 0, hash => maps.GetValueOrDefault(hash));

        private IReadOnlyList<PracticeSpots.Spot> found => spots.Find();

        private IEnumerable<double> hardest => PracticeSpots.Hardest(found).Select(s => Math.Round((s.Start - at(0)) / gap));

        /// <summary>
        /// Passing a spot again the same day shows what's still fresh, not what stuck: only the first try of a day counts, so it stays until it's passed on later days.
        /// </summary>
        [Test]
        public void TestOnlyTheFirstTryOfADayCounts()
        {
            play(missed: new[] { 50 }, stuck: (46, 52));
            play(sameDay: true);
            play(sameDay: true);
            play(sameDay: true);
            Assert.That(found, Has.Count.EqualTo(1), "passed three times, but all on the day it was missed");
            Assert.That((found[0].Tries, found[0].Passed), Is.EqualTo((1, 0)));
            Assert.That(found[0].TimesOnLastDay, Is.EqualTo(4));

            play();
            Assert.That((found[0].Tries, found[0].Passed), Is.EqualTo((2, 1)), "the next day counts");
            Assert.That(found[0].TimesOnLastDay, Is.EqualTo(1));

            play(missed: new[] { 50 }, sameDay: true);
            Assert.That((found[0].Tries, found[0].Passed), Is.EqualTo((2, 1)), "a miss later that day doesn't count either");

            while (found.Count > 0 && day < 12)
                play();

            Assert.That(found, Is.Empty, "learnt by passing it on later days");
            Assert.That(day - 1, Is.GreaterThanOrEqualTo(2), "passed on two later days at least");
        }

        /// <summary>
        /// A spot passed at the first try is left out, also on the next days, until it's missed again (2026-12-19: "it should not have parts that easy at all").
        /// </summary>
        [Test]
        public void TestPassedIsLeftOut()
        {
            play(missed: new[] { 14, 34 }, stuck: (10, 16));
            play(missed: new[] { 34 }, stuck: (30, 36), sameDay: true);
            play(missed: new[] { 14 });
            play(missed: new[] { 34 });
            Assert.That(found.Select(s => (s.Passed, s.Tries)), Is.EqualTo(new[] { (1, 3), (1, 3) }), "each passed once in three days");

            Assert.That(PracticeSpots.Hardest(found, PracticeHistory.DayOf(noonOf(day))).Select(s => Math.Round((s.Start - at(0)) / gap)), Is.EqualTo(new[] { 30d }),
                "the one at 10 was passed today");
            Assert.That(PracticeSpots.Hardest(found, PracticeHistory.DayOf(noonOf(day + 1))).Select(s => Math.Round((s.Start - at(0)) / gap)), Is.EqualTo(new[] { 30d }),
                "nor tomorrow");

            play(missed: new[] { 14 });
            Assert.That(PracticeSpots.Hardest(found, PracticeHistory.DayOf(noonOf(day))).Select(s => Math.Round((s.Start - at(0)) / gap)), Does.Contain(10d),
                "missed again: back");
        }

        /// <summary>
        /// A part passed at the first try the last time it came is passed again half the time (2026-12-19: "there are still sections that i pass first or second try"):
        /// the endless part doesn't repeat it, the others as often as they're missed for each pass.
        /// </summary>
        [Test]
        public void TestPassedLastTimeIsntRepeated()
        {
            play(missed: new[] { 14, 34 }, stuck: (10, 16));
            play(missed: new[] { 34 }, stuck: (30, 36));
            Assert.That(found.Select(s => (Math.Round((s.Start - at(0)) / gap), s.PassedOnLastDay)), Is.EqualTo(new[] { (10d, true), (30d, false) }));

            var again = PracticeMapUpdater.Again(new OsuRuleset().RulesetInfo, found.ToList()).Select(s => Math.Round((s.Start - at(0)) / gap)).ToList();
            Assert.That(again, Has.None.EqualTo(10d), "passed the last time");
            Assert.That(again, Has.Some.EqualTo(30d), "missed the last time");
        }

        [Test]
        public void TestNothingAtFirst()
        {
            Assert.That(found, Is.Empty);

            play();
            Assert.That(found, Is.Empty);
        }

        [Test]
        public void TestStuckSpotStaysUntilPassedTwice()
        {
            play(missed: new[] { 50 }, stuck: (46, 52));

            Assert.That(found, Has.Count.EqualTo(1));
            Assert.That(found[0].Map, Is.EqualTo("a"));
            Assert.That(found[0].Start, Is.EqualTo(at(46)));
            Assert.That(found[0].End, Is.EqualTo(at(52)));

            play();
            Assert.That(found, Has.Count.EqualTo(1), "once may have been luck");

            play(missed: new[] { 49 });
            play();
            Assert.That(found, Has.Count.EqualTo(1), "they have to be in a row");

            play();
            play();
            Assert.That(found, Is.Empty);
        }

        [Test]
        public void TestSingleMissDoesntBringItBack()
        {
            play(missed: new[] { 50 }, stuck: (46, 52));
            play();
            play();
            play(missed: new[] { 50 });
            Assert.That(found, Is.Empty);

            play(missed: new[] { 50 }, stuck: (46, 52));
            Assert.That(found, Has.Count.EqualTo(1), "but getting stuck there again does");
        }

        [Test]
        public void TestSlowerPassDoesntCount()
        {
            play(missed: new[] { 50 }, stuck: (46, 52));

            for (int i = 0; i < 4; i++)
                play(speed: 0.7);

            Assert.That(found, Has.Count.EqualTo(1));
        }

        /// <summary>
        /// The Practice map is for what they can barely pass, not for everything that isn't learnt for sure yet.
        /// </summary>
        [Test]
        public void TestOnlyTheHardestAreInTheMap()
        {
            play(missed: new[] { 14, 54 }, stuck: (10, 16));
            play(missed: new[] { 34, 54 }, stuck: (30, 36));
            play(missed: new[] { 14, 34, 54 }, stuck: (50, 56));
            Assert.That(found, Has.Count.EqualTo(3));
            Assert.That(hardest, Is.EqualTo(new[] { 50d }), "the others were passed once");

            play(missed: new[] { 14 });
            Assert.That(found, Has.Count.EqualTo(3), "passed once isn't learnt");
            Assert.That(hardest, Is.EqualTo(new[] { 10d }), "the one at 50 was passed at the first try: left out until it's missed again (2026-12-19)");

            play(missed: new[] { 14 }, speed: 0.7);
            play(missed: new[] { 14, 34, 54 });
            Assert.That(found.Select(s => (s.Passed, s.Tries)), Is.EqualTo(new[] { (1, 6), (3, 6), (2, 6) }), "slower or not");
            Assert.That(hardest, Is.EqualTo(new[] { 10d, 50 }));
        }

        [Test]
        public void TestNothingEasyEvenIfThatLeavesNothing()
        {
            play(missed: new[] { 14, 34 }, stuck: (10, 16));
            Assert.That(hardest, Is.EqualTo(new[] { 10d }));

            play();
            Assert.That(hardest, Is.Empty, "passed at the first try: nothing easy is in the map (2026-12-19)");
            Assert.That(found, Is.Not.Empty, "still not learnt");
            Assert.That(PracticeSpots.Hardest(Array.Empty<PracticeSpots.Spot>()), Is.Empty);
        }

        /// <summary>
        /// The map takes as much time as they usually play one for. Parts are repeated until they're learnt, so that's much less of the song.
        /// </summary>
        [Test]
        public void TestAsLongAsTheyPlay()
        {
            var parts = new[] { ("a", 46, 53, 8000d) };

            Assert.That(spots.LengthToFinish, Is.Null);

            play(real: 10, reached: at(20), finished: false);
            Assert.That(spots.LengthToFinish, Is.Null, "it wasn't finished");

            foreach (double seconds in new[] { 60, 120, 90 })
                play(real: seconds);

            double song = (notes - 1) * gap;
            Assert.That(spots.LengthToFinish, Is.EqualTo(90 / 270d * song * 3).Within(1), "90 seconds, at what was played of the song in 270");

            play("practice", parts: parts, real: 200, reached: at(0) + 50000, finished: false);
            Assert.That(spots.LengthToFinish, Is.EqualTo(90 / 200d * 50000).Within(1));
        }

        [Test]
        public void TestMissedFromPlayToPlayWithoutGettingStuck()
        {
            play(missed: new[] { 50 });
            Assert.That(found, Is.Empty, "anything can be missed once");

            play(missed: new[] { 20, 51 });
            play(missed: new[] { 50, 80 });

            Assert.That(found, Has.Count.EqualTo(1));
            Assert.That(found[0].Start, Is.LessThan(at(50)));
            Assert.That(found[0].End, Is.GreaterThanOrEqualTo(at(50)));
        }

        [Test]
        public void TestNormalRewindCounts()
        {
            play(missed: new[] { 50, 50, 50, 50, 50 }, mod: "RW");

            Assert.That(found, Has.Count.EqualTo(1));
        }

        [Test]
        public void TestLearntInThePracticeMap()
        {
            play("a", missed: new[] { 50 }, stuck: (46, 52));
            play("b", missed: new[] { 20 }, stuck: (16, 22));
            Assert.That(found, Has.Count.EqualTo(2));

            var parts = new[] { ("b", 16, 23, 2000d), ("a", 46, 53, 8000d) };

            // Missed in one of them, and not in the other.
            for (int i = 0; i < 2; i++)
                play("practice", missed: new[] { 20 }, parts: parts);

            Assert.That(found.Select(s => s.Map), Is.EqualTo(new[] { "b" }));

            // One more of each counts together.
            play("practice", parts: parts);
            play("b");
            Assert.That(found, Is.Empty);
        }

        [Test]
        public void TestStuckInThePracticeMapIsStuckInTheOriginal()
        {
            var parts = new[] { ("a", 40, 60, 5000d) };

            play("a");
            play("practice", missed: new[] { 50 }, stuck: (46, 52), parts: parts);

            Assert.That(found, Has.Count.EqualTo(1));
            Assert.That(found[0].Map, Is.EqualTo("a"));
            Assert.That(found[0].Start, Is.EqualTo(at(46)));
        }

        /// <summary>
        /// Every play with Random puts the notes somewhere else. What's to learn is how they were when it was missed first, until that's learnt.
        /// </summary>
        [Test]
        public void TestKeepsTheRandomPlacementItWasMissedWith()
        {
            play(seed: 1);
            play(missed: new[] { 50 }, stuck: (46, 52), seed: 2);
            Assert.That(found.Single().Random, Is.EqualTo(new RandomPlacement("a", "{\"seed\":2}")));

            play(missed: new[] { 50 }, stuck: (46, 52), seed: 3);
            play(missed: new[] { 50 }, stuck: (46, 52));
            Assert.That(found.Single().Random, Is.EqualTo(new RandomPlacement("a", "{\"seed\":2}")));

            // Learnt, and then missed again somewhere else.
            for (int i = 0; i < 10; i++)
                play(seed: 4);

            Assert.That(found, Is.Empty);
            play(missed: new[] { 50 }, stuck: (46, 52), seed: 5);
            Assert.That(found.Single().Random, Is.EqualTo(new RandomPlacement("a", "{\"seed\":5}")));
        }

        [Test]
        public void TestStaysAsMadeWithoutRandom()
        {
            play(missed: new[] { 50 }, stuck: (46, 52));
            play(missed: new[] { 50 }, stuck: (46, 52), seed: 3);

            Assert.That(found.Single().Random, Is.Null);
        }

        /// <summary>
        /// Missed in the Practice map after it was learnt, so it's the placement that had there.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestKeepsThePlacementOfThePracticeMap(bool random)
        {
            var placement = random ? new RandomPlacement("another", "{\"seed\":8,\"angle_sharpness\":2.5}") : null;

            play("practice", missed: new[] { 50 }, stuck: (46, 52), parts: new[] { ("a", 40, 60, 5000d) }, seed: 9, partsRandom: placement);

            Assert.That(found.Single().Random, Is.EqualTo(placement));
        }

        [Test]
        public void TestPlaysCountForThePracticeMapAndBack()
        {
            var parts = new[] { new PracticePart("a", at(46), at(53), 8000, new BeatmapDifficulty()) };

            play("a", missed: new[] { 50 }, stuck: (46, 52));
            play("practice", missed: new[] { 47 }, parts: new[] { ("a", 46, 53, 8000d) });

            // The next one is another map again, as it's been changed.
            var forPractice = PracticeHistory.LastPlays(lines, "another", "osu", new[] { "RO" }, parts: parts);
            Assert.That(forPractice, Has.Count.EqualTo(2));
            Assert.That(missesOf(forPractice[0]), Is.EqualTo(new[] { 8000 + 4 * gap }));
            Assert.That(missesOf(forPractice[1]), Is.EqualTo(new[] { 8000 + gap }));
            Assert.That(forPractice[0].Has!(8000), Is.True);
            Assert.That(forPractice[0].Has!(8000 + 9 * gap), Is.False);

            var forOriginal = PracticeHistory.LastPlays(lines, "a", "osu", new[] { "RO" });
            Assert.That(forOriginal, Has.Count.EqualTo(2));
            Assert.That(missesOf(forOriginal[1]), Is.EqualTo(new[] { at(47) }));

            static IEnumerable<double> missesOf(EarlierPlay play) => play.Events.Where(e => e.Type == EarlierPlay.EventType.Miss).Select(e => e.Time);
        }

        /// <summary>
        /// Every combination is counted, and a shape's number gives the shape back.
        /// </summary>
        [Test]
        public void TestCatalogHasEveryCombination()
        {
            Assert.That(ShapeCatalog.Combinations(0), Is.EqualTo(480L * 480 * 480), "osu!: 8 gaps x 5 distances x 4 turns x 3 kinds, three notes");
            Assert.That(ShapeCatalog.Combinations(1), Is.EqualTo(64L * 64 * 64));
            Assert.That(ShapeCatalog.Combinations(2), Is.EqualTo(120L * 120 * 120));
            Assert.That(ShapeCatalog.Combinations(3), Is.EqualTo(576L * 576 * 576));

            var random = new Random(1);

            foreach (int ruleset in new[] { 0, 1, 2, 3 })
            {
                var parts = ShapeCatalog.PartsOf(ruleset);

                for (int i = 0; i < 200; i++)
                {
                    int[] shape = Enumerable.Range(0, ShapeCatalog.STEPS * parts.Count).Select(k => random.Next(parts[k % parts.Count].Values.Length)).ToArray();
                    long code = ShapeCatalog.CodeOf(ruleset, shape);

                    Assert.That(code, Is.InRange(0, ShapeCatalog.Combinations(ruleset) - 1));
                    Assert.That(ShapeCatalog.FromCode(ruleset, code), Is.EqualTo(shape));
                }
            }
        }

        /// <summary>
        /// The shape of a note is measured from the map: a far jump half a beat after the note before, turning back, then a slider close by a quarter beat later.
        /// </summary>
        [Test]
        public void TestMeasuresTheShapeOfNotes()
        {
            var beatmap = new Beatmap { Difficulty = { CircleSize = 4 } };
            beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 400 });
            float diameter = 128 * LegacyRulesetExtensions.CalculateScaleFromCircleSize(4);

            beatmap.HitObjects.Add(new HitCircle { StartTime = 1000, Position = new Vector2(200, 200) });
            beatmap.HitObjects.Add(new HitCircle { StartTime = 1400, Position = new Vector2(200 + 3 * diameter, 200) });
            beatmap.HitObjects.Add(new HitCircle { StartTime = 1600, Position = new Vector2(200 - 2 * diameter, 200) });
            beatmap.HitObjects.Add(new HitCircle { StartTime = 1700, Position = new Vector2(200 - 2.6f * diameter, 200) });

            var shapes = ShapeCatalog.Of(beatmap, 0);

            Assert.That(ShapeCatalog.Describe(0, shapes[1000]), Is.EqualTo("2+ beats, on top, no turn, circle | 2+ beats, on top, no turn, circle | 2+ beats, on top, no turn, circle"));
            Assert.That(ShapeCatalog.Describe(0, shapes[1600]), Is.EqualTo("2+ beats, on top, no turn, circle | 1 beat, jump, no turn, circle | 1/2 beat, far jump, back, circle"));
            Assert.That(ShapeCatalog.Describe(0, shapes[1700]), Is.EqualTo("1 beat, jump, no turn, circle | 1/2 beat, far jump, back, circle | 1/4 beat, close, straight on, circle"));
        }

        private static List<ShapeCatalog.Try> triesOf(int seed, int count, Func<int[], double, double> chanceOf, bool varySpeed = false)
        {
            var random = new Random(seed);
            var parts = ShapeCatalog.PartsOf(0);

            return Enumerable.Range(0, count).Select(i =>
            {
                int[] shape = Enumerable.Range(0, ShapeCatalog.STEPS * parts.Count).Select(k => random.Next(parts[k % parts.Count].Values.Length)).ToArray();
                double speed = varySpeed ? 0.6 + 0.6 * random.NextDouble() : 1;

                // The speed model: misses grow with the speed to the 4th.
                double rate = 0.03 * Math.Pow(speed, 4);
                double chance = chanceOf(shape, rate);

                return new ShapeCatalog.Try("map" + i % 6, shape, false, rate, speed, 4, random.NextDouble() < chance);
            }).ToList();
        }

        private static bool farJumpLast(int[] shape) => shape[(ShapeCatalog.STEPS - 1) * 4 + 1] == 4;

        /// <summary>
        /// A shape missed three times as often as the speed model expects comes out about three times as often as the others (both next to how often the player misses
        /// in all); it's learnt from every shape that shares the part, so a combination never played is known too.
        /// </summary>
        [Test]
        public void TestCatalogFindsTheShapesMissedMost()
        {
            var tries = triesOf(5, 20000, (shape, rate) => 1 - Math.Exp(-rate * (farJumpLast(shape) ? 3 : 1)));
            var catalog = ShapeCatalog.Fit(0, tries);

            Assert.That(catalog.Gain, Is.GreaterThan(0));

            // Never played: a far jump a quarter beat after sliders that go back.
            int[] neverPlayed = { 2, 1, 2, 2, 2, 1, 2, 2, 2, 4, 1, 0 };
            Assert.That(tries.Any(t => t.Shape.SequenceEqual(neverPlayed)), Is.False);

            var far = tries.Where(t => farJumpLast(t.Shape)).Select(t => catalog.TimesAsOften(t.Shape)).Average();
            var rest = tries.Where(t => !farJumpLast(t.Shape)).Select(t => catalog.TimesAsOften(t.Shape)).Average();

            Assert.That(far / rest, Is.InRange(2.2, 4), "far jumps next to the rest");
            Assert.That(catalog.TimesAsOften(neverPlayed) / rest, Is.GreaterThan(1.8), "a far jump never played");
        }

        /// <summary>
        /// Nothing to learn: the catalog says so and changes nothing.
        /// </summary>
        [Test]
        public void TestCatalogWithNothingToLearnChangesNothing()
        {
            var tries = triesOf(6, 6000, (_, rate) => 1 - Math.Exp(-rate));
            var catalog = ShapeCatalog.Fit(0, tries);

            Assert.That(catalog.Gain, Is.Zero);
            Assert.That(tries.Select(t => catalog.TimesAsOften(t.Shape)), Has.All.EqualTo(1));
        }

        /// <summary>
        /// A shape missed as often at any speed is found, one missed more the faster it's played (as the speed model has it) isn't.
        /// </summary>
        [Test]
        public void TestCatalogFindsWhatsMissedAtAnySpeed()
        {
            var tries = triesOf(7, 20000, (shape, rate) => farJumpLast(shape) ? 0.06 : 1 - Math.Exp(-rate), varySpeed: true);
            var catalog = ShapeCatalog.Fit(0, tries);

            Assert.That(tries.Where(t => farJumpLast(t.Shape)).Count(t => catalog.IsMissedAtAnySpeed(t.Shape)), Is.GreaterThan(tries.Count(t => farJumpLast(t.Shape)) * 0.9));
            Assert.That(tries.Where(t => !farJumpLast(t.Shape)).Count(t => catalog.IsMissedAtAnySpeed(t.Shape)), Is.LessThan(tries.Count(t => !farJumpLast(t.Shape)) * 0.05));
        }

        /// <summary>
        /// A learnt catalog is saved and comes back the same, but not for another ruleset or when asked for one learnt from something else.
        /// </summary>
        [Test]
        public void TestSavedCatalogComesBackTheSame()
        {
            var tries = triesOf(7, 20000, (shape, rate) => farJumpLast(shape) ? 0.06 : 1 - Math.Exp(-rate), varySpeed: true);
            var learnt = ShapeCatalog.Fit(0, tries);
            string saved = learnt.Save("these plays");

            Assert.That(ShapeCatalog.Load(saved, 0, "other plays"), Is.Null);
            Assert.That(ShapeCatalog.Load(saved, 1, "these plays"), Is.Null);

            var (loaded, from) = ShapeCatalog.Load(saved, 0, null)!.Value;

            Assert.That(from, Is.EqualTo("these plays"));
            Assert.That(learnt.Gain, Is.GreaterThan(0));
            Assert.That((loaded.Gain, loaded.Usual, loaded.UsualSlope, loaded.Tries, loaded.Misses, loaded.ShapesShare, loaded.Played.Count),
                Is.EqualTo((learnt.Gain, learnt.Usual, learnt.UsualSlope, learnt.Tries, learnt.Misses, learnt.ShapesShare, learnt.Played.Count)));

            foreach (var t in tries.Take(2000))
            {
                Assert.That(loaded.TimesAsOften(t.Shape, t.Placed), Is.EqualTo(learnt.TimesAsOften(t.Shape, t.Placed)));
                Assert.That(loaded.IsMissedAtAnySpeed(t.Shape), Is.EqualTo(learnt.IsMissedAtAnySpeed(t.Shape)));
            }
        }

        /// <summary>
        /// The catalog is learnt once for each record of plays outside the Practice map: a start of the game with nothing new loads it without opening a map,
        /// a new play has it learnt again, and while the player waits the one learnt before will do.
        /// </summary>
        [Test]
        public void TestCatalogIsLearntOnceForEachRecord()
        {
            using var saved = new TemporaryNativeStorage("shape-catalog");
            var record = new List<string>();
            int opened = 0;

            void playOf(string id)
            {
                record.Add($"{{\"t\":\"play\",\"id\":\"{id}\",\"ruleset\":\"osu\",\"map\":\"m{id}\",\"mods\":[]}}");
                record.Add($"{{\"t\":\"rewind\",\"id\":\"{id}\",\"missed\":1000,\"first\":true}}");
            }

            ShapeCatalog startAgain(bool mayBeOlder = false)
            {
                PracticeSpots.CATALOGS.TryRemove("osu", out _);
                opened = 0;

                return new PracticeSpots(record, "osu", 0, _ =>
                {
                    opened++;
                    return null;
                }) { CatalogStorage = saved }.Catalog(mayBeOlder);
            }

            playOf("a");
            startAgain();
            Assert.That(opened, Is.EqualTo(1), "learnt");
            Assert.That(saved.Exists("shape-catalog-osu.json"));

            startAgain();
            Assert.That(opened, Is.Zero, "loaded");

            playOf("b");
            startAgain();
            Assert.That(opened, Is.EqualTo(2), "learnt again with the new play");

            playOf("c");
            startAgain(mayBeOlder: true);
            Assert.That(opened, Is.Zero, "the one before, while the player waits");

            PracticeSpots.CATALOGS.TryRemove("osu", out _);
        }

        /// <summary>
        /// Parts start two beats before their first note while the player misses no more in their first second than with a measure, and a measure again once they do.
        /// </summary>
        [TestCase(1, 1, ExpectedResult = PracticeSpots.SHORT_COUNT_IN)]
        [TestCase(1, 3, ExpectedResult = null)]
        [TestCase(2, 2, ExpectedResult = PracticeSpots.SHORT_COUNT_IN)]
        public int? TestCountInFollowsTheMissesAtTheStartOfParts(int everyMeasure, int everyShorter)
        {
            var record = new List<string>();
            int id = 0;

            // Parts of 5 s, one miss in a second of the rest, and in the first second as many as asked for every 4 parts.
            void practice(bool shorter, int firstMissesPer4)
            {
                string name = $"p{++id}";
                var parts = Enumerable.Range(0, 40).Select(i => $"{{\"map\":\"a\",\"start\":0,\"end\":5000,\"at\":{i * 7000 + 1000}" + (shorter ? ",\"countIn\":2}" : ",\"countIn\":null}"));
                record.Add($"{{\"t\":\"play\",\"id\":\"{name}\",\"ruleset\":\"osu\",\"map\":\"practice\",\"mods\":[],\"parts\":[{string.Join(',', parts)}]}}");

                for (int i = 0; i < 40; i++)
                {
                    double at = i * 7000 + 1000;

                    if (i % 4 < firstMissesPer4)
                        record.Add($"{{\"t\":\"rewind\",\"id\":\"{name}\",\"missed\":{at + 300},\"first\":true}}");

                    for (int s = 1; s < 5; s++)
                        record.Add($"{{\"t\":\"rewind\",\"id\":\"{name}\",\"missed\":{at + s * 1000 + 500},\"first\":true}}");
                }

                record.Add($"{{\"t\":\"end\",\"id\":\"{name}\",\"reached\":{40 * 7000 + 1000}}}");
            }

            Assert.That(new PracticeSpots(record, "osu", 0, _ => null).CountIn(), Is.EqualTo(PracticeSpots.SHORT_COUNT_IN), "nothing to judge by");

            for (int i = 0; i < 3; i++)
            {
                practice(false, everyMeasure);
                practice(true, everyShorter);
            }

            return new PracticeSpots(record, "osu", 0, _ => null).CountIn();
        }

        /// <summary>
        /// The Practice difficulty played last is found by its name in the record, also after it was made again with other parts.
        /// </summary>
        [Test]
        public void TestFindsThePracticeMapPlayedLast()
        {
            var osu = new BeatmapInfo { DifficultyName = "osu!: 17 parts of 8 maps" };
            var keys = new BeatmapInfo { DifficultyName = "7K: 3 parts of 1 map" };
            var everyMode = new BeatmapInfo { DifficultyName = "all the gamemodes: 25 parts of 12 maps" };
            var set = new BeatmapSetInfo(new[] { osu, keys, everyMode });

            static string playOf(string title, bool practice) => $"{{\"t\":\"play\",\"title\":\"{title}\"" + (practice ? ",\"parts\":[]}" : "}");

            Assert.That(PracticeMapUpdater.LastPlayed(set, new[] { playOf("song [hard]", false) }), Is.Null);
            Assert.That(PracticeMapUpdater.LastPlayed(set, new[] { playOf("Rewind Trainer - Practice [7K: 5 parts of 2 maps]", true), playOf("song [hard]", false) }), Is.EqualTo(keys.ID));
            Assert.That(PracticeMapUpdater.LastPlayed(set, new[]
            {
                playOf("Rewind Trainer - Practice [osu!: 166 parts of 42 maps]", true),
                playOf("Rewind Trainer - Practice [all the gamemodes: 23 parts of 11 maps (osu!mania)]", true)
            }), Is.EqualTo(everyMode.ID));
            Assert.That(PracticeMapUpdater.LastPlayed(set, new[] { playOf("Rewind Trainer - Practice [all modes: 23 parts of 11 maps (osu!mania)]", true) }), Is.EqualTo(everyMode.ID),
                "also by its old name");
        }

        /// <summary>
        /// After the parts, one new part, then the spot the player is stuck at that it prepares, until there's neither, never the same part twice.
        /// </summary>
        [Test]
        public void TestEndlessMixesStuckSpotsAndNewParts()
        {
            static PracticeSpots.Spot spot(string map, int start) => new PracticeSpots.Spot(map, start, start + 1, default);

            var mixed = PracticeMapUpdater.Mix(Enumerable.Range(0, 1000).Select(i => spot("new", i)), new[] { spot("stuck", 1), spot("stuck", 2) }).Take(42).ToList();

            Assert.That(mixed.Select(s => s.Map).Take(6), Is.EqualTo(new[] { "new", "stuck", "new", "stuck", "new", "new" }));
            Assert.That(mixed.Distinct().Count(), Is.EqualTo(42));
            Assert.That(PracticeMapUpdater.Mix(Array.Empty<PracticeSpots.Spot>(), new[] { spot("stuck", 1) }).Count(), Is.EqualTo(1));
        }
    }
}
