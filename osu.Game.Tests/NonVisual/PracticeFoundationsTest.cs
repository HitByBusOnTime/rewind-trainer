// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Scoring;
using osu.Game.Rulesets.Scoring;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// The easy parts that what the player misses is built on (<see cref="PracticeSpots.Foundations"/>, 2026-12-24: "to go even farther above you need a strong fundation ... like a corner stone
    /// make it so it needs to be done SS", "chose the easeast most fundemental parts").
    /// </summary>
    [TestFixture]
    public class PracticeFoundationsTest
    {
        private const int notes = 40;
        private const double gap = 300;

        private readonly List<string> lines = new List<string>();
        private readonly List<string> noteLines = new List<string>();
        private readonly Dictionary<string, PracticeSpots.Map> maps = new Dictionary<string, PracticeSpots.Map>();
        private int day;

        /// <summary>
        /// What the player misses.
        /// </summary>
        private static readonly PracticeSpots.Spot goal = new PracticeSpots.Spot("hard", at(10), at(19), default);

        [SetUp]
        public void SetUp()
        {
            day = 0;
            lines.Clear();
            noteLines.Clear();
            maps.Clear();

            foreach (string name in new[] { "hard", "perfect", "loose" })
                maps[name] = map(gap, i => new Vector2(100 + i % 5 * 20, 100 + i % 7 * 20));

            // Nothing in it is like the others.
            maps["other"] = map(gap * 2.5, i => new Vector2(i % 2 * 500, 200));
        }

        private static PracticeSpots.Map map(double gap, Func<int, Vector2> position)
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = Enumerable.Range(0, notes).Select(i => (HitObject)new HitCircle { StartTime = 1000 + i * gap, Position = position(i) }).ToList(),
            };

            foreach (var hitObject in beatmap.HitObjects)
                hitObject.ApplyDefaults(beatmap.ControlPointInfo, new BeatmapDifficulty { OverallDifficulty = 5 });

            return new PracticeSpots.Map(beatmap, beatmap);
        }

        private static double at(int note) => 1000 + note * gap;

        private static DateTime noonOf(int day) => new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day);

        private void add(object line) => lines.Add(JsonConvert.SerializeObject(line));

        /// <param name="map">The map.</param>
        /// <param name="late">The notes hit late, 100s.</param>
        /// <param name="missed">The notes missed.</param>
        /// <param name="mod">The mod it was played with.</param>
        private void play(string map, Func<int, bool>? late = null, Func<int, bool>? missed = null, string mod = "RO")
        {
            string id = $"p{lines.Count}";
            double[] starts = maps[map].Starts;
            var windows = new OsuHitWindows();
            windows.SetDifficulty(5);
            double ok = (windows.WindowFor(HitResult.Great) + windows.WindowFor(HitResult.Ok)) / 2;

            add(new { t = "play", v = 21, id, at = noonOf(++day), ruleset = "osu", mod, mods = new object[] { new { acronym = mod } }, map, title = $"song {map} [hard]", stars = 4, start = starts[0], end = starts[^1], speedsUp = true, between = 10 });

            for (int i = 0; i < notes; i++)
            {
                if (missed?.Invoke(i) == true)
                    add(new { t = "rewind", id, missed = starts[i], speed = 1, hit = 4, first = true });
            }

            add(new { t = "end", id, reached = starts[^1], finished = true });
            noteLines.Add(JsonConvert.SerializeObject(new
            {
                t = "notes", id, ruleset = "osu", objects = Array.Empty<object>(),
                tries = starts.Select((s, i) => missed?.Invoke(i) == true ? new object?[] { s, null, 1, 1 } : new object?[] { s, late?.Invoke(i) == true ? ok : 5, 0, 1 }),
            }));
        }

        /// <summary>
        /// A Practice map with a foundation in it was played.
        /// </summary>
        private void playFoundation(PracticeSpots.Spot spot, int rewinds, bool done)
        {
            string id = $"p{lines.Count}";
            add(new
            {
                t = "play", v = 21, id, at = noonOf(++day), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } }, map = "practice", title = "Practice [osu!: 1 part of 1 map]", stars = 4, start = 1000, end = 4000,
                parts = new[] { new { map = spot.Map, start = spot.Start, end = spot.End, at = 1000, foundation = true } },
            });
            add(new { t = "end", id, reached = 4000, finished = done, foundations = new[] { new { map = spot.Map, start = spot.Start, end = spot.End, rewinds, done } } });
        }

        private IReadOnlyList<(PracticeSpots.Spot foundation, PracticeSpots.Spot before)> foundations(int daysLater = 1, params PracticeSpots.Spot[] others)
            => new PracticeSpots(lines, "osu", 0, hash => maps.GetValueOrDefault(hash)).Foundations(others.Prepend(goal).ToArray(), noteLines, today: PracticeHistory.DayOf(noonOf(day + daysLater)));

        private void playAll()
        {
            play("loose", late: i => i % 2 == 0);
            play("other");
            play("perfect");
            play("hard", late: i => i % 3 != 0, missed: i => i is 12 or 16);
        }

        /// <summary>
        /// The same moves as what's missed, where the player already hits them best.
        /// </summary>
        [Test]
        public void TestEasiestOfWhatItsBuiltOn()
        {
            playAll();
            var found = foundations();

            Assert.That(found, Is.Not.Empty);
            Assert.That(found.Select(f => f.foundation.Map), Is.All.EqualTo("perfect"));
            Assert.That(found.Select(f => f.before), Is.All.EqualTo(goal));
            Assert.That(found.Select(f => f.foundation.Foundation), Is.All.True);

            // Two that overlap would be the same one.
            Assert.That(found.SelectMany(f => found.Where(o => o != f && o.foundation.Start <= f.foundation.End && o.foundation.End >= f.foundation.Start)), Is.Empty);
        }

        /// <summary>
        /// What's back from the day before (<see cref="PracticeSpots.StuckYesterday"/>) is the first thing in the map, so no SS part is put before it.
        /// </summary>
        [Test]
        public void TestNotBeforeWhatsBackFromYesterday()
        {
            playAll();
            var here = new PracticeSpots(lines, "osu", 0, hash => maps.GetValueOrDefault(hash));
            var today = PracticeHistory.DayOf(noonOf(day + 1));

            Assert.That(here.Foundations(new[] { goal with { Yesterday = true } }, noteLines, today: today), Is.Empty);
            Assert.That(here.Foundations(new[] { goal with { Yesterday = false } }, noteLines, today: today), Is.Not.Empty);
        }

        /// <summary>
        /// "not some extreamly hard shit that i can barely do normaly without missing": never where a note was missed at a first try.
        /// </summary>
        [Test]
        public void TestNeverWhereSomethingWasMissed()
        {
            maps.Remove("perfect");
            play("loose", late: i => i % 2 == 0, missed: i => i % 9 == 4);
            play("loose", late: i => i % 2 == 0);
            play("hard", missed: i => i is 12 or 16);

            foreach (var (foundation, _) in foundations())
            {
                Assert.That(foundation.Map, Is.EqualTo("hard"));
                Assert.That(new[] { 12, 16 }.Select(i => at(i)).Where(t => t >= foundation.Start && t <= foundation.End), Is.Empty);
            }
        }

        /// <summary>
        /// With a rewind mod that doesn't slow down nothing has to be done perfectly, so they'd only be easy parts: "it should not have parts that easy at all" (2026-12-20).
        /// </summary>
        [TestCase("RM", false)]
        [TestCase("RO", true)]
        [TestCase("OS", true)]
        public void TestOnlyWhereAnSSIsAskedFor(string mod, bool some)
        {
            playAll();
            play("other", mod: mod);

            Assert.That(foundations().Count > 0, Is.EqualTo(some));
        }

        [Test]
        public void TestNothingForOtherMoves()
        {
            play("other");
            play("hard", missed: i => i % 5 == 0);

            Assert.That(foundations(), Is.Empty);
        }

        /// <summary>
        /// A place for timing isn't missed, so nothing is built under it.
        /// </summary>
        [Test]
        public void TestNotForPlacesForTiming()
        {
            playAll();
            var found = new PracticeSpots(lines, "osu", 0, hash => maps.GetValueOrDefault(hash)).Foundations(new[] { goal with { Timing = true } }, noteLines);

            Assert.That(found, Is.Empty);
        }

        [Test]
        public void TestDoneAtTheFirstGoIsLearnt()
        {
            playAll();
            var first = foundations()[0].foundation;

            playFoundation(first, 0, true);
            Assert.That(isThere(first, foundations()), Is.False);
            Assert.That(isThere(first, foundations(30)), Is.False);
        }

        /// <summary>
        /// One that took more than a try is there again on another day, not on the same one.
        /// </summary>
        [Test]
        public void TestDoneWithRewindsComesBackAnotherDay()
        {
            playAll();
            var first = foundations()[0].foundation;

            playFoundation(first, 4, true);
            Assert.That(isThere(first, foundations(0)), Is.False);
            Assert.That(foundations()[0].foundation, Is.EqualTo(first));

            // Then at the first go.
            playFoundation(first, 0, true);
            Assert.That(isThere(first, foundations(2)), Is.False);
        }

        [Test]
        public void TestNotFinishedStays()
        {
            playAll();
            var first = foundations()[0].foundation;

            playFoundation(first, 4, false);
            Assert.That(foundations(0)[0].foundation, Is.EqualTo(first));
        }

        private static bool isThere(PracticeSpots.Spot spot, IEnumerable<(PracticeSpots.Spot foundation, PracticeSpots.Spot before)> found)
            => found.Any(f => f.foundation.Map == spot.Map && f.foundation.Start <= spot.End && f.foundation.End >= spot.Start);

        /// <summary>
        /// In mania a 300 is the best there is in this build.
        /// </summary>
        [TestCase(false, HitResult.Great, false)]
        [TestCase(false, HitResult.Ok, true)]
        [TestCase(false, HitResult.Miss, true)]
        [TestCase(true, HitResult.Great, false)]
        [TestCase(true, HitResult.Ok, true)]
        [TestCase(true, HitResult.Miss, true)]
        public void TestWhatFailsAnSS(bool mania, HitResult result, bool fails)
        {
            HitObject note = mania ? new Note { StartTime = 1000 } : new HitCircle { StartTime = 1000 };
            var judged = new JudgementResult(note, note.CreateJudgement()) { Type = result };

            IBeatmap with(bool foundation) => new Beatmap { HitObjects = { note }, PracticeParts = new List<PracticePart> { new PracticePart("a", 1000, 1000, 1000, new BeatmapDifficulty(), Foundation: foundation) } };

            Assert.That(ModRewind.FailsFoundation(with(true), judged), Is.EqualTo(fails));
            Assert.That(ModRewind.FailsFoundation(with(false), judged), Is.False);
        }

        [Test]
        public void TestSavedInTheMap()
        {
            var part = new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Foundation: true);

            Assert.That(PracticePart.Decode(part.Encode()).Foundation, Is.True);
            Assert.That(PracticePart.Decode((part with { Foundation = false }).Encode()).Foundation, Is.False);
        }
    }
}
