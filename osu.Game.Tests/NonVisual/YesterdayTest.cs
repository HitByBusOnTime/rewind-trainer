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
using osu.Game.Database;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Rewind Trainer: what the player got stuck at the last day they played comes first in the Practice map (<see cref="PracticeSpots.StuckYesterday"/>).
    /// </summary>
    [TestFixture]
    public class YesterdayTest
    {
        private const int notes = 100;

        private readonly List<string> lines = new List<string>();
        private readonly Dictionary<string, PracticeSpots.Map> maps = new Dictionary<string, PracticeSpots.Map>();

        [SetUp]
        public void SetUp()
        {
            PracticeHalves.InTests = true;
            lines.Clear();
            maps.Clear();

            foreach (string name in new[] { "a", "b", "c" })
            {
                var beatmap = new Beatmap
                {
                    BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                    HitObjects = Enumerable.Range(0, notes).Select(i => (HitObject)new HitCircle { StartTime = at(i), Position = new Vector2(100 + i % 5 * 20 + name[0], 100 + i % 7 * 20) }).ToList(),
                };

                maps[name] = new PracticeSpots.Map(beatmap, beatmap);
            }
        }

        [TearDown]
        public void TearDown() => PracticeHalves.InTests = null;

        private static double at(int note) => 1000 + note * 300;

        private static DateTime noonOf(int day) => new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day);

        private static DateTime dayOf(int day) => PracticeHistory.DayOf(noonOf(day));

        private void add(object line) => lines.Add(JsonConvert.SerializeObject(line));

        /// <param name="day">The day it's played on.</param>
        /// <param name="map">The map.</param>
        /// <param name="stuck">The first note of each spot of seven the player gets stuck at.</param>
        private void play(int day, string map, params int[] stuck)
        {
            string id = $"p{lines.Count}";

            add(new { t = "play", v = 28, id, at = noonOf(day).AddMinutes(lines.Count), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } }, map, title = $"song {map} [hard]", stars = 4, start = at(0), end = at(notes - 1), speedsUp = true });

            foreach (int first in stuck)
            {
                add(new { t = "rewind", id, missed = at(first + 4), speed = 1, hit = 4 });
                add(new { t = "section", id, start = at(first), end = at(first + 6) + 1 });
                add(new { t = "clean", id, from = at(first), speed = 1, next = (double?)null });
            }

            add(new { t = "end", id, reached = at(notes - 1), finished = true });
        }

        private PracticeSpots spots => new PracticeSpots(lines, "osu", 0, hash => maps.GetValueOrDefault(hash));

        private IReadOnlyList<PracticeSpots.Spot> onDay(int day) => spots.StuckYesterday(spots.Find(), dayOf(day));

        private string[] back(int day) => onDay(day).Where(s => s.Yesterday == true).Select(s => $"{s.Map}{Math.Round((s.Start - at(0)) / 300)}").Order(StringComparer.Ordinal).ToArray();

        [Test]
        public void TestOnlyWhatsFromTheLastDay()
        {
            play(1, "a", 10);
            play(2, "b", 20, 60);

            Assert.That(back(3), Is.EqualTo(new[] { "b20", "b60" }));
            Assert.That(onDay(3).Single(s => s.Map == "a").Yesterday, Is.Null, "from the day before that");
            Assert.That(back(2), Is.EqualTo(new[] { "a10" }), "what's from today isn't back yet");
            Assert.That(back(9), Is.EqualTo(new[] { "b20", "b60" }), "days off don't count");
            Assert.That(back(1), Is.Empty, "nothing before the first day");
        }

        /// <summary>
        /// Once it was tried it's as all the others: whether it was missed again or not, it had its turn.
        /// </summary>
        [Test]
        public void TestTriedTodayIsDone()
        {
            play(1, "a", 10, 50);
            play(1, "b", 20);
            Assert.That(back(2), Is.EqualTo(new[] { "a10", "a50", "b20" }));

            play(2, "a", 50);
            Assert.That(back(2), Is.EqualTo(new[] { "b20" }));
            Assert.That(back(3), Is.EqualTo(new[] { "a50" }), "missed again today: back tomorrow. The one that was passed isn't");
        }

        /// <summary>
        /// Half of the places, always the same ones, so the record can tell whether it helps.
        /// </summary>
        [Test]
        public void TestHalfOfThem()
        {
            play(1, "a", 5, 20, 35, 50, 65, 80);
            play(1, "b", 5, 20, 35, 50, 65, 80);
            play(1, "c", 5, 20, 35, 50, 65, 80);
            PracticeHalves.InTests = null;

            var found = onDay(2);
            Assert.That(found, Has.Count.EqualTo(18));
            Assert.That(found.Select(s => s.Yesterday), Is.EqualTo(found.Select(s => (bool?)PracticeHalves.Has("yesterday", s.Map, s.Start))));
            Assert.That(found.Count(s => s.Yesterday == true), Is.InRange(4, 14));
        }

        /// <summary>
        /// They're all there, before the others, also the ones that would be too easy to be there otherwise.
        /// </summary>
        [Test]
        public void TestComeBeforeTheHardest()
        {
            static PracticeSpots.Spot spot(string map, int tries, int passed, bool? yesterday = null) => new PracticeSpots.Spot(map, 0, 1000, noonOf(1), tries, passed, LastDay: dayOf(1), Yesterday: yesterday);

            var hard = spot("hard", 6, 0);
            var easy = spot("easy", 6, 5, true);
            var easier = spot("easier", 6, 5, false);
            var usual = spot("usual", 6, 3);

            Assert.That(PracticeSpots.Hardest(new[] { hard, usual, easier, easy }, dayOf(2)).Select(s => s.Map), Is.EqualTo(new[] { "easy", "hard", "usual" }));
            Assert.That(PracticeSpots.Hardest(new[] { hard, usual, easier, easy with { Yesterday = null } }, dayOf(2)).Select(s => s.Map), Is.EqualTo(new[] { "hard", "usual" }));
        }

        /// <summary>
        /// Among them each comes after what prepares it too, but nothing else is put before them.
        /// </summary>
        [Test]
        public void TestNothingPreparesThemFromOutside()
        {
            var ways = new Dictionary<string, (int way, int times, double misses)[]>
            {
                ["goal"] = new[] { (1, 5, 0.1), (2, 5, 2d) },
                ["step"] = new[] { (2, 5, 0.5) },
                ["outside"] = new[] { (2, 9, 0.4), (1, 9, 0.1) },
                ["last"] = new[] { (9, 5, 1d) },
            };

            string[] order(params string[] first)
                => PatternChain.Order(ways.Keys.Select(k => new PracticeSpots.Spot(k, 0, 1000, default, Yesterday: first.Contains(k) ? true : null)),
                    s => new PatternChain.Piece(s, ways[s.Map].ToDictionary(w => w.way, w => (w.times, w.misses)))).Select(s => s.Map).ToArray();

            Assert.That(order(), Is.EqualTo(new[] { "outside", "goal", "step", "last" }).Or.EqualTo(new[] { "step", "outside", "goal", "last" }));
            Assert.That(order("goal", "step"), Is.EqualTo(new[] { "step", "goal", "outside", "last" }));
            Assert.That(order("last"), Is.EquivalentTo(ways.Keys));
            Assert.That(order("last")[0], Is.EqualTo("last"));
        }

        /// <summary>
        /// The part that comes again later in the map is only another try at it, not back from the day before.
        /// </summary>
        [Test]
        public void TestOnlyTheFirstTimeInTheMap()
        {
            var stuck = new PracticeSpots.Spot("a", 0, 1000, default, 4, 0, Yesterday: true);
            var again = PracticeMapUpdater.Again(new OsuRuleset().RulesetInfo, new[] { stuck }).ToList();

            Assert.That(again, Is.Not.Empty);
            Assert.That(again.Select(s => s.Yesterday), Is.All.Null);
            Assert.That(PatternChain.Order(again.Append(stuck))[0], Is.EqualTo(stuck));
        }

        [TestCase(true)]
        [TestCase(false)]
        [TestCase(null)]
        public void TestSavedInTheMap(bool? yesterday)
        {
            var part = new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Predicted: 0.4, Accuracy: 0.5, Hidden: true, Yesterday: yesterday);
            var saved = PracticePart.Decode(part.Encode());

            Assert.That(saved.Yesterday, Is.EqualTo(yesterday));
            Assert.That((saved.Predicted, saved.Accuracy, saved.Hidden), Is.EqualTo((part.Predicted, part.Accuracy, part.Hidden)));
        }

        /// <summary>
        /// Both halves are written down, each spot once a day.
        /// </summary>
        [Test]
        public void TestWrittenOnceADay()
        {
            using var storage = new TemporaryNativeStorage($"yesterday-{Guid.NewGuid()}");

            var first = new PracticeSpots.Spot("a", 100, 900, default, 3, 1, LastDay: dayOf(1), Yesterday: true);
            var others = new[] { first, first with { Map = "b", Yesterday = false }, first with { Map = "c", Yesterday = null } };

            var record = new YesterdayRecord(storage);
            record.Write("osu", dayOf(2), others);
            record.Write("osu", dayOf(2), others.Skip(1));
            new YesterdayRecord(storage).Write("osu", dayOf(2), others);
            Assert.That(written(), Is.EqualTo(new[] { ("a", true), ("b", false) }));

            new YesterdayRecord(storage).Write("osu", dayOf(3), new[] { first });
            Assert.That(written(), Is.EqualTo(new[] { ("a", true), ("b", false), ("a", true) }));

            IEnumerable<(string, bool)> written()
            {
                using var stream = storage.GetStream(YesterdayRecord.FILENAME);
                using var reader = new StreamReader(stream!);
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).Select(l => ((string)l["map"]!, (bool)l["first"]!)).ToList();
            }
        }
    }
}
