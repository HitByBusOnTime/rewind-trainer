// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Rewind Trainer: spots practised on many days give their room in the Practice map to as hard ones that teach more, and half of them rest (<see cref="PracticeSpots.WithRests"/>).
    /// </summary>
    [TestFixture]
    public class WornSpotsTest
    {
        private static readonly DateTime today = new DateTime(2026, 1, 10);

        [TearDown]
        public void TearDown() => PracticeHalves.InTests = null;

        /// <param name="map">Its map, which is its name here.</param>
        /// <param name="missed">How likely it's missed.</param>
        /// <param name="days">On how many days it was practised.</param>
        /// <param name="notes">How many notes it has.</param>
        private static PracticeSpots.Spot spot(string map, double missed, int days, int notes = 12)
            => new PracticeSpots.Spot(map, 1000, 1000 + notes * 200, today.AddDays(-2), days, 0, LastDay: today.AddDays(-2), Notes: notes, Predicted: missed);

        /// <summary>
        /// Two that were practised for long, two that are as good as new, one with few notes, and some that are easier.
        /// </summary>
        private static PracticeSpots.Spot[] spots => new[]
        {
            spot("worn", 0.95, 12, 30), spot("worn too", 0.93, 9, 25), spot("few notes", 0.9, 1, 4), spot("new", 0.85, 1), spot("third day", 0.88, 2),
            spot("easy", 0.3, 1), spot("easier", 0.2, 1), spot("easiest", 0.1, 3),
        };

        private static string[] names(IEnumerable<PracticeSpots.Spot> all) => all.Select(s => s.Map).ToArray();

        /// <summary>
        /// Each takes a second, and two seconds fit.
        /// </summary>
        private static IReadOnlyList<PracticeSpots.Spot> drawn(IReadOnlyList<PracticeSpots.Spot> all, double? length = 2000) => PracticeSpots.WithRests(all, today, _ => 1000, length);

        [Test]
        public void TestEachDayTeachesLess()
        {
            Assert.That(spot("a", 0.9, 2).Gain, Is.LessThan(spot("a", 0.9, 1).Gain));
            Assert.That(spot("a", 0.9, 12).Gain, Is.LessThan(spot("a", 0.6, 1).Gain), "even at a far harder one");
            Assert.That(spot("a", 0.9, 3).Gain, Is.GreaterThan(spot("a", 0.6, 3).Gain), "the harder one of two that came as often");
            Assert.That(spot("a", 0.9, 1).Gain + spot("a", 0.9, 2).Gain + spot("a", 0.9, 3).Gain, Is.EqualTo(2 * spot("a", 0.9, 1).Gain).Within(1e-9), "each doubling teaches the same");
            Assert.That(spot("a", 0.9, 0).Gain, Is.EqualTo(spot("a", 0.9, 1).Gain), "never tried");
            Assert.That(spot("a", 1, 1).Gain, Is.InRange(1, 10), "a certain miss isn't worth everything");
        }

        [Test]
        public void TestOthersComeInTheirPlace()
        {
            PracticeHalves.InTests = true;

            Assert.That(names(PracticeSpots.LikeliestMissed(spots)), Is.EqualTo(new[] { "worn", "worn too", "few notes", "third day", "new" }), "as it was before");

            var after = drawn(spots);

            Assert.That(names(PracticeSpots.LikeliestMissed(after).Where(s => !s.Waits(today))), Is.EqualTo(new[] { "new", "third day", "few notes" }), "few notes come last");
            Assert.That(names(after.Where(s => s.Rests == true)), Is.EqualTo(new[] { "worn", "worn too" }));
            Assert.That(names(after.Where(s => s.Rests == null)), Has.Length.EqualTo(6));
            Assert.That(after.Select(s => s with { Rests = null, Place = null }), Is.EqualTo(spots), "nothing else about them changes");
        }

        [Test]
        public void TestTheOtherHalfStaysWhereItWas()
        {
            PracticeHalves.InTests = false;

            var after = drawn(spots);

            Assert.That(names(PracticeSpots.LikeliestMissed(after)), Is.EqualTo(new[] { "worn", "worn too", "new", "third day", "few notes" }));
            Assert.That(names(after.Where(s => s.Rests == false)), Is.EqualTo(new[] { "worn", "worn too" }));
            Assert.That(after.Any(s => s.Waits(today)), Is.False);
        }

        /// <summary>
        /// It's back where it was after as many days as it was practised on.
        /// </summary>
        [TestCase(1, true)]
        [TestCase(12, true)]
        [TestCase(13, false)]
        [TestCase(40, false)]
        public void TestRestsForAsLongAsItWasPractised(int daysAgo, bool rests)
        {
            PracticeHalves.InTests = true;

            var after = drawn(spots.Select(s => s.Map == "worn" ? s with { LastDay = today.AddDays(-daysAgo) } : s).ToArray());

            Assert.That(after.Single(s => s.Map == "worn").Rests, Is.EqualTo(rests));
            Assert.That(names(PracticeSpots.Hardest(after, today).OrderByDescending(s => s.Order)), rests ? Does.Not.Contain("worn") : Does.Contain("worn"));
            Assert.That(PracticeSpots.LikeliestMissed(after).First(s => !s.Waits(today)).Map, Is.EqualTo(rests ? "new" : "worn"));
            Assert.That(after.Single(s => s.Map == "worn too").Rests, Is.True, "the other one still rests");
        }

        /// <summary>
        /// What else is in the map, like parts chosen by the shapes of their notes, comes after as many spots as before.
        /// </summary>
        [TestCase(true, 3)]
        [TestCase(false, 3)]
        public void TestTheyOnlyChangePlacesAmongThemselves(bool rests, int before)
        {
            PracticeHalves.InTests = rests;

            var other = new PracticeSpots.Spot("other", 0, 3000, default, Chosen: "1234", Predicted: 0.89);
            int spotsBefore(IEnumerable<PracticeSpots.Spot> all) => all.Where(s => !s.Waits(today)).Append(other).OrderByDescending(s => s.Order).TakeWhile(s => s != other).Count();

            Assert.That(spotsBefore(PracticeSpots.LikeliestMissed(spots)), Is.EqualTo(before));
            Assert.That(spotsBefore(PracticeSpots.LikeliestMissed(drawn(spots))), Is.EqualTo(before));
            Assert.That(drawn(spots).Select(s => s.Predicted), Is.EqualTo(spots.Select(s => s.Predicted)), "their own chance is still what's written down with them");
        }

        [Test]
        public void TestNothingRestsWithRoomForAll()
        {
            PracticeHalves.InTests = true;

            Assert.That(drawn(spots, 5000).Select(s => s.Rests), Has.All.Null);
            Assert.That(drawn(spots, null).Select(s => s.Rests), Has.All.Null, "no length to go by");
            Assert.That(drawn(Array.Empty<PracticeSpots.Spot>()), Is.Empty);
            Assert.That(drawn(new[] { spots[0] }, 10).Single().Rests, Is.Null, "the only one");
        }

        /// <summary>
        /// Whether what was missed today comes back is for the same-day trial, which would be spoilt otherwise.
        /// </summary>
        [Test]
        public void TestWhatWasTriedTodayDoesntRest()
        {
            PracticeHalves.InTests = true;

            var after = drawn(spots.Select(s => s.Map == "worn" ? s with { LastDay = today } : s).ToArray());
            Assert.That(names(after.Where(s => s.Rests != null)), Is.EqualTo(new[] { "worn too" }));
        }

        [Test]
        public void TestRestingOnesArentBackBeforeOthers()
        {
            var all = new[] { spot("rests", 0.95, 12) with { Rests = true }, spot("due", 0.5, 1) with { SameDay = true, Due = true }, spot("yesterday", 0.4, 1) with { Yesterday = true }, spot("hard", 0.9, 1) };

            Assert.That(names(PracticeSpots.Hardest(all, today)).Take(2), Is.EqualTo(new[] { "yesterday", "due" }));
            Assert.That(names(PracticeSpots.Hardest(all, today)), Does.Not.Contain("rests"));
        }

        [Test]
        public void TestHalfOfThemRest()
        {
            var many = Enumerable.Range(0, 400).Select(i => spot($"map{i}", 0.95, 12) with { Start = i * 700 }).Concat(Enumerable.Range(0, 400).Select(i => spot($"new{i}", 0.9, 1)))
                                 .Concat(Enumerable.Range(0, 400).Select(i => spot($"easy{i}", 0.1, 1))).ToList();

            var after = drawn(many, 400_000);

            Assert.That(after.Count(s => s.Rests != null), Is.EqualTo(400));
            Assert.That(after.Count(s => s.Rests == true), Is.InRange(165, 235));
            Assert.That(after.Where(s => s.Rests != null).Count(s => s.Rests == PracticeHalves.Has("yesterday", s.Map, s.Start)), Is.InRange(165, 235), "it has nothing to do with the other trials");
            Assert.That(after.Where(s => s.Rests != null).Count(s => s.Rests == PracticeHalves.Has("sameday", s.Map, s.Start)), Is.InRange(165, 235));
        }

        [Test]
        public void TestWrittenDownOnceADay()
        {
            using var storage = new TemporaryNativeStorage($"worn-{Guid.NewGuid()}");
            var all = new[] { spot("rests", 0.95, 12, 30) with { Rests = true }, spot("stays", 0.9, 9) with { Rests = false }, spot("hard", 0.8, 1) };

            new WornRecord(storage).Write("osu", today, all);
            new WornRecord(storage).Write("osu", today, all.Select(s => s with { Predicted = 0.5 }));

            var written = lines();
            Assert.That(written.Select(l => ((string?)l["map"], (bool?)l["rests"], (int?)l["notes"], (int?)l["tries"])), Is.EqualTo(new (string?, bool?, int?, int?)[] { ("rests", true, 30, 12), ("stays", false, 12, 9) }));
            Assert.That((double?)written[0]["missed"], Is.EqualTo(0.95));
            Assert.That(written.Select(l => (bool?)l["half"]), Is.EqualTo(all.Take(2).Select(s => (bool?)PracticeHalves.Has("worn", s.Map, s.Start))), "which half it's in, also when it's back");

            new WornRecord(storage).Write("osu", today.AddDays(1), all);
            Assert.That(lines(), Has.Length.EqualTo(4));

            JObject[] lines()
            {
                using var stream = storage.GetStream(WornRecord.FILENAME);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToArray();
            }
        }

        [Test]
        public void TestNotesAreCounted()
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = Enumerable.Range(0, 100).Select(i => (HitObject)new HitCircle { StartTime = 1000 + i * 300, Position = new Vector2(100 + i % 5 * 20, 100 + i % 7 * 20) }).ToList(),
            };

            string[] record =
            {
                JsonConvert.SerializeObject(new
                {
                    t = "play", v = 30, id = "p", at = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } }, map = "m",
                    title = "song [hard]", stars = 4, start = 1000, end = 30700, speedsUp = true
                }),
                JsonConvert.SerializeObject(new { t = "rewind", id = "p", missed = 1000 + 24 * 300, speed = 1, hit = 4 }),
                JsonConvert.SerializeObject(new { t = "section", id = "p", start = 1000 + 20 * 300, end = 1000 + 26 * 300 + 1 }),
                JsonConvert.SerializeObject(new { t = "clean", id = "p", from = 1000 + 20 * 300, speed = 1, next = (double?)null }),
                JsonConvert.SerializeObject(new { t = "end", id = "p", reached = 30700, finished = true }),
            };

            var found = new PracticeSpots(record, "osu", 0, _ => new PracticeSpots.Map(beatmap, beatmap)).Find().Single();

            Assert.That(found.Notes, Is.EqualTo(Math.Round((found.End - found.Start) / 300) + 1).And.GreaterThan(1));
        }
    }
}
