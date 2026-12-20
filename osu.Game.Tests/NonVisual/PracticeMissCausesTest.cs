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
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// The parts chosen by their shapes go to what the player misses for (2026-12-20, "the objective its perfect prediction"): the causes of their misses
    /// (<see cref="MissCauses"/>) in the shares they have, each part the most missed of its cause. Before any cause was recorded, the choice is as it was.
    /// </summary>
    [TestFixture]
    public class PracticeMissCausesTest
    {
        private static List<ShapeCatalog.Try> triesOf(int seed, int count, Func<int[], string?> causeOf)
        {
            var random = new Random(seed);
            var parts = ShapeCatalog.PartsOf(0);

            return Enumerable.Range(0, count).Select(i =>
            {
                int[] shape = Enumerable.Range(0, ShapeCatalog.STEPS * parts.Count).Select(k => random.Next(parts[k % parts.Count].Values.Length)).ToArray();
                bool missed = random.NextDouble() < 0.1;

                return new ShapeCatalog.Try("map" + i % 6, shape, false, 0.1, 1, 4, missed, Cause: missed ? causeOf(shape) : null);
            }).ToList();
        }

        private static bool farJumpLast(int[] shape) => shape[(ShapeCatalog.STEPS - 1) * 4 + 1] == 4;

        /// <summary>
        /// Far jumps are missed for aim four times out of five, the rest for timing as often: the shares are of all misses with a cause,
        /// and the shapes tell which cause a miss has where.
        /// </summary>
        [Test]
        public void TestCatalogLearnsWhatEachShapeIsMissedFor()
        {
            var random = new Random(2);
            var tries = triesOf(1, 40000, shape => random.NextDouble() < 0.8 == farJumpLast(shape) ? MissCauses.AIM : MissCauses.TIMING);
            var catalog = ShapeCatalog.Fit(0, tries);
            var missed = tries.Where(t => t.Missed).ToList();

            Assert.That(catalog.CauseShares.Keys, Is.EquivalentTo(new[] { MissCauses.AIM, MissCauses.TIMING }));
            Assert.That(catalog.CauseShares[MissCauses.AIM], Is.EqualTo(missed.Count(t => t.Cause == MissCauses.AIM) / (double)missed.Count).Within(1e-9));
            Assert.That(catalog.CauseGain, Is.GreaterThan(0));

            double far = missed.Where(t => farJumpLast(t.Shape)).Average(t => catalog.ShareOf(MissCauses.AIM, t.Shape));
            double rest = missed.Where(t => !farJumpLast(t.Shape)).Average(t => catalog.ShareOf(MissCauses.AIM, t.Shape));

            Assert.That(far, Is.InRange(0.65, 0.9), "aim at far jumps");
            Assert.That(rest, Is.InRange(0.1, 0.35), "aim elsewhere");
            Assert.That(missed.Take(500).Select(t => catalog.ShareOf(MissCauses.AIM, t.Shape) + catalog.ShareOf(MissCauses.TIMING, t.Shape)), Has.All.EqualTo(1).Within(1e-9));

            var (loaded, _) = ShapeCatalog.Load(catalog.Save("these plays"), 0, "these plays")!.Value;

            Assert.That(loaded.CauseShares, Is.EquivalentTo(catalog.CauseShares));
            Assert.That(loaded.CauseGain, Is.EqualTo(catalog.CauseGain));
            Assert.That(loaded.CausesPlayed.Count, Is.EqualTo(catalog.CausesPlayed.Count));
            Assert.That(missed.Take(500).Select(t => loaded.ShareOf(MissCauses.AIM, t.Shape)), Is.EqualTo(missed.Take(500).Select(t => catalog.ShareOf(MissCauses.AIM, t.Shape))));
        }

        /// <summary>
        /// The causes come in shares whatever the shape: those shares, and nothing learnt.
        /// </summary>
        [Test]
        public void TestCausesNotTiedToShapesAreTheirShares()
        {
            var random = new Random(3);
            var tries = triesOf(4, 20000, _ => random.NextDouble() < 0.7 ? MissCauses.NONE : MissCauses.AIM);
            var catalog = ShapeCatalog.Fit(0, tries);

            Assert.That(catalog.CauseGain, Is.Zero);
            Assert.That(tries.Where(t => t.Missed).Select(t => catalog.ShareOf(MissCauses.NONE, t.Shape)), Has.All.EqualTo(catalog.CauseShares[MissCauses.NONE]));
        }

        /// <summary>
        /// Every play before 2026-12-20 has no cause: no shares, and nothing of any cause.
        /// </summary>
        [Test]
        public void TestNoCausesNoShares()
        {
            var tries = triesOf(5, 5000, _ => null);
            var catalog = ShapeCatalog.Fit(0, tries);

            Assert.That(catalog.CauseShares, Is.Empty);
            Assert.That(catalog.CauseGain, Is.Zero);
            Assert.That(catalog.ShareOf(MissCauses.AIM, tries[0].Shape), Is.Zero);
        }

        /// <summary>
        /// The cause of each first-try miss is read from its line in the record; a miss written before causes were has none.
        /// </summary>
        [Test]
        public void TestCausesAreReadFromTheRecord()
        {
            var lines = new List<string>();
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = Enumerable.Range(0, 100).Select(i => (HitObject)new HitCircle { StartTime = 1000 + i * 300, Position = new Vector2(100 + i % 5 * 20, 100 + i % 7 * 20) }).ToList(),
            };
            var map = new PracticeSpots.Map(beatmap, beatmap);

            void normal(int day, params (int note, string? cause)[] missed)
            {
                string id = $"n{day}";

                lines.Add(JsonConvert.SerializeObject(new
                {
                    t = "play", v = 20, id, at = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day), ruleset = "osu", mod = (string?)null,
                    mods = Array.Empty<object>(), map = "a", title = "song a [hard]", stars = 4, start = 1000, end = 1000 + 99 * 300, speedsUp = false,
                }));

                foreach (var (note, cause) in missed)
                {
                    double at = 1000 + note * 300;
                    lines.Add(cause == null
                        ? JsonConvert.SerializeObject(new { t = "slip", id, from = at + 100, missed = at, speed = 1, first = true, repeating = false })
                        : JsonConvert.SerializeObject(new { t = "slip", id, from = at + 100, missed = at, speed = 1, first = true, repeating = false, cause }));
                }

                lines.Add(JsonConvert.SerializeObject(new { t = "end", id, reached = 1000 + 99 * 300, finished = true }));
            }

            normal(1, (10, null), (40, null));
            normal(2, (10, MissCauses.AIM), (40, MissCauses.TIMING), (70, MissCauses.NONE));

            var tries = new PracticeSpots(lines, "osu", 0, hash => hash == "a" ? map : null).ShapeTries();
            var missedTries = tries.Where(t => t.Missed).Select(t => (note: (int)Math.Round((t.Time - 1000) / 300), t.Cause)).ToList();

            Assert.That(missedTries, Is.EquivalentTo(new[] { (10, (string?)null), (40, null), (10, MissCauses.AIM), (40, MissCauses.TIMING), (70, MissCauses.NONE) }));
            Assert.That(tries.Where(t => !t.Missed).Select(t => t.Cause), Has.All.Null);
        }

        private static PracticeSpots.Spot spot(string map, double start) => new PracticeSpots.Spot(map, start, start + 1000, default);

        /// <summary>
        /// Four parts for misses half for aim, a quarter each for timing and none: two of aim, one of each of the others, each the most missed of its cause,
        /// never the same notes twice.
        /// </summary>
        [Test]
        public void TestPartsGoToTheCausesInTheirShares()
        {
            var shares = new Dictionary<string, double> { [MissCauses.AIM] = 0.5, [MissCauses.TIMING] = 0.25, [MissCauses.NONE] = 0.25 };

            // The most missed of all for aim is also the most missed for timing.
            var candidates = new Dictionary<string, (PracticeSpots.Spot spot, double misses)[]>
            {
                [MissCauses.AIM] = new[] { (spot("x", 0), 9.0), (spot("y", 0), 8.0), (spot("z", 0), 7.0) },
                [MissCauses.TIMING] = new[] { (spot("x", 500), 6.0), (spot("w", 0), 5.0), (spot("v", 0), 1.0) },
                [MissCauses.NONE] = new[] { (spot("u", 0), 0.5), (spot("t", 0), 0.4) },
            };

            var chosen = PracticeMapUpdater.ByCause(shares, 4, cause => candidates[cause!]);

            Assert.That(chosen.Select(c => (c.spot.Map, c.cause)), Is.EquivalentTo(new[] { ("x", MissCauses.AIM), ("y", MissCauses.AIM), ("w", MissCauses.TIMING), ("u", MissCauses.NONE) }));
            Assert.That(chosen.First().spot.Map, Is.EqualTo("x"), "the most missed of the largest share first");
        }

        /// <summary>
        /// With no cause recorded it chooses as it always did: the most missed parts.
        /// </summary>
        [Test]
        public void TestWithoutCausesTheChoiceIsAsBefore()
        {
            var all = new[] { (spot("a", 0), 3.0), (spot("b", 0), 7.0), (spot("c", 0), 5.0), (spot("d", 0), 1.0) };
            string?[] asked = { "nothing yet" };

            var chosen = PracticeMapUpdater.ByCause(new Dictionary<string, double>(), 3, cause =>
            {
                asked[0] = cause;
                return all;
            });

            Assert.That(asked[0], Is.Null, "asked for all misses");
            Assert.That(chosen.Select(c => (c.spot, c.misses)), Is.EqualTo(all.OrderByDescending(p => p.Item2).Take(3)));
            Assert.That(chosen.Select(c => c.cause), Has.All.Null);
        }
    }
}
