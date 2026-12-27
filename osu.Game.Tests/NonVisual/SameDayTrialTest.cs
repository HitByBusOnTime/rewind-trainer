// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Rewind Trainer: chance chooses which spots come back the day they were missed, to find out whether that sticks better (<see cref="SameDayTrial"/>).
    /// </summary>
    [TestFixture]
    public class SameDayTrialTest
    {
        private static readonly DateTime today = new DateTime(2026, 1, 10);

        private TemporaryNativeStorage storage = null!;

        [SetUp]
        public void SetUp() => storage = new TemporaryNativeStorage($"same-day-{Guid.NewGuid()}");

        [TearDown]
        public void TearDown()
        {
            PracticeHalves.InTests = null;
            storage.Dispose();
        }

        private static PracticeSpots.Spot spot(string map, double start, double end, DateTime? lastDay = null, bool passed = false, int tries = 3)
            => new PracticeSpots.Spot(map, start, end, today, tries, 1, LastDay: lastDay ?? today, PassedOnLastDay: passed);

        private string[] lines(string type)
        {
            using var stream = storage.GetStream(SameDayTrial.FILENAME);

            if (stream == null)
                return Array.Empty<string>();

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith($"{{\"t\":\"{type}\"", StringComparison.Ordinal)).ToArray();
        }

        [Test]
        public void TestHalfOfThemComeBack()
        {
            var spots = Enumerable.Range(0, 1000).Select(i => spot($"map{i % 40}", i * 5000, i * 5000 + 2000)).ToList();
            var drawn = new SameDayTrial(storage).Draw("osu", today, spots);

            Assert.That(drawn.Select(s => s with { SameDay = null, Due = false }), Is.EqualTo(spots), "nothing else about them changes");
            Assert.That(drawn.Count(s => s.SameDay == true), Is.InRange(440, 560));
            Assert.That(drawn.Count(s => s.Waits(today)), Is.EqualTo(drawn.Count(s => s.SameDay == false)));
            Assert.That(drawn.Count(s => s.SameDay == PracticeHalves.Has("yesterday", s.Map, s.Start)), Is.InRange(440, 560), "it has nothing to do with what comes first the next day");
            Assert.That(lines("missed"), Has.Length.EqualTo(1000), "both halves are written down");
            Assert.That(lines("missed").Count(l => l.Contains("\"again\":true", StringComparison.Ordinal)), Is.EqualTo(drawn.Count(s => s.SameDay == true)));
        }

        /// <summary>
        /// A spot grows by a few notes when the player gets stuck a bit before it. Then its start is another one, which mustn't give it the other half.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestKeepsItsHalf(bool again)
        {
            PracticeHalves.InTests = again;
            new SameDayTrial(storage).Draw("osu", today, new[] { spot("a", 10000, 12000) });
            PracticeHalves.InTests = !again;

            // As after the game was started again.
            var trial = new SameDayTrial(storage);

            bool? halfOf(string ruleset, string map, double start, double end) => trial.Draw(ruleset, today.AddDays(3), new[] { spot(map, start, end) }).Single().SameDay;

            Assert.That(trial.ComesAgain("osu", "a", 9000, 11500), Is.EqualTo(again));
            Assert.That(halfOf("osu", "a", 9000, 12500), Is.EqualTo(again), "it grew");
            Assert.That(halfOf("osu", "a-osu", 10500, 11500), Is.EqualTo(again), "the same map played in every mode");
            Assert.That(halfOf("osu", "a", 11500, 15000), Is.EqualTo(!again), "another one that only touches it");
            Assert.That(halfOf("osu", "b", 10000, 12000), Is.EqualTo(!again), "another map");
            Assert.That(halfOf("mania", "a", 10000, 12000), Is.EqualTo(!again), "another mode");
        }

        /// <summary>
        /// Once a day each, only if it was missed at the first try that day.
        /// </summary>
        [Test]
        public void TestWrittenOnceADay()
        {
            var spots = new[] { spot("a", 0, 2000), spot("b", 0, 2000, passed: true), spot("c", 0, 2000, lastDay: today.AddDays(-1)) };

            new SameDayTrial(storage).Draw("osu", today, spots);
            new SameDayTrial(storage).Draw("osu", today, spots);
            Assert.That(lines("place"), Has.Length.EqualTo(3));
            Assert.That(lines("missed"), Has.Length.EqualTo(1));
            Assert.That(lines("missed")[0], Does.Contain("\"map\":\"a\"").And.Contain("\"day\":\"2026-01-10\""));

            new SameDayTrial(storage).Draw("osu", today.AddDays(1), new[] { spot("a", 0, 2000, lastDay: today.AddDays(1)) });
            Assert.That(lines("place"), Has.Length.EqualTo(3));
            Assert.That(lines("missed"), Has.Length.EqualTo(2));
        }

        [Test]
        public void TestLinesCutOffAreLeftOut()
        {
            PracticeHalves.InTests = true;
            new SameDayTrial(storage).Draw("osu", today, new[] { spot("a", 0, 2000) });

            using (var stream = storage.GetStream(SameDayTrial.FILENAME, FileAccess.Write, FileMode.Append))
            using (var writer = new StreamWriter(stream!))
                writer.Write("{\"t\":\"missed\",\"v\":1,\"day\":\"2026-0\n");

            PracticeHalves.InTests = false;
            Assert.That(new SameDayTrial(storage).ComesAgain("osu", "a", 0, 2000), Is.True);
        }

        /// <summary>
        /// The ones that wait are in no map the day they were missed. The next day they're as all the others.
        /// </summary>
        [Test]
        public void TestWaitsUntilTomorrow()
        {
            var comesBack = spot("back", 0, 2000) with { SameDay = true };
            var waits = spot("waits", 0, 2000) with { SameDay = false };
            var untried = spot("untried", 0, 2000, lastDay: today.AddDays(-2)) with { SameDay = false };

            string[] chosen(DateTime day) => PracticeSpots.Hardest(new[] { comesBack, waits, untried }, day).Select(s => s.Map).Order(StringComparer.Ordinal).ToArray();

            Assert.That(chosen(today), Is.EqualTo(new[] { "back", "untried" }));
            Assert.That(chosen(today.AddDays(1)), Is.EqualTo(new[] { "back", "untried", "waits" }));
        }

        /// <summary>
        /// The ones that come back are first in the next map, after what's from the day before, until they were met again. Otherwise most of them wouldn't come back at all.
        /// </summary>
        [Test]
        public void TestComesBackFirst()
        {
            PracticeHalves.InTests = true;

            var hard = spot("hard", 0, 2000, lastDay: today.AddDays(-2), tries: 9);
            var missed = spot("missed", 0, 2000, tries: 1) with { TimesOnLastDay = 1 };
            var metAgain = spot("met again", 0, 2000, tries: 9) with { TimesOnLastDay = 2 };
            var passed = spot("passed", 0, 2000, passed: true) with { TimesOnLastDay = 1 };
            var yesterday = spot("yesterday", 0, 2000, lastDay: today.AddDays(-1), tries: 1) with { Yesterday = true };

            var drawn = new SameDayTrial(storage).Draw("osu", today, new[] { hard, missed, metAgain, passed, yesterday });

            Assert.That(drawn.Where(s => s.Due).Select(s => s.Map), Is.EqualTo(new[] { "missed" }));
            Assert.That(PracticeSpots.Hardest(drawn, today).Select(s => s.Map).Take(2), Is.EqualTo(new[] { "yesterday", "missed" }));
            Assert.That(PatternChain.Order(drawn).Select(s => s.Map).Take(2), Is.EqualTo(new[] { "yesterday", "missed" }));

            var again = PracticeMapUpdater.Again(new OsuRuleset().RulesetInfo, drawn.Where(s => s.Due).ToList()).ToList();
            Assert.That(again, Is.Not.Empty);
            Assert.That(again.Any(s => s.Due), Is.False, "only the first time in the map");

            PracticeHalves.InTests = false;
            Assert.That(new SameDayTrial(storage).Draw("mania", today, new[] { missed }).Single().Due, Is.False, "one that waits is never due");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TestSavedInTheMap(bool due)
        {
            var part = new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Predicted: 0.4, Leaving: true, Yesterday: false, Due: due);
            var saved = PracticePart.Decode(part.Encode());

            Assert.That((saved.Due, saved.Predicted, saved.Leaving, saved.Yesterday), Is.EqualTo((due, part.Predicted, part.Leaving, part.Yesterday)));
        }
    }
}
