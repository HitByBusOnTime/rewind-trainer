// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.IO;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
using osu.Game.Tests.Resources;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// The chance that a part is missed at its first try in a Practice map, learnt from made-up records (2026-12-20: "the objective its perfect prediction").
    /// </summary>
    [TestFixture]
    public class PartPredictionTest
    {
        private const double part_length = 4000;

        private static readonly DateTime first_day = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        private readonly List<string> lines = new List<string>();

        [SetUp]
        public void SetUp() => lines.Clear();

        private record Part(string Map, double Start)
        {
            public double End => Start + part_length;

            public PracticeSpots.Spot Spot(DateTime lastTried, bool passedLastTime = false)
                => new PracticeSpots.Spot(Map, Start, End, lastTried, 3, passedLastTime ? 1 : 0, LastDay: PracticeHistory.DayOf(lastTried), PassedOnLastDay: passedLastTime);
        }

        private void add(object line) => lines.Add(JsonConvert.SerializeObject(line));

        /// <summary>
        /// A play of the Practice map: the parts one after another, each missed at its first try there or passed.
        /// </summary>
        private void practice(DateTime at, IEnumerable<(Part part, bool missed)> shown, bool chosenByShape = false)
        {
            string id = $"p{lines.Count}";
            var placed = shown.Select((s, i) => (s.part, s.missed, at: 1000 + i * (part_length + 2000))).ToList();
            double end = placed.Count == 0 ? 1000 : placed[^1].at + part_length;

            add(new
            {
                t = "play",
                v = 21,
                id,
                at,
                ruleset = "osu",
                mod = "RO",
                mods = new[] { new { acronym = "RO" } },
                map = "practice",
                title = "Rewind Trainer - Practice [osu!: some parts]",
                start = 1000.0,
                end,
                between = 10,
                parts = placed.Select(p => new { map = p.part.Map, start = p.part.Start, end = p.part.End, at = p.at, shape = chosenByShape ? "1234" : null, countIn = 2 }),
            });

            foreach (var p in placed.Where(p => p.missed))
                add(new { t = "rewind", id, missed = p.at + part_length / 2, speed = 1.0, first = true });

            add(new { t = "end", id, reached = end, finished = true });
        }

        /// <summary>
        /// Parts that are hard or easy for the player, and stay so: missed at the first try 9 times in 10, or 3 in 20.
        /// </summary>
        private void hardAndEasy(int seed = 1, int days = 8)
        {
            var random = new Random(seed);
            var parts = Enumerable.Range(0, 30).SelectMany(m => new[] { new Part($"m{m}", 10000), new Part($"m{m}", 30000) }).ToList();
            var hard = parts.ToDictionary(p => p, _ => random.NextDouble() < 0.5);

            for (int day = 0; day < days; day++)
                practice(first_day.AddDays(day), parts.Select(p => (p, random.NextDouble() < (hard[p] ? 0.9 : 0.15))).ToList());
        }

        [Test]
        public void TestMissedAgainAndAgainIsLikelierThanPassedAgainAndAgain()
        {
            hardAndEasy();

            var missedAgain = new Part("x", 10000);
            var passedAgain = new Part("x", 30000);

            for (int day = 8; day < 11; day++)
                practice(first_day.AddDays(day), new[] { (missedAgain, true), (passedAgain, false) });

            var prediction = PartPrediction.Fit(lines);
            Assert.That(prediction.Chooses, prediction.Says);

            var chances = prediction.In("osu", first_day.AddDays(11));
            Assert.That(chances.Of(missedAgain.Spot(first_day)), Is.GreaterThan(chances.Of(passedAgain.Spot(first_day))! + 0.3), prediction.Says);
        }

        /// <summary>
        /// A part passed at the first try comes back once the player is likely to have forgotten it: after as long as they take to forget, by their record, never after a fixed time.
        /// </summary>
        [Test]
        public void TestPassedComesBackWhenLikelyForgotten()
        {
            var random = new Random(2);
            var parts = Enumerable.Range(0, 20).SelectMany(m => new[] { new Part($"m{m}", 10000), new Part($"m{m}", 30000), new Part($"m{m}", 50000) }).ToList();

            // Made-up forgetting: after a pass the chance of a miss rises from nothing to all with the days since (by a third in a day), after a miss it's 85%.
            var passedAt = new Dictionary<Part, DateTime?>();
            double[] gaps = { 0.05, 0.3, 1, 2, 5, 10, 20, 40 };
            var time = first_day;

            for (int play = 0; play < 40; play++)
            {
                time = time.AddDays(gaps[random.Next(gaps.Length)]);

                var shown = parts.Where(_ => random.NextDouble() < 0.5).Select(p =>
                {
                    double chance = passedAt.GetValueOrDefault(p) is DateTime passed ? 1 - Math.Exp(-(time - passed).TotalDays / 3) : 0.85;
                    bool missed = random.NextDouble() < chance;
                    passedAt[p] = missed ? null : time;
                    return (p, missed);
                }).ToList();

                practice(time, shown);
            }

            // The last play: five parts missed, one passed.
            var missedNow = Enumerable.Range(0, 5).Select(i => new Part("y", 10000 + i * 10000)).ToList();
            var passedNow = new Part("y", 70000);
            time = time.AddDays(1);
            practice(time, missedNow.Select(p => (p, true)).Append((passedNow, false)).ToList());

            var prediction = PartPrediction.Fit(lines);
            Assert.That(prediction.Chooses, prediction.Says);
            Assert.That(prediction.Weights.Single(w => w.name == "days since it was passed (log)").weight, Is.Positive, "it forgets after a pass");

            var spots = missedNow.Select(p => p.Spot(time)).Append(passedNow.Spot(time, true)).ToList();

            IReadOnlyList<PracticeSpots.Spot> hardestAfter(double days)
            {
                var now = time.AddDays(days);
                return PracticeSpots.Hardest(spots, PracticeHistory.DayOf(now), prediction.In("osu", now));
            }

            Assert.That(hardestAfter(1 / 24d).Select(s => s.Start), Does.Not.Contain(passedNow.Start), "just passed");
            Assert.That(hardestAfter(1 / 24d).Select(s => s.Start), Is.EquivalentTo(missedNow.Select(p => p.Start)), "the others are there");
            Assert.That(hardestAfter(60).Select(s => s.Start), Does.Contain(passedNow.Start), "likely forgotten");
            Assert.That(hardestAfter(60).Select(s => s.Start), Is.SupersetOf(missedNow.Select(p => p.Start)), "the others are still there");

            // When it comes back, from the record alone.
            double back = Enumerable.Range(1, 600).Select(i => i / 10d).Where(d => hardestAfter(d).Any(s => s.Start == passedNow.Start)).DefaultIfEmpty(double.PositiveInfinity).First();
            TestContext.Out.WriteLine($"passed: back after {back:0.0} days; {prediction.Says}");
            Assert.That(back, Is.InRange(0.5, 30));
        }

        /// <summary>
        /// What's predicted when a part is chosen goes into the Practice map with it, and from there into the record (<see cref="PracticePart.Predicted"/>).
        /// </summary>
        [Test]
        public void TestTheChanceReachesThePracticePart()
        {
            hardAndEasy();

            var prediction = PartPrediction.Fit(lines);
            Assert.That(prediction.Chooses, prediction.Says);

            var map = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();
            var ruleset = new OsuRuleset();

            var chosen = PracticeSpots.Hardest(new[] { new PracticeSpots.Spot("a", starts[40], starts[50], default, 2) }, null, prediction.In("osu", first_day.AddDays(9))).Single();
            Assert.That(chosen.Predicted, Is.InRange(0.01, 0.99));

            var (built, _, _) = PracticeMapBuilder.Build(new[] { new PracticeMapBuilder.Source(chosen, new FlatWorkingBeatmap(map).GetPlayableBeatmap(ruleset.RulesetInfo)) }, ruleset.RulesetInfo);
            Assert.That(built.PracticeParts.Single().Predicted, Is.EqualTo(chosen.Predicted));
            Assert.That(PracticePart.Decode(built.PracticeParts.Single().Encode()).Predicted, Is.EqualTo(chosen.Predicted!.Value).Within(0.0005), "saved with the map");
        }

        /// <summary>
        /// Until it predicts better than the last result alone, the parts are chosen exactly as before; with too little to learn from it predicts nothing at all.
        /// </summary>
        [Test]
        public void TestTooLittleKeepsTheChoice()
        {
            var a = new Part("a", 10000);
            var b = new Part("a", 30000);
            practice(first_day, new[] { (a, true), (b, false) });

            var prediction = PartPrediction.Fit(lines);
            Assert.That(prediction.CanPredict, Is.False, prediction.Says);
            Assert.That(prediction.Chooses, Is.False);

            var today = first_day.AddDays(1);
            var spots = new[]
            {
                new PracticeSpots.Spot("a", 10000, 14000, first_day, 4, 1),
                new PracticeSpots.Spot("a", 30000, 34000, first_day, 3, 2, PassedOnLastDay: true),
                new PracticeSpots.Spot("b", 10000, 14000, first_day.AddHours(-30), 5, 0),
                new PracticeSpots.Spot("c", 10000, 14000, today, 2, 0, LastDay: PracticeHistory.DayOf(today)),
            };

            var chances = prediction.In("osu", today);
            Assert.That(PracticeSpots.Hardest(spots, PracticeHistory.DayOf(today), chances), Is.EqualTo(PracticeSpots.Hardest(spots, PracticeHistory.DayOf(today))));

            var osu = new OsuRuleset().RulesetInfo;
            Assert.That(PracticeMapUpdater.Again(osu, spots, chances.Chooses), Is.EqualTo(PracticeMapUpdater.Again(osu, spots)));
            Assert.That(PracticeMapBuilder.Arrange(spots, chances.Chooses), Is.EqualTo(PracticeMapBuilder.Arrange(spots)));
        }

        /// <summary>
        /// While it doesn't choose yet, the choice is as before, but each part still gets its chance, to measure it by.
        /// </summary>
        [Test]
        public void TestNotChoosingStillWritesTheChanceDown()
        {
            // Every part shown once, and nothing else known: nothing tells them apart, so it can't do better than the last result alone.
            practice(first_day, new[] { (new Part("a", 10000), true), (new Part("b", 10000), false) });
            practice(first_day.AddDays(1), new[] { (new Part("a", 50000), false), (new Part("b", 50000), true) });

            var prediction = PartPrediction.Fit(lines);
            Assert.That(prediction.CanPredict, prediction.Says);
            Assert.That(prediction.Chooses, Is.False, prediction.Says);

            var spots = new[] { new PracticeSpots.Spot("a", 10000, 14000, first_day, 4, 1), new PracticeSpots.Spot("b", 10000, 14000, first_day, 4, 0) };
            var day = PracticeHistory.DayOf(first_day.AddDays(2));
            var chosen = PracticeSpots.Hardest(spots, day, prediction.In("osu", first_day.AddDays(2)));

            Assert.That(chosen.Select(s => s with { Predicted = null }), Is.EqualTo(PracticeSpots.Hardest(spots, day)));
            Assert.That(chosen.Select(s => s.Predicted), Has.All.Not.Null);
        }

        /// <summary>
        /// Once it chooses, the likeliest to be missed come first in the map, and each comes again in the endless part as often as it's predicted to be missed for each pass.
        /// </summary>
        [Test]
        public void TestLikeliestMissedFirst()
        {
            var spots = new[]
            {
                new PracticeSpots.Spot("a", 1000, 2000, first_day, Predicted: 0.5),
                new PracticeSpots.Spot("a", 5000, 6000, first_day.AddDays(1), Predicted: 0.9),
                new PracticeSpots.Spot("b", 1000, 2000, first_day.AddDays(2), Predicted: 0.75),
                new PracticeSpots.Spot("c", 1000, 2000, first_day.AddDays(3), Predicted: 0.8, PassedOnLastDay: true),
            };

            Assert.That(PracticeMapBuilder.Arrange(spots, true).Select(s => s.Predicted), Is.EqualTo(new[] { 0.9, 0.8, 0.75, 0.5 }));
            Assert.That(PracticeMapBuilder.Arrange(spots).Select(s => s.Predicted), Is.EqualTo(new[] { 0.5, 0.75, 0.9, 0.8 }), "as before: what was played longest ago first, not two of a song in a row");

            Assert.That(PracticeSpots.LikeliestMissed(spots).Select(s => s.Predicted), Is.EqualTo(new[] { 0.9, 0.8, 0.75 }),
                "at least as likely as the others on average, and the one passed the last time is as likely as those");

            var again = PracticeMapUpdater.Again(new OsuRuleset().RulesetInfo, spots, true).Select(s => s.Predicted).ToList();
            Assert.That(again.Count(c => c == 0.9), Is.EqualTo(9));
            Assert.That(again.Count(c => c == 0.75), Is.EqualTo(3));
            Assert.That(again.Count(c => c == 0.8), Is.EqualTo(4), "back by its chance, although it was passed the last time");
            Assert.That(again.Count(c => c == 0.5), Is.EqualTo(1));
        }

        /// <summary>
        /// How well it predicts the player's own record, on maps it didn't learn from: put a copy of practice-log.jsonl in a folder and set ZZ_PREDICT to it.
        /// </summary>
        [Test]
        [Explicit("Reads a copy of the player's record")]
        public void TestOnTheRecord()
        {
            string? folder = Environment.GetEnvironmentVariable("ZZ_PREDICT");

            if (folder == null)
            {
                Assert.Ignore("ZZ_PREDICT isn't set");
                return;
            }

            IReadOnlyList<string> record = File.ReadAllLines(Path.Combine(folder, "practice-log.jsonl"));
            string notes = Path.Combine(folder, "practice-notes.jsonl");

            // As the game reads it (PracticeHistory.AllLines); ZZ_MARK=0 leaves the older rules unmarked.
            if (File.Exists(notes) && Environment.GetEnvironmentVariable("ZZ_MARK") != "0")
                record = PracticeHistory.MarkOldRules(record, File.ReadLines(notes));

            var report = new StringBuilder();

            foreach (var (folds, name) in new[] { ((int?)null, "groups of maps"), (int.MaxValue, "each map left out alone") })
            {
                var took = System.Diagnostics.Stopwatch.StartNew();
                var prediction = PartPrediction.Fit(record, folds);

                report.AppendLine(CultureInfo.InvariantCulture, $"{name} ({took.Elapsed.TotalSeconds:0.0} s): {prediction.Says}");
                report.AppendLine(CultureInfo.InvariantCulture, $"  gain {prediction.Gain:0.00} nats over the last result alone, spread {prediction.GainSpread:0.00}, ridge {prediction.Ridge:0.###}");
                report.AppendLine("  weights: " + string.Join(", ", prediction.Weights.Select(w => string.Create(CultureInfo.InvariantCulture, $"{w.name} {w.weight:+0.000;-0.000}"))));
            }

            File.WriteAllText(Path.Combine(folder, "predict-parts.txt"), report.ToString());
            TestContext.Out.WriteLine(report.ToString());
        }

        private static Beatmap decode(Stream stream)
        {
            using var reader = new LineBufferedReader(stream);
            return osu.Game.Beatmaps.Formats.Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
        }
    }
}
