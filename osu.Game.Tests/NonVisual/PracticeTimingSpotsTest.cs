// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Database;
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
    /// Places where the player's timing is off (<see cref="PracticeSpots.TimingSpots"/>): the Practice map has them after the parts for misses
    /// (2026-12-20, "do all of them" to "Accuracy, not only misses. Getting good also means turning 100s into 300s").
    /// </summary>
    [TestFixture]
    public class PracticeTimingSpotsTest
    {
        private const int notes = 100;
        private const double gap = 300;

        private readonly List<string> lines = new List<string>();
        private readonly List<string> noteLines = new List<string>();
        private readonly Dictionary<string, PracticeSpots.Map> maps = new Dictionary<string, PracticeSpots.Map>();

        /// <summary>
        /// Each play is on a day of its own, as only the first try of a day shows whether something stuck.
        /// </summary>
        private int day;

        private static DateTime noonOf(int day) => new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day);

        private static readonly OsuHitWindows windows = new OsuHitWindows();

        /// <summary>
        /// A 100: later than a 300 can be, as early as a 100 can be.
        /// </summary>
        private static double late => (windows.WindowFor(HitResult.Great) + windows.WindowFor(HitResult.Ok)) / 2;

        [SetUp]
        public void SetUp()
        {
            day = 0;
            lines.Clear();
            noteLines.Clear();
            maps.Clear();
            maps["a"] = map();
            windows.SetDifficulty(5);
        }

        private static PracticeSpots.Map map()
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = Enumerable.Range(0, notes).Select(i => (HitObject)new HitCircle { StartTime = at(i), Position = new Vector2(100 + i % 5 * 20, 100 + i % 7 * 20) }).ToList(),
            };

            // The hit windows are those of the map's overall difficulty.
            foreach (var hitObject in beatmap.HitObjects)
                hitObject.ApplyDefaults(beatmap.ControlPointInfo, new BeatmapDifficulty { OverallDifficulty = 5 });

            return new PracticeSpots.Map(beatmap, beatmap);
        }

        private static double at(int note) => 1000 + note * gap;

        private void add(object line) => lines.Add(JsonConvert.SerializeObject(line));

        /// <param name="hitLate">The notes hit late on the first try, 100s. The others are 300s.</param>
        /// <param name="missed">The notes missed on the first try.</param>
        /// <param name="part">If it's a Practice map: the first and last note of the part of map "a" it's made of, where that starts here, and whether it's a part for timing.
        /// In one, a 100 was rewound as a miss, and recorded as missed.</param>
        private void play(int[]? hitLate = null, int[]? missed = null, (int first, int last, double at, bool timing)? part = null)
        {
            string id = $"p{lines.Count}";
            day++;

            double shift = part is var (first, _, partAt, _) ? partAt - at(first) : 0;
            var played = part is var (from, to, _, _) ? Enumerable.Range(from, to - from + 1) : Enumerable.Range(0, notes);

            add(new
            {
                t = "play",
                v = 20,
                id,
                at = noonOf(day).AddMinutes(lines.Count),
                ruleset = "osu",
                mod = "RO",
                mods = new object[] { new { acronym = "RO" } },
                map = part == null ? "a" : "practice",
                title = part == null ? "song a [hard]" : "Practice [osu!: 1 part of 1 map]",
                stars = 4,
                start = at(0),
                end = at(notes - 1),
                speedsUp = true,
                between = 10,
                parts = part is var (f, l, a, timing) ? new[] { new { map = "a", start = at(f), end = at(l), at = a, timing = timing ? true : (bool?)null } } : null,
            });

            add(new { t = "speed", id, at = 0, speed = 1 });

            bool timingMisses = part?.timing == true;

            foreach (int note in (missed ?? Array.Empty<int>()).Concat(timingMisses ? hitLate ?? Array.Empty<int>() : Array.Empty<int>()).Order())
                add(new { t = "rewind", id, missed = at(note) + shift, speed = 1, hit = 4, first = true });

            add(new { t = "end", id, reached = part == null ? at(notes - 1) : 1e6, finished = true });

            noteLines.Add(JsonConvert.SerializeObject(new
            {
                t = "notes",
                id,
                ruleset = "osu",
                objects = Array.Empty<object>(),
                tries = played.Select(note => missed?.Contains(note) == true
                    ? new object?[] { at(note) + shift, null, 1, 1 }
                    : new object?[] { at(note) + shift, hitLate?.Contains(note) == true ? late : 5, timingMisses && hitLate?.Contains(note) == true ? 1 : 0, 1 }),
            }));
        }

        private PracticeSpots spots => new PracticeSpots(lines, "osu", 0, hash => maps.GetValueOrDefault(hash));

        private IReadOnlyList<PracticeSpots.Spot> timing(IEnumerable<PracticeSpots.Spot>? notHere = null) => spots.TimingSpots(noteLines, notHere ?? Array.Empty<PracticeSpots.Spot>(), today: noonOf(day + 1).Date);

        private static bool holds(PracticeSpots.Spot spot, int note) => spot.Start <= at(note) && spot.End >= at(note);

        [Test]
        public void TestHitLateAgainAndAgainIsATimingSpot()
        {
            play(hitLate: new[] { 50, 51 });
            play(hitLate: new[] { 50, 51 });
            play(hitLate: new[] { 51 });

            Assert.That(timing().Where(s => holds(s, 50)).ToList(), Has.Count.EqualTo(1), "hit late in every play");

            var spot = timing().Single(s => holds(s, 50));
            Assert.That(spot.Timing, Is.True);
            Assert.That(spot.Predicted, Is.InRange(0.01, 0.99), "how likely a note there isn't a 300 the next time");
            Assert.That((spot.End - spot.Start) / gap, Is.InRange(1, 12), "as long as a spot for misses");
            Assert.That(timing().Where(s => holds(s, 20)), Is.Empty, "hit well there every time");
            Assert.That(spots.Find(), Is.Empty, "never missed");
        }

        [Test]
        public void TestHitLateOnceIsNone()
        {
            play(hitLate: new[] { 50 });
            play();
            play();

            Assert.That(timing(), Is.Empty, "once can be luck");
        }

        [Test]
        public void TestHitWellIsNone()
        {
            play();
            play();
            play();

            Assert.That(timing(), Is.Empty);
        }

        /// <summary>
        /// The place where most hits weren't 300s comes first.
        /// </summary>
        [Test]
        public void TestMostOftenOffFirst()
        {
            play(hitLate: new[] { 20, 21, 70, 71 });
            play(hitLate: new[] { 20, 21, 70, 71 });
            play(hitLate: new[] { 21, 70, 71 });

            var found = timing();
            Assert.That(found.Select(s => holds(s, 70)).ToList(), Is.EqualTo(new[] { true, false }));
            Assert.That(found.Select(s => holds(s, 20)).ToList(), Is.EqualTo(new[] { false, true }));
        }

        [Test]
        public void TestAMissSpotWinsOverATimingSpot()
        {
            for (int i = 0; i < 3; i++)
                play(hitLate: new[] { 49, 51, 80, 81 }, missed: new[] { 50 });

            var forMisses = spots.Find();
            Assert.That(forMisses.Where(s => holds(s, 50)).ToList(), Has.Count.EqualTo(1), "missed in every play");

            Assert.That(timing(forMisses).Where(s => holds(s, 50)), Is.Empty, "a spot for misses is there");
            Assert.That(timing(forMisses).Where(s => holds(s, 80)).ToList(), Has.Count.EqualTo(1), "elsewhere it's one for timing");
        }

        /// <summary>
        /// Passing it is hitting every note there the best there is, as in the game; it's learnt as a spot for misses is. Passed at the first try the last time, it waits.
        /// </summary>
        [Test]
        public void TestPassedWithEveryNoteBestAndLearnt()
        {
            play(hitLate: new[] { 50, 51 });
            play(hitLate: new[] { 50, 51 });
            play(hitLate: new[] { 50 });
            Assert.That(timing().Where(s => holds(s, 50)).ToList(), Has.Count.EqualTo(1));

            play();
            Assert.That(timing().Where(s => holds(s, 50)), Is.Empty, "passed at the first try the last time");

            play(hitLate: new[] { 51 });
            Assert.That(timing().Where(s => holds(s, 50)).ToList(), Has.Count.EqualTo(1), "off again");

            play();
            play();
            play();
            Assert.That(timing().Where(s => holds(s, 50)), Is.Empty, "learnt");

            play(hitLate: new[] { 50 });
            Assert.That(timing().Where(s => holds(s, 50)), Is.Empty, "once more can be luck");
        }

        /// <summary>
        /// In a part of the Practice map chosen for timing, a 100 is rewound as a miss. That's about the timing there: it never makes a spot for misses, which would come back
        /// as a part where a 100 is fine, an easy one. The place stays one for timing until every note there is a 300.
        /// </summary>
        [Test]
        public void TestAPartForTimingIsntMissedForMisses()
        {
            play(hitLate: new[] { 50, 51 });
            play(hitLate: new[] { 50, 51 });

            for (int i = 0; i < 3; i++)
                play(hitLate: new[] { 50 }, part: (44, 52, 1000, true));

            Assert.That(lines.Count(l => l.Contains("\"t\":\"rewind\"")), Is.EqualTo(3), "rewound for the 100s");
            Assert.That(spots.Find(), Is.Empty, "no spot for misses");
            Assert.That(timing().Where(s => holds(s, 50)).ToList(), Has.Count.EqualTo(1), "still one for timing");

            play(part: (44, 52, 1000, true));
            Assert.That(timing().Where(s => holds(s, 50)), Is.Empty, "every note a 300 in the Practice map");
        }

        /// <summary>
        /// A pass through a part for timing may have fewer hits that aren't the best than the player usually has in so many notes: they pass it by beating their usual
        /// (2026-12-20: "the circles required SS presses nearly to count as hit", then "whathever its the best for improving the player").
        /// </summary>
        [TestCase(0, 10, 0)]
        [TestCase(0.02, 9, 0)]
        [TestCase(0.25, 3, 0)]
        [TestCase(0.25, 10, 2)]
        [TestCase(0.3, 10, 2)]
        [TestCase(0.4, 6, 2)]
        public void TestFewerThanUsual(double usual, int notes, int allowed) => Assert.That(PracticeSpots.AllowedNotBest(usual, notes), Is.EqualTo(allowed));

        /// <summary>
        /// Where the player usually has many hits that aren't 300s, a pass with fewer than usual there is passed, and the place is learnt as before.
        /// </summary>
        [Test]
        public void TestPassedWithFewerThanUsual()
        {
            // Every fourth note a 100 everywhere, and at 50 and 51 too.
            int[] usual = Enumerable.Range(0, notes).Where(n => n % 4 == 0).ToArray();

            play(hitLate: usual.Concat(new[] { 49, 50, 51, 53 }).ToArray());
            play(hitLate: usual.Concat(new[] { 49, 50, 51, 53 }).ToArray());
            Assert.That(timing().Where(s => holds(s, 50)).ToList(), Has.Count.EqualTo(1));
            Assert.That(timing().Single(s => holds(s, 50)).UsualNotBest, Is.InRange(0.25, 0.35), "the player's usual share goes with it");

            // One 100 there, fewer than a quarter of its notes.
            play(hitLate: usual.Where(n => n < 40 || n > 60).Append(50).ToArray());
            Assert.That(timing().Where(s => holds(s, 50)), Is.Empty, "passed at the first try the last time");
        }

        /// <summary>
        /// In Endless the places for timing come after all the spots for misses, however likely they are to be missed: once at the front, each came back up to 45 times
        /// (2026-12-20).
        /// </summary>
        [Test]
        public void TestTimingAfterTheSpotsForMisses()
        {
            var spots = new[]
            {
                new PracticeSpots.Spot("a", 100, 200, default, Predicted: 0.95, Timing: true),
                new PracticeSpots.Spot("b", 100, 200, default, Predicted: 0.6),
                new PracticeSpots.Spot("c", 100, 200, default, Predicted: 0.8),
            };

            var again = PracticeMapUpdater.Again(new OsuRuleset().RulesetInfo, spots, true).ToList();
            Assert.That(again.Select(s => s.Map).Distinct(), Is.EqualTo(new[] { "b", "c", "a" }));
            Assert.That(again.TakeWhile(s => !s.Timing).Count(), Is.EqualTo(again.Count(s => !s.Timing)), "every spot for misses first");
        }

        /// <summary>
        /// Outside a part for timing, nothing changes: a miss in a Practice map is a miss.
        /// </summary>
        [Test]
        public void TestAPartForMissesIsMissedForMisses()
        {
            for (int i = 0; i < 3; i++)
                play(missed: new[] { 50 }, part: (44, 52, 1000, false));

            Assert.That(spots.Find().Where(s => holds(s, 50)).ToList(), Has.Count.EqualTo(1));
        }
    }
}
