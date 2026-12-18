// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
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

        [SetUp]
        public void SetUp()
        {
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
        private void play(string on = "a", int[]? missed = null, (int first, int last)? stuck = null, double speed = 1, (string map, int first, int last, double at)[]? parts = null, string mod = "RO", int? seed = null,
                          RandomPlacement? partsRandom = null, double? real = null, double? reached = null, bool finished = true)
        {
            string id = $"p{lines.Count}";
            double shift(int note) => parts == null ? 0 : parts.Where(p => note >= p.first && note <= p.last).Select(p => p.at - at(p.first)).First();

            add(new
            {
                t = "play",
                v = 15,
                id,
                at = new DateTime(2026, 1, 1).AddHours(lines.Count),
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

        private PracticeSpots spots => new PracticeSpots(lines, "osu", 0, hash => maps.GetValueOrDefault(hash));

        private IReadOnlyList<PracticeSpots.Spot> found => spots.Find();

        private IEnumerable<double> hardest => PracticeSpots.Hardest(found).Select(s => Math.Round((s.Start - at(0)) / gap));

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
            Assert.That(hardest, Is.EqualTo(new[] { 10d, 50 }), "now the second one was passed more often than the others");

            play(missed: new[] { 14 }, speed: 0.7);
            play(missed: new[] { 14, 34, 54 });
            Assert.That(found.Select(s => (s.Passed, s.Tries)), Is.EqualTo(new[] { (1, 6), (3, 6), (2, 6) }), "slower or not");
            Assert.That(hardest, Is.EqualTo(new[] { 10d, 50 }));
        }

        [Test]
        public void TestNeverNothingWhileThereIsSomethingToLearn()
        {
            play(missed: new[] { 14, 34 }, stuck: (10, 16));
            Assert.That(hardest, Is.EqualTo(new[] { 10d }));

            play();
            Assert.That(hardest, Is.EqualTo(new[] { 10d }));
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
    }
}
