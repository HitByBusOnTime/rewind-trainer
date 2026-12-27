// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Rewind Trainer: the order to play maps in (<see cref="PracticeOrder"/>).
    /// </summary>
    [TestFixture]
    public class PracticeOrderTest
    {
        private static readonly DateTime first_day = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        private readonly List<string> lines = new List<string>();
        private readonly List<PracticeOrder.Map> maps = new List<PracticeOrder.Map>();

        [SetUp]
        public void SetUp()
        {
            lines.Clear();
            maps.Clear();
            maps.Add(new PracticeOrder.Map("practice", 4, null, true));
        }

        private void add(object line) => lines.Add(JsonConvert.SerializeObject(line, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));

        /// <param name="day">The day it's played on.</param>
        /// <param name="minute">How many minutes after noon.</param>
        /// <param name="map">The map, with its stars after a "@".</param>
        /// <param name="speed">The speed that's held.</param>
        /// <param name="minutes">How long it takes.</param>
        /// <param name="ruleset">The mode.</param>
        private void play(int day, double minute, string map, double speed, double minutes = 3, string ruleset = "osu")
        {
            string id = $"p{lines.Count}";

            add(new { t = "play", v = 28, id, at = first_day.AddDays(day).AddMinutes(minute), ruleset, mod = "RO", mods = new object[] { new { acronym = "RO" } }, map, stars = starsOf(map), start = 0, end = 100000 });
            add(new { t = "end", id, reached = 100000, finished = true, usualSpeed = speed, real = minutes * 60 });
        }

        /// <summary>
        /// Plays a Practice map of ten parts.
        /// </summary>
        /// <param name="day">The day it's played on.</param>
        /// <param name="minute">How many minutes after noon.</param>
        /// <param name="missed">How many of its parts are missed at the first try.</param>
        /// <param name="from">The map the parts are from.</param>
        private void practise(int day, double minute, int missed, string from)
        {
            string id = $"p{lines.Count}";

            var parts = Enumerable.Range(0, 10).Select(i => new { map = from, start = i * 5000, end = i * 5000 + 3000, at = i * 5000 + 1000 }).ToArray();

            add(new { t = "play", v = 28, id, at = first_day.AddDays(day).AddMinutes(minute), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } }, map = $"practice{lines.Count}", stars = 4, start = 0, end = 60000, parts });

            for (int i = 0; i < missed; i++)
                add(new { t = "rewind", id, missed = i * 5000 + 1000 + 1500, reached = i * 5000 + 1000 + 1500, first = true, repeating = false, hit = 3 });

            add(new { t = "end", id, reached = 60000, finished = true, usualSpeed = 1, real = 600 });
        }

        private static double starsOf(string map) => double.Parse(map.Split('@')[1], CultureInfo.InvariantCulture);

        private void has(params string[] names) => maps.AddRange(names.Select(n => new PracticeOrder.Map(n, starsOf(n), null, false)));

        private static DateTime at(int day, double minute = 0) => first_day.AddDays(day).AddMinutes(minute);

        private PracticeOrder read(DateTime now, PracticeOrder? last = null, string ruleset = "osu") => PracticeOrder.Read(lines, ruleset, now, last);

        private string[] arranged(PracticeOrder order, bool everything = false) => order.Arrange(maps, m => m, everything).Select(m => m.Hash).ToArray();

        /// <summary>
        /// The warm-up, the Practice map and the first round of what's harder.
        /// </summary>
        private string[] toPlay(PracticeOrder order) => arranged(order).Take(2 + order.MapsAtOnce).ToArray();

        /// <summary>
        /// A player who holds 4 stars at normal speed, and plays three maps a day up to 5 stars.
        /// </summary>
        private void usualPlayer()
        {
            has("easy@3", "level@4", "hard@5", "new@2.1", "new@3.9", "new@4.1", "new@4.3", "new@4.5", "new@5", "new@6", "new@8");

            for (int day = 0; day < 4; day++)
            {
                play(day, 0, "easy@3", Math.Pow(4 / 3d, 1 / 1.3));
                play(day, 5, "level@4", 1);
                play(day, 10, "hard@5", Math.Pow(4 / 5d, 1 / 1.3));
            }
        }

        [Test]
        public void TestTheWholeOrder()
        {
            usualPlayer();
            var order = read(at(5));

            Assert.That(order.Level, Is.EqualTo(4).Within(0.01));
            Assert.That(order.Harder, Is.EqualTo(4.5), "a quarter of 3, 4 and 5 stars is harder");
            Assert.That(order.MapsAtOnce, Is.EqualTo(3), "as many as they usually play");
            Assert.That(order.MapsADay, Is.EqualTo(6), "four days don't tell yet");

            // The one they hold at full speed they haven't played for longest, then rounds of what's new from their level to the harder ones they play, and of what they know,
            // with the Practice map before and after each.
            // It goes on like that until nothing is left, the closest to their level first.
            Assert.That(arranged(order), Is.EqualTo(new[]
            {
                "easy@3", "practice", "new@4.1", "new@4.3", "new@4.5", "practice", "level@4", "hard@5", "new@3.9", "practice", "new@5", "new@6", "new@2.1", "practice", "new@8", "practice"
            }));
        }

        /// <summary>
        /// The Practice map comes back after every few maps, all the way through.
        /// </summary>
        [Test]
        public void TestThroughAllMaps()
        {
            for (int i = 0; i < 40; i++)
                has($"new@{(4 + i * 0.02).ToString(CultureInfo.InvariantCulture)}");

            for (int day = 0; day < 6; day++)
            {
                // Two at a time, and on one day five times.
                for (int session = 0; session < (day == 3 ? 5 : 1); session++)
                {
                    play(day, session * 60, $"a{session}@4", 1);
                    play(day, session * 60 + 5, $"b{session}@5", 0.9);
                }
            }

            has("a0@4", "a1@4", "a2@4", "a3@4", "a4@4", "b0@5", "b1@5", "b2@5", "b3@5", "b4@5");

            var order = read(at(8));
            Assert.That(order.MapsAtOnce, Is.EqualTo(2));
            Assert.That(order.MapsADay, Is.EqualTo(10));

            string[] all = arranged(order);
            Assert.That(all.Where(m => m != "practice"), Is.Unique.And.EquivalentTo(maps.Where(m => !m.IsPractice).Select(m => m.Hash)), "nothing is missing");

            // 49 maps after the warm-up make 25 rounds of two.
            Assert.That(Enumerable.Range(0, all.Length).Where(i => all[i] == "practice"), Is.EqualTo(Enumerable.Range(0, 25).Select(i => 1 + i * 3).Append(all.Length - 1)));

            bool[] isNew = all.Skip(1).Where(m => m != "practice").Select(m => m.StartsWith("new", StringComparison.Ordinal)).ToArray();
            Assert.That(isNew.Take(12), Is.EqualTo(new[] { true, true, false, false, true, true, false, false, true, true, false, false }), "new ones and ones they know take turns");
        }

        [Test]
        public void TestFollowsThePlayer()
        {
            usualPlayer();
            has("new@5.7", "new@5.8");
            string[] before = toPlay(read(at(5)));

            // They get better: harder maps, held faster.
            for (int day = 5; day < 12; day++)
            {
                play(day, 0, "hard@5", 1.1);
                play(day, 5, "level@4", 1.3);
                play(day, 10, "played@6", 0.95);
            }

            var order = read(at(13));
            string[] after = toPlay(order);

            Assert.That(order.Level, Is.InRange(5, 5.7));
            Assert.That(before, Does.Contain("new@4.3").And.Not.Contain("new@6"));
            Assert.That(after, Does.Not.Contain("new@4.3").And.Contain("new@6"));
        }

        /// <summary>
        /// The second map has to stay the second when the first was played.
        /// </summary>
        [Test]
        public void TestStaysTheSameForASession()
        {
            usualPlayer();

            var order = read(at(5));
            string[] before = arranged(order);

            for (int i = 0; i < 4; i++)
            {
                int place = maps.FindIndex(m => m.Hash == before[i]);

                if (!maps[place].IsPractice)
                    play(5, i * 20, before[i], 0.9);
                else
                    practise(5, i * 20, 2, "level@4");

                maps[place] = maps[place] with { LastPlayed = at(5, i * 20) };

                order = read(at(5, i * 20 + 15), order);
                Assert.That(arranged(order), Is.EqualTo(before), $"after {i + 1}");
                Assert.That(order.Started, Is.EqualTo(at(5)));

                // Also when song select was closed in between.
                Assert.That(arranged(read(at(5, i * 20 + 15))), Is.EqualTo(before), $"after {i + 1}, opened again");
            }

            var next = read(at(5, 60 + 3 + 31), order);
            Assert.That(next.Started, Is.Null);
            Assert.That(next.After, Is.Not.EqualTo(order.After));
            Assert.That(arranged(next), Is.Not.EqualTo(before), "new maps for the next session");
        }

        /// <summary>
        /// A map played without a rewind mod isn't in the record.
        /// </summary>
        [Test]
        public void TestStaysTheSameWithoutRewindMods()
        {
            has("a@1", "b@2", "c@3");
            maps.RemoveAll(m => m.IsPractice);

            var order = read(at(0));
            Assert.That(arranged(order), Is.EqualTo(new[] { "a@1", "b@2", "c@3" }));

            maps[0] = maps[0] with { LastPlayed = at(0, 1) };
            Assert.That(arranged(order), Is.EqualTo(new[] { "a@1", "b@2", "c@3" }));
            Assert.That(arranged(read(at(0, 10))), Is.EqualTo(new[] { "a@1", "b@2", "c@3" }), "song select was opened again");

            Assert.That(arranged(read(at(1))), Is.EqualTo(new[] { "b@2", "c@3", "a@1" }), "the next time the game is opened");
        }

        [Test]
        public void TestNewPlayer()
        {
            has("c@3", "a@1", "b@2");

            var order = read(at(0));
            Assert.That(order.Level, Is.Null);
            Assert.That(arranged(order), Is.EqualTo(new[] { "practice", "a@1", "b@2", "practice", "c@3", "practice" }), "the easiest there are");
        }

        /// <summary>
        /// The list stops once its maps are eight hours long together, without the Practice map.
        /// </summary>
        [Test]
        public void TestStopsAfterADay()
        {
            usualPlayer();
            maps[0] = maps[0] with { Seconds = 300 };

            for (int i = 0; i < 500; i++)
                maps.Add(new PracticeOrder.Map($"m{i}", 1 + i * 0.01, null, false, Seconds: 200));

            var order = read(at(5));
            var there = order.Arrange(maps, m => m);

            Assert.That(there.Where(m => !m.IsPractice).Sum(m => m.Seconds), Is.InRange(PracticeOrder.A_DAY, PracticeOrder.A_DAY + 3 * 200), "no more than the last round over it");
            Assert.That(there[^1].IsPractice, "what was missed in the last ones comes back too");
            Assert.That(arranged(order, everything: true).Distinct().Count(), Is.EqualTo(maps.Count), "someone who searches finds them all");
        }

        /// <summary>
        /// What's known about one mode says nothing about another, but the time it was played counts as playing.
        /// </summary>
        [Test]
        public void TestOtherModes()
        {
            usualPlayer();

            Assert.That(read(at(5), ruleset: "mania").Level, Is.Null);

            play(5, 0, "mania@7", 1, ruleset: "mania");
            Assert.That(read(at(5, 20)).Level, Is.EqualTo(4).Within(0.01));
            Assert.That(read(at(5, 20)).Started, Is.EqualTo(at(5)));
        }

        [Test]
        public void TestOnlyMapsWithTheKeysTheyPlay()
        {
            usualPlayer();

            for (int i = 0; i < maps.Count; i++)
                maps[i] = maps[i] with { Keys = maps[i].Hash is "new@4.5" or "new@4.3" ? 4 : 7 };

            var order = read(at(5));
            Assert.That(toPlay(order), Does.Not.Contain("new@4.5").And.Not.Contain("new@4.3").And.Contain("new@4.1"));
        }

        /// <summary>
        /// A map that was only tried is neither known nor new. It doesn't come up before those that are.
        /// </summary>
        [Test]
        public void TestGivenUp()
        {
            usualPlayer();
            has("tried@4.2");

            string id = $"p{lines.Count}";
            add(new { t = "play", v = 28, id, at = at(2, 20), ruleset = "osu", mod = "RO", map = "tried@4.2", stars = 4.2, start = 0, end = 100000 });
            add(new { t = "end", id, reached = 10000, finished = false, usualSpeed = 0.5, real = 20 });

            var order = read(at(5));
            Assert.That(order.Level, Is.EqualTo(4).Within(0.01));
            Assert.That(arranged(order).Last(m => m != "practice"), Is.EqualTo("tried@4.2"));
        }

        /// <summary>
        /// With no new maps left, the ones that are still too fast for them are what's harder.
        /// </summary>
        [Test]
        public void TestNothingNewLeft()
        {
            usualPlayer();
            maps.RemoveAll(m => m.Hash.StartsWith("new", StringComparison.Ordinal));

            var order = read(at(5));
            Assert.That(arranged(order), Is.EqualTo(new[] { "easy@3", "practice", "hard@5", "level@4", "practice" }));
        }

        [Test]
        public void TestKeptUntilTheresSomethingNew()
        {
            using var storage = new TemporaryNativeStorage(Guid.NewGuid().ToString());
            var cache = new PracticeOrderCache(storage);

            var order = cache.Get("osu");
            Assert.That(order.Level, Is.Null);
            Assert.That(cache.Get("osu"), Is.SameAs(order));

            usualPlayer();

            using (var writer = new StreamWriter(storage.CreateFileSafely(PracticeLog.FILENAME)))
                writer.Write(string.Concat(lines.Select(l => l + "\n")));

            Assert.That(cache.Get("osu").Level, Is.EqualTo(4).Within(0.01));
            Assert.That(cache.Get("mania").Level, Is.Null);
            Assert.That(cache.Get("osu"), Is.SameAs(cache.Get("osu")));
        }
    }
}
