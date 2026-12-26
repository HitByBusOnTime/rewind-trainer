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
    /// Which parts of a Practice map are played with Hidden (<see cref="HiddenSigns"/>, 2026-12-26: "make it so some parts in the practice maps use the hidden mod when necesary for better improvement
    /// if there its a sign that can be more usefull for improvement on some section").
    /// </summary>
    [TestFixture]
    public class HiddenSignsTest
    {
        private const int notes = 100;

        private readonly List<string> lines = new List<string>();
        private readonly List<string> noteLines = new List<string>();
        private int day;

        [SetUp]
        public void SetUp()
        {
            day = 0;
            // The same in every run, whichever tests ran before.
            random = new Random(1);
            lines.Clear();
            noteLines.Clear();
            PracticeHalves.InTests = true;
        }

        [TearDown]
        public void TearDown() => PracticeHalves.InTests = null;

        /// <summary>
        /// Every note from 60 on comes much faster after the one before.
        /// </summary>
        private static double startOf(int note) => 1000 + Math.Min(note, 60) * 500 + Math.Max(0, note - 60) * 120;

        private static DateTime dateOf(int day) => new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day);

        private Random random = null!;

        /// <param name="late">How late each note is pressed, next to the others.</param>
        /// <param name="missed">Which are missed at the first try.</param>
        /// <param name="sameDay">Whether it's the same day as the play before.</param>
        /// <param name="hidden">Whether it's the Practice map, with the notes from 10 to 20 as its only part, and whether that was played with Hidden.</param>
        private void play(Func<int, double>? late = null, Func<int, bool>? missed = null, bool sameDay = false, bool? hidden = null)
        {
            string id = $"p{lines.Count}";
            bool practice = hidden != null;
            int[] played = practice ? Enumerable.Range(10, 11).ToArray() : Enumerable.Range(0, notes).ToArray();
            double shift = practice ? 2000 - startOf(10) : 0;

            add(lines, new
            {
                t = "play", v = 27, id, at = dateOf(sameDay ? day : ++day), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } },
                map = practice ? "practice" : "map", title = "song [hard]", stars = 4, start = startOf(played[0]) + shift, end = startOf(played[^1]) + shift,
                parts = practice ? new object[] { new { map = "map", start = startOf(10), end = startOf(20), at = 2000, hidden } } : null
            });

            foreach (int i in played.Where(i => missed?.Invoke(i) == true))
            {
                add(lines, new { t = "rewind", id, missed = startOf(i) + shift, speed = 1, first = true });
                add(lines, new { t = "section", id, start = startOf(i - 1) + shift, end = startOf(i + 1) + shift });
                add(lines, new { t = "clean", id, from = startOf(i - 1) + shift, speed = 1, next = (double?)null });
            }

            add(lines, new { t = "end", id, reached = startOf(played[^1]) + shift, finished = true });
            add(noteLines, new
            {
                t = "notes", id, ruleset = "osu",
                tries = played.Select(i => missed?.Invoke(i) == true
                    ? new object?[] { startOf(i) + shift, null, 1, 1 }
                    // Everything is 10 ms late in this play, which says nothing.
                    : new object?[] { startOf(i) + shift, 10 + random.Next(-20, 21) + (late?.Invoke(i) ?? 0), 0, 1 }),
            });

            static void add(List<string> to, object line) => to.Add(JsonConvert.SerializeObject(line));
        }

        private static PracticeSpots.Map mapOf()
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = Enumerable.Range(0, notes).Select(i => (HitObject)new HitCircle { StartTime = startOf(i), Position = new Vector2(100 + i % 2 * 150, 200) }).ToList(),
            };

            foreach (var hitObject in beatmap.HitObjects)
                hitObject.ApplyDefaults(beatmap.ControlPointInfo, beatmap.Difficulty);

            return new PracticeSpots.Map(beatmap, beatmap);
        }

        private PracticeSpots spots => new PracticeSpots(lines, "osu", 0, hash => hash == "map" ? mapOf() : null);

        private static PracticeSpots.Spot spotOf(int from, int to) => new PracticeSpots.Spot("map", startOf(from), startOf(to), default);

        /// <param name="spot">The part.</param>
        /// <param name="days">How many days after the last play it is.</param>
        private bool? hidden(PracticeSpots.Spot spot, int days = 1)
        {
            var here = spots;
            return here.HiddenIn(here.HiddenSignsOf(noteLines), spot, PracticeHistory.DayOf(dateOf(day + days)));
        }

        [Test]
        public void TestLateWithTimeEnough()
        {
            Func<int, double> late = i => i is >= 10 and <= 20 ? 40 : 0;

            play(late);
            Assert.That(hidden(spotOf(10, 20)), Is.Null, "once can be a bad day");

            play(late, sameDay: true);
            Assert.That(hidden(spotOf(10, 20)), Is.Null, "the rest of that day as well");

            play(late);
            Assert.That(hidden(spotOf(10, 20)), Is.True);
            Assert.That(hidden(spotOf(30, 40)), Is.Null, "where they weren't late");

            play();
            Assert.That(hidden(spotOf(10, 20)), Is.Null, "not on the last day");
        }

        /// <summary>
        /// Where it's fast it's the hand that's late, and seeing less doesn't help that.
        /// </summary>
        [Test]
        public void TestNotLateWhereItsHard()
        {
            play(i => i >= 75 ? 40 : 0);
            play(i => i >= 75 ? 40 : 0);
            Assert.That(hidden(spotOf(76, 90)), Is.Null);
        }

        [Test]
        public void TestLateEverywhereSaysNothing()
        {
            play(_ => 60);
            play(_ => 60);
            Assert.That(new[] { 5, 20, 35, 45 }.Select(i => hidden(spotOf(i, i + 8))), Has.All.Null);
        }

        /// <summary>
        /// Passed on one day and missed on the next is mostly chance.
        /// </summary>
        [Test]
        public void TestMissedAgainIsNoSign()
        {
            play();
            play(missed: i => i == 15);
            play();
            play(missed: i => i == 15);
            Assert.That(hidden(spotOf(13, 17)), Is.Null);
        }

        /// <summary>
        /// "make it to be like SS hiden in the practice maps or 10% acuracy hidden when its needed" (2026-12-26).
        /// </summary>
        [Test]
        public void TestAnyPartCanBe()
        {
            Func<int, double> late = i => i is >= 10 and <= 20 ? 40 : 0;
            play(late);
            play(late);

            Assert.That(hidden(spotOf(10, 20) with { Foundation = true }), Is.True, "also where only an SS will do");
            Assert.That(hidden(spotOf(10, 20) with { Timing = true }), Is.True, "or only the best hits");
            Assert.That(hidden(spotOf(10, 20) with { Jumps = 12 }), Is.Null, "faster than what was played");
        }

        /// <summary>
        /// The day after it was played with Hidden it's played as usual, to see what was learnt. Then with it again, if that's still needed.
        /// </summary>
        [Test]
        public void TestShownAgainTheDayAfter()
        {
            Func<int, double> late = i => i is >= 10 and <= 20 ? 40 : 0;
            var there = spotOf(10, 20);
            play(late);
            play(late);

            play(hidden: true);
            there = there with { LastDay = PracticeHistory.DayOf(dateOf(day)) };
            Assert.That(hidden(there, 0), Is.True, "still on the same day");
            Assert.That(hidden(there), Is.False, "the day after");
            Assert.That(hidden(there, 5), Is.False, "whenever that is");

            play(late, hidden: false);
            there = there with { LastDay = PracticeHistory.DayOf(dateOf(day)) };
            Assert.That(hidden(there), Is.True, "still late without it");
        }

        /// <summary>
        /// With Hidden they're late for another reason.
        /// </summary>
        [Test]
        public void TestLateWithHiddenIsNoSign()
        {
            Func<int, double> late = i => i is >= 10 and <= 20 ? 40 : 0;
            var signs = HiddenSigns.Of(Array.Empty<Newtonsoft.Json.Linq.JObject>(), new Dictionary<string, IReadOnlyList<(double, double?)>>());
            Assert.That(signs.IsLateAt("map", _ => true), Is.False, "nothing played");

            play();
            play();
            play(late, hidden: true);
            play(late, hidden: true);
            Assert.That(hidden(spotOf(10, 20)), Is.Null);
        }

        [Test]
        public void TestOnlyHalfOfThePlaces()
        {
            Func<int, double> late = i => i is >= 10 and <= 20 ? 40 : 0;
            play(late);
            play(late);

            PracticeHalves.InTests = false;
            Assert.That(hidden(spotOf(10, 20)), Is.False, "the other half: there's a sign, but it's played as usual");

            // It was in this half before, by its first note then.
            play(hidden: true);
            play(late, hidden: false);
            Assert.That(hidden(spotOf(9, 20) with { LastDay = PracticeHistory.DayOf(dateOf(day)) }), Is.True, "stays in its half");

            PracticeHalves.InTests = null;
            var signs = new HiddenSigns(Array.Empty<HiddenSigns.Press>(), Array.Empty<HiddenSigns.Shown>());
            Assert.That(Enumerable.Range(0, 1000).Count(i => signs.For(new PracticeSpots.Spot($"map{i % 10}", i * 700, i * 700 + 3000, default), true, dateOf(0)) == true), Is.InRange(440, 560));
        }

        [TestCase(true)]
        [TestCase(false)]
        [TestCase(null)]
        public void TestSavedInTheMap(bool? hidden)
        {
            var part = new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Predicted: 0.4, Accuracy: 0.5, Hidden: hidden);
            var saved = PracticePart.Decode(part.Encode());

            Assert.That(saved.Hidden, Is.EqualTo(hidden));
            Assert.That(saved.Accuracy, Is.EqualTo(0.5));
        }

        [Test]
        public void TestWhatsSaid()
        {
            var part = new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Accuracy: 0.5, Hidden: true);

            Assert.That(PartSign.TextFor(part, true, true), Is.EqualTo("Accuracy 50% Hidden"));
            Assert.That(PartSign.TextFor(part, true, false), Is.EqualTo("Hidden"));
            Assert.That(PartSign.TextFor(part, false, true), Is.EqualTo("Accuracy 50%"), "with mods it doesn't go with");
            Assert.That(PartSign.TextFor(part with { Accuracy = null, Hidden = false }, true, true), Is.Null);

            Assert.That(FoundationSign.TextOf(FoundationSign.KindOf(part with { Foundation = true }, true)), Is.EqualTo("SS Hidden"));
            Assert.That(FoundationSign.TextOf(FoundationSign.KindOf(part with { Foundation = true }, false)), Is.EqualTo("SS"));
            Assert.That(FoundationSign.KindOf(part, true), Is.EqualTo(FoundationSign.Kind.Any));
        }
    }
}
