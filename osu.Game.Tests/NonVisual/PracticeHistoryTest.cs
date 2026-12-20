// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class PracticeHistoryTest
    {
        private readonly List<string> lines = new List<string>();

        [SetUp]
        public void SetUp() => lines.Clear();

        private void play(bool speedsUp, double reached = 100, double? mapSpeed = null, string map = "a", string ruleset = "osu", string mod = "RO", string other = "")
        {
            string id = $"p{lines.Count}";
            string mods = $"{{\"acronym\":\"{mod}\"}}" + (other.Length == 0 ? string.Empty : $",{{\"acronym\":\"{other}\",\"settings\":{{\"seed\":{lines.Count}}}}}");

            lines.Add($"{{\"t\":\"play\",\"v\":3,\"id\":\"{id}\",\"ruleset\":\"{ruleset}\",\"mod\":\"{mod}\",\"mods\":[{mods}],\"map\":\"{map}\",\"start\":0,\"end\":100,\"speedsUp\":{(speedsUp ? "true" : "false")}}}");
            lines.Add($"{{\"t\":\"end\",\"id\":\"{id}\",\"reached\":{reached},\"finished\":{(reached >= 100 ? "true" : "false")},\"mapSpeed\":{mapSpeed?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}}}");
        }

        private double? keptUp(params string[] otherMods) => PracticeHistory.LastKeptUp(lines, "a", "osu", otherMods.Append("RO"));

        /// <summary>
        /// Plays from before maps pushed this hard were slower than the same player is now.
        /// </summary>
        [Test]
        public void TestTopSpeedIsForAsManyMisses()
        {
            playAtTopSpeed(1);

            Assert.That(PracticeHistory.LastKeptUp(lines, "a", "osu", new[] { "RO" }, 30), Is.EqualTo(1).Within(0.001));
            Assert.That(PracticeHistory.LastKeptUp(lines, "a", "osu", new[] { "RO" }, 10), Is.InRange(1.2, 1.4));

            lines[0] = lines[0].Replace("\"speedsUp\"", "\"between\":10,\"speedsUp\"");

            Assert.That(PracticeHistory.LastKeptUp(lines, "a", "osu", new[] { "RO" }, 10), Is.EqualTo(1).Within(0.001));
            Assert.That(PracticeHistory.LastKeptUp(lines, "a", "osu", new[] { "RO" }, 30), Is.InRange(0.7, 0.85));
        }

        /// <summary>
        /// A map made of parts of others has a speed of its own, which says nothing about one of those.
        /// </summary>
        [Test]
        public void TestTopSpeedOfAMapMadeOfParts()
        {
            playAtTopSpeed(1);
            played("practice", 0.5, null);
            Assert.That(keptUp(), Is.EqualTo(1).Within(0.001));

            played("practice", 0.5, 0.8);
            Assert.That(keptUp(), Is.EqualTo(1).Within(0.001), "a few short parts show less than all of it");

            played("practice", 0.5, 1.1);
            Assert.That(keptUp(), Is.EqualTo(1.1).Within(0.001), "but can show more");

            void played(string map, double topSpeed, double? here)
            {
                play(true, map: map);
                lines[^2] = lines[^2].Replace("\"speedsUp\"", "\"parts\":[{\"map\":\"a\",\"start\":10,\"end\":20,\"at\":0}],\"speedsUp\"");
                lines[^1] = lines[^1].Replace("\"mapSpeed\"", FormattableString.Invariant($"\"topSpeed\":{topSpeed},\"mapSpeed\""));

                if (here != null)
                    lines[^1] = lines[^1].Replace("\"mapSpeed\"", FormattableString.Invariant($"\"maps\":[{{\"map\":\"a\",\"topSpeed\":{here},\"between\":30}}],\"mapSpeed\""));
            }
        }

        /// <summary>
        /// What a run-up taught shows at the first try in the next play that gets to the same place, also when one of the two was on a map made of parts of others.
        /// </summary>
        [Test]
        public void TestHowRunUpsWorked()
        {
            string[] record =
            {
                start("1", "a"),
                rewind("1", 5000, 2),
                // Again at the same place, so it didn't get through. That isn't another place.
                rewind("1", 5000, 2, first: false),
                rewind("1", 9000, 8),
                // Too close to the last one, only a try.
                rewind("1", 9500, 8),
                // Says little, as it wasn't chosen.
                rewind("1", 20000, null, run: 5),
                rewind("1", 25000, 4),
                // Nobody got here again.
                rewind("1", 50000, 4),
                end("1", 60000),
                // Other mods, another map and the other ruleset say nothing.
                start("2", "a", mod: "OS"), rewind("2", 5000, 2), end("2", 60000),
                start("3", "b"), rewind("3", 5000, 2), end("3", 60000),
                start("4", "a", "mania"), rewind("4", 5000, 2), end("4", 60000),
                // Has the first place 4 s earlier, and not the others.
                start("5", "practice", parts: "{\"map\":\"a\",\"start\":4000,\"end\":6000,\"at\":0}"), end("5", 3000),
                // Missed one note before it.
                start("6", "a"), rewind("6", 8900, 4), end("6", 30000),
            };

            var choice = new RunUpChoice(1500, 10, new Random(1));
            PracticeHistory.LearnRunUps(record, "osu", "RO", choice);

            // Next plays: 5000 right (2 notes), 9000 missed (8), 20000 right (4, a quarter), 25000 right (4). On average that's with ten of each as usual.
            // Tries also count on other maps: 2 notes failed and got through twice, 8 got through twice, 4 a quarter and three whole ones.
            Assert.That(choice.Description, Does.Match("2 notes: right next time .* of 1, got through .* of 3, 4 notes: right next time .* of 1, got through .* of 3, 8 notes: right next time .* of 1, got through .* of 2$"));

            var rights = System.Text.RegularExpressions.Regex.Matches(choice.Description, "next time ([0-9]+)").Select(m => int.Parse(m.Groups[1].Value)).ToArray();
            Assert.That(rights[2], Is.LessThan(rights[0]));

            static string start(string id, string map, string ruleset = "osu", string mod = "RO", string parts = "")
                => $"{{\"t\":\"play\",\"id\":\"{id}\",\"ruleset\":\"{ruleset}\",\"mod\":\"{mod}\",\"mods\":[{{\"acronym\":\"{mod}\"}}],\"map\":\"{map}\"{(parts.Length == 0 ? string.Empty : $",\"parts\":[{parts}]")}}}";

            static string rewind(string id, double missed, int? aim, int run = 1, bool first = true)
                => $"{{\"t\":\"rewind\",\"id\":\"{id}\",\"missed\":{missed},\"run\":{run}{(aim == null ? string.Empty : $",\"aim\":{aim}")},\"first\":{(first ? "true" : "false")},\"gap\":150,\"repeating\":false}}";

            static string end(string id, double reached) => $"{{\"t\":\"end\",\"id\":\"{id}\",\"reached\":{reached}}}";
        }

        /// <summary>
        /// What stuck only shows on a later day: the same day the spot is still fresh. The clean passes and run-ups learn from the next day's play.
        /// </summary>
        [TestCase(0.5, 0)]
        [TestCase(20, 1)]
        [TestCase(30, 1)]
        public void TestOnlyALaterDayShowsWhatStuck(double hoursLater, int learnt)
        {
            var first = new DateTime(2026, 1, 1, 20, 0, 0, DateTimeKind.Utc);
            string[] record =
            {
                start("1", first), section("1", 10000, 12500), rewind("1", 11000, true), "{\"t\":\"clean\",\"id\":\"1\",\"speed\":1,\"next\":1,\"halfClean\":0.95,\"inARow\":1,\"needed\":2,\"chance\":0.5}",
                "{\"t\":\"clean\",\"id\":\"1\",\"speed\":1,\"next\":null,\"halfClean\":0.95,\"inARow\":2,\"needed\":2,\"chance\":0.5}", end("1", 60000),
                start("2", first.AddHours(hoursLater)), rewind("2", 11000, true), end("2", 60000),
            };

            var passes = new CleanPassChoice(1250, new Random(1));
            PracticeHistory.LearnCleanPasses(record, "osu", "RO", passes);
            Assert.That(passes.Description, Does.StartWith($"from {learnt} spots"));

            var runUps = new RunUpChoice(1500, 10, new Random(1));
            PracticeHistory.LearnRunUps(record, "osu", "RO", runUps);
            Assert.That(System.Text.RegularExpressions.Regex.Matches(runUps.Description, "right next time [^,]*? of ([0-9]+)").Sum(m => int.Parse(m.Groups[1].Value)), Is.EqualTo(learnt),
                runUps.Description);

            static string start(string id, DateTime at)
                => $"{{\"t\":\"play\",\"id\":\"{id}\",\"at\":\"{at:yyyy-MM-ddTHH:mm:ss}Z\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{{\"acronym\":\"RO\"}}],\"map\":\"a\"}}";

            static string section(string id, double start, double end) => $"{{\"t\":\"section\",\"id\":\"{id}\",\"start\":{start},\"end\":{end},\"halfClean\":0.9}}";
            static string rewind(string id, double missed, bool first)
                => $"{{\"t\":\"rewind\",\"id\":\"{id}\",\"missed\":{missed},\"run\":4,\"aim\":4,\"first\":{(first ? "true" : "false")},\"gap\":150,\"speed\":1,\"halfClean\":0.9,\"repeating\":false}}";
            static string end(string id, double reached) => $"{{\"t\":\"end\",\"id\":\"{id}\",\"real\":60,\"reached\":{reached}}}";
        }

        /// <summary>
        /// What clean passes taught shows at the first try in the next play that gets to the whole spot.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestHowCleanPassesWorked(bool right)
        {
            string[] record =
            {
                start("1", "a"),
                // Missed once there, then clean at full speed twice in a row. Older plays don't say how many it was.
                section("1", 4000, 6500), rewind("1", 5000), clean("1", 0.9, 1), clean("1", 1, 1), clean("1", 1, null),
                // Four times, after missing it twice.
                section("1", 10000, 12500), rewind("1", 11000), rewind("1", 11000), clean("1", 1, 1, 1), clean("1", 1, 1, 2), clean("1", 1, 1, 3), clean("1", 1, null, 4),
                // Left early, with none at full speed.
                section("1", 20000, 22500), clean("1", 0.8, null), "{\"t\":\"left\",\"id\":\"1\",\"start\":20000,\"end\":22500}",
                // Left early too, but practised after the map.
                section("1", 30000, 32500), clean("1", 0.8, null), "{\"t\":\"left\",\"id\":\"1\",\"start\":30000,\"end\":32500}",
                // The play ended there.
                section("1", 40000, 42500), rewind("1", 41000),
                end("1", 60000),
                "{\"t\":\"back\",\"id\":\"1\",\"start\":30000,\"end\":32500}",
                // Other mods say nothing.
                start("2", "a", "OS"), rewind("2", 5000), rewind("2", 11000), end("2", 60000),
                // Got to the first two only, where a part has the second one 8 s earlier.
                start("3", "practice", parts: "{\"map\":\"a\",\"start\":9000,\"end\":13000,\"at\":1000}"), right ? "{}" : rewind("3", 3000), end("3", 6000),
                start("4", "a"), right ? "{}" : rewind("4", 4500), end("4", 15000),
                start("5", "a"), right ? rewind("5", 21000) : "{}", end("5", 60000),
            };

            var choice = new CleanPassChoice(1250, new Random(1));
            string before = choice.Description;
            PracticeHistory.LearnCleanPasses(record, "osu", "RO", choice);

            Assert.That(before, Does.StartWith("from 0 spots"));
            Assert.That(choice.Description, Does.StartWith("from 3 spots"));
            Assert.That(timesAsGood(choice.Description), right ? Is.GreaterThan(timesAsGood(before)) : Is.LessThan(timesAsGood(before)), "it went right after four in a row and not after none, or the other way round");

            static double timesAsGood(string description) => double.Parse(System.Text.RegularExpressions.Regex.Match(description, "next time ([0-9.]+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

            static string start(string id, string map, string mod = "RO", string parts = "")
                => $"{{\"t\":\"play\",\"id\":\"{id}\",\"ruleset\":\"osu\",\"mod\":\"{mod}\",\"mods\":[{{\"acronym\":\"{mod}\"}}],\"map\":\"{map}\"{(parts.Length == 0 ? string.Empty : $",\"parts\":[{parts}]")}}}";

            static string section(string id, double start, double end) => $"{{\"t\":\"section\",\"id\":\"{id}\",\"start\":{start},\"end\":{end},\"halfClean\":0.9}}";
            static string rewind(string id, double missed) => $"{{\"t\":\"rewind\",\"id\":\"{id}\",\"missed\":{missed},\"first\":true,\"gap\":150,\"speed\":1,\"halfClean\":0.9}}";
            static string end(string id, double reached) => $"{{\"t\":\"end\",\"id\":\"{id}\",\"real\":60,\"reached\":{reached}}}";

            static string clean(string id, double speed, double? next, int? inARow = null) => System.FormattableString.Invariant(
                $"{{\"t\":\"clean\",\"id\":\"{id}\",\"speed\":{speed},\"next\":{(next == null ? "null" : System.FormattableString.Invariant($"{next}"))},\"halfClean\":0.95{(inARow == null ? string.Empty : $",\"inARow\":{inARow},\"needed\":4,\"chance\":0.5")}}}");
        }

        [Test]
        public void TestTimingOfAMapAndOfAll()
        {
            play(true);
            lines[^1] = lines[^1].Replace("\"mapSpeed\"", "\"parts\":[{\"at\":0,\"timing\":10,\"timed\":21},{\"at\":10,\"timing\":null,\"timed\":0}],\"mapSpeed\"");
            play(true, map: "b");
            lines[^1] = lines[^1].Replace("\"mapSpeed\"", "\"parts\":[{\"at\":0,\"timing\":30,\"timed\":21}],\"mapSpeed\"");

            Assert.That(PracticeHistory.TimingOf(lines, "osu", "a"), Is.EqualTo((10, 20)));
            Assert.That(PracticeHistory.TimingOf(lines, "osu")!.Value.spread, Is.EqualTo(Math.Sqrt(500)).Within(0.001));
            Assert.That(PracticeHistory.TimingOf(lines, "osu", "c"), Is.Null);
            Assert.That(PracticeHistory.TimingOf(lines, "mania"), Is.Null);
        }

        private void playAtTopSpeed(double topSpeed, string mod = "RO", string other = "", double reached = 100)
        {
            play(true, mapSpeed: 1, mod: mod, other: other, reached: reached);
            lines[^1] = lines[^1].Replace("\"mapSpeed\"", $"\"topSpeed\":{topSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"mapSpeed\"");
        }

        /// <summary>
        /// Finishes another map at a speed, with what is known about how hard it is.
        /// </summary>
        private void otherMap(double usual, double? effort = null, string ruleset = "osu", string mod = "RO", double reached = 100, double? rate = null)
        {
            static string number(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

            play(true, reached, usual, "b", ruleset, mod);

            if (effort != null)
                lines.Insert(lines.Count - 1, $"{{\"t\":\"demands\",\"id\":\"p{lines.Count - 2}\",\"effort\":{number(effort.Value)}{(rate == null ? string.Empty : $",\"rate\":{number(rate.Value)}")},\"of\":[1]}}");
        }

        private double? expected(double effort, double rate = 1) => PracticeHistory.ExpectedSpeed(lines, "osu", "RO", effort, rate);

        [Test]
        public void TestNewMapStartsByTheOtherMaps()
        {
            Assert.That(expected(3), Is.Null, "nothing played yet");

            otherMap(1.5, 3, ruleset: "mania");
            otherMap(1.5, 3, mod: "OS");
            otherMap(1.5, 3, reached: 20);
            otherMap(1.5);
            Assert.That(expected(3), Is.Null, "another mode, another mod, one left early and one from before the effort was recorded say nothing");

            otherMap(0.8, 3);
            Assert.That(expected(3), Is.InRange(0.85, 0.93), "one play isn't much to go by");

            for (int i = 0; i < 30; i++)
                otherMap(0.8, 3);

            Assert.That(expected(3), Is.InRange(0.8, 0.83));

            // Twice the effort, and half.
            Assert.That(expected(3 + System.Math.Log(2)) / expected(3), Is.EqualTo(System.Math.Pow(2, -0.4)).Within(0.05));
            Assert.That(expected(3 - System.Math.Log(2)) / expected(3), Is.EqualTo(System.Math.Pow(2, 0.4)).Within(0.05));
        }

        [Test]
        public void TestMapsMostLikeItCountMost()
        {
            for (int i = 0; i < 15; i++)
            {
                otherMap(1.4, 2);
                otherMap(0.8, 3.5);
            }

            // Between what each makes likely on this map: 0.8 and 0.83, and 1.35 and 1.4.
            Assert.That(expected(3.4), Is.InRange(0.8, 0.88));
            Assert.That(expected(2.1), Is.InRange(1.22, 1.37));
        }

        [Test]
        public void TestLaterPlaysCountMore()
        {
            for (int i = 0; i < 40; i++)
                otherMap(0.7, 3);

            double before = expected(3)!.Value;

            for (int i = 0; i < 10; i++)
                otherMap(1, 3);

            Assert.That(before, Is.EqualTo(0.72).Within(0.02));
            Assert.That(expected(3), Is.InRange(0.87, 0.95));
        }

        [Test]
        public void TestModsThatPlayItFaster()
        {
            for (int i = 0; i < 40; i++)
                otherMap(0.8, 3, rate: 1.5);

            Assert.That(expected(3), Is.EqualTo(1.2).Within(0.03));
            Assert.That(expected(3, 1.5), Is.EqualTo(0.8).Within(0.02));
        }

        [Test]
        public void TestLatestTopSpeedCounts()
        {
            Assert.That(keptUp(), Is.Null);

            playAtTopSpeed(1.31);
            playAtTopSpeed(1.4);
            play(false);
            playAtTopSpeed(1.6, reached: 20);
            playAtTopSpeed(0.9, mod: "OS");
            playAtTopSpeed(1.7, mod: "RO", other: "RD");

            Assert.That(keptUp(), Is.EqualTo(1.4), "not after normal rewinds, one left early, with everything short of perfect as a miss, or with other mods");
            Assert.That(keptUp("RD"), Is.EqualTo(1.7));
        }

        /// <summary>
        /// Every play says how fast the player is, however it was rewound and with the notes somewhere else. But not with other things to miss, or at another speed.
        /// </summary>
        [TestCase("RO", "", false)]
        [TestCase("RW", "", false)]
        [TestCase("RO", "RD", true)]
        [TestCase("RW", "HD", true)]
        [TestCase("RO", "CC", false)]
        [TestCase("OS", "", null)]
        [TestCase("RS", "RD", null)]
        [TestCase("RO", "DT", null)]
        [TestCase("RO", "HR", null)]
        public void TestWhichPlaysCount(string mod, string other, bool? otherMods)
        {
            play(true, mod: mod, other: other);

            Assert.That(PracticeHistory.LastPlays(lines, "a", "osu", new[] { "RO" }).Select(p => (bool?)p.OtherMods), Is.EqualTo(otherMods == null ? new bool?[0] : new[] { otherMods }));
        }

        [Test]
        public void TestWhatHappenedInTheLastPlays()
        {
            IReadOnlyList<EarlierPlay> last(string mod = "RO") => PracticeHistory.LastPlays(lines, "a", "osu", new[] { mod, "OC" });

            Assert.That(last(), Is.Empty);

            play(true, reached: 20);
            lines.InsertRange(1, new[]
            {
                "{\"t\":\"speed\",\"id\":\"p0\",\"real\":0.0,\"at\":1.5,\"speed\":0.9,\"tried\":1}",
                "{\"t\":\"rewind\",\"id\":\"p0\",\"missed\":5.0,\"speed\":0.91,\"first\":true}",
                "{\"t\":\"section\",\"id\":\"p0\",\"start\":4.0,\"end\":8.0}",
                "{\"t\":\"rewind\",\"id\":\"other\",\"missed\":6.0,\"speed\":0.91}",
                "{\"t\":\"clean\",\"id\":\"p0\",\"from\":8.0,\"speed\":0.7,\"next\":0.8}",
                "{\"t\":\"clean\",\"id\":\"p0\",\"from\":8.1,\"speed\":0.8,\"next\":null}",
                "{\"t\":\"something new\",\"id\":\"p0\"}",
                "{\"t\":\"rewind\",\"id\":\"p0\",\"mis",
            });

            var events = last().Single().Events;
            Assert.That(events.Select(e => e.Type), Is.EqualTo(new[]
            {
                EarlierPlay.EventType.Speed, EarlierPlay.EventType.Miss, EarlierPlay.EventType.Spot, EarlierPlay.EventType.Clean, EarlierPlay.EventType.Learnt, EarlierPlay.EventType.End
            }));
            Assert.That(events.Select(e => e.Time), Is.EqualTo(new[] { 1.5, 5, 4, 8, 8.1, 20 }));
            Assert.That(events[2].End, Is.EqualTo(8));
            Assert.That(last("OS"), Is.Empty);

            for (int i = 0; i < 10; i++)
                play(true);

            Assert.That(last(), Has.Count.EqualTo(HardPlaces.PLAYS));
        }

        /// <summary>
        /// One that the map played on after says as much about the player as one it went back for, but a pass it happened in was still clean.
        /// </summary>
        [Test]
        public void TestSlipsCount()
        {
            play(true);
            string end = lines[^1];
            lines.RemoveAt(lines.Count - 1);
            lines.Add("{\"t\":\"slip\",\"id\":\"p0\",\"from\":20,\"missed\":20,\"speed\":0.9,\"first\":true,\"repeating\":false}");
            lines.Add("{\"t\":\"section\",\"id\":\"p0\",\"start\":30,\"end\":50}");
            lines.Add("{\"t\":\"slip\",\"id\":\"p0\",\"from\":40,\"missed\":40,\"speed\":0.9,\"first\":false,\"repeating\":true}");
            lines.Add("{\"t\":\"clean\",\"id\":\"p0\",\"from\":50,\"speed\":0.9,\"next\":null}");
            lines.Add(end);

            var (first, repeated) = PracticeHistory.LastPlays(lines, "a", "osu", new[] { "RO" }).Single().TriesOf(Enumerable.Range(0, 10).Select(i => i * 10d).ToArray());

            Assert.That(first.Where(t => t.missed).Select(t => t.note), Is.EqualTo(new[] { 2 }));
            Assert.That(repeated.Select(t => t.missed), Is.EqualTo(new[] { false }));
        }

        /// <summary>
        /// A rewind or slip for a rule about how keys are pressed (a split chord, a stray press) says nothing about the player's speed: the next play doesn't slow down for it.
        /// In mania they came more often the slower the map played, and the map sank to 60% on 2-star maps (2026-12-20: "it still gives me to easy stuff in mania").
        /// </summary>
        [Test]
        public void TestARuleIsntAMiss()
        {
            play(true, ruleset: "mania");
            string end = lines[^1];
            lines.RemoveAt(lines.Count - 1);
            lines.Add("{\"t\":\"rewind\",\"id\":\"p0\",\"from\":20,\"missed\":20,\"to\":0,\"speed\":0.9,\"first\":true,\"repeating\":false,\"hit\":2,\"cause\":\"timing\",\"rule\":true}");
            lines.Add("{\"t\":\"slip\",\"id\":\"p0\",\"from\":40,\"missed\":40,\"speed\":0.9,\"first\":true,\"repeating\":false,\"cause\":\"wrong\",\"rule\":true}");
            lines.Add("{\"t\":\"rewind\",\"id\":\"p0\",\"from\":60,\"missed\":60,\"to\":40,\"speed\":0.9,\"first\":true,\"repeating\":false,\"hit\":5,\"cause\":\"none\",\"rule\":null}");
            lines.Add(end);

            var (first, _) = PracticeHistory.LastPlays(lines, "a", "mania", new[] { "RO" }).Single().TriesOf(Enumerable.Range(0, 10).Select(i => i * 10d).ToArray());

            Assert.That(first.Where(t => t.missed).Select(t => t.note), Is.EqualTo(new[] { 6 }), "only the note missed");
        }

        /// <summary>
        /// Older plays didn't say which rewinds were for a rule; the notes do, as the note there was hit. Their top speed was held down by the rules, so it doesn't hold the map back.
        /// </summary>
        [Test]
        public void TestOldRulesAreFoundByTheNotes()
        {
            play(true, ruleset: "mania");
            lines.RemoveAt(lines.Count - 1);
            add("rewind", "p0", 20, 25, true); // A split chord: the note was hit.
            add("rewind", "p0", 40, 160, true); // Missed.
            add("slip", "p0", 50, 50, true); // A stray press, no note there.
            add("rewind", "p0", 60, 70, false); // A repeated try isn't in the notes.
            add("rewind", "p0", 80, 900, true); // A long note let go of, judged when it ends.
            lines.Add("{\"t\":\"end\",\"id\":\"p0\",\"reached\":100,\"finished\":true,\"topSpeed\":0.6}");

            // Another mode, a mod on not SS, and newer lines that say it themselves stay as they were.
            play(true, mod: "RS", ruleset: "mania");
            string rs = $"p{lines.Count - 2}";
            add("rewind", rs, 20, 25, true);
            play(true);
            string osu = $"p{lines.Count - 2}";
            add("rewind", osu, 20, 25, true);
            lines.Add("{\"t\":\"slip\",\"id\":\"p0\",\"from\":30,\"missed\":30,\"speed\":0.9,\"first\":true,\"repeating\":false,\"rule\":null}");

            const string tries = "\"tries\":[[20.0,5.0,0,0.9],[40.0,null,1,0.9],[60.0,2.0,0,0.9],[80.0,1.0,0,0.9]]";
            string[] notes = new[] { "p0", rs, osu }.Select(id => $"{{\"t\":\"notes\",\"id\":\"{id}\",\"ruleset\":\"{(id == osu ? "osu" : "mania")}\",\"objects\":[],{tries}}}").ToArray();

            var marked = PracticeHistory.MarkOldRules(lines, notes);

            Assert.That(marked.Where(l => l.Contains("\"rule\":true", StringComparison.Ordinal))
                              .Select(l => (l.Contains("\"id\":\"p0\"", StringComparison.Ordinal), l.Contains("\"missed\":20,", StringComparison.Ordinal) ? 20 : l.Contains("\"missed\":50,", StringComparison.Ordinal) ? 50 : -1)),
                Is.EqualTo(new[] { (true, 20), (true, 50) }));

            var (first, _) = PracticeHistory.LastPlays(marked, "a", "mania", new[] { "RO" }).Single().TriesOf(Enumerable.Range(0, 10).Select(i => i * 10d).ToArray());
            var missed = first.Where(t => t.missed).Select(t => t.note).ToList();

            Assert.That(missed, Does.Contain(4).And.Not.Contain(2).And.Not.Contain(5));
            Assert.That(PracticeHistory.LastKeptUp(lines, "a", "mania", new[] { "RO" }), Is.Not.Null, "as it was");
            Assert.That(PracticeHistory.LastKeptUp(marked, "a", "mania", new[] { "RO" }), Is.Null, "held down by the rules");

            // Before the end of its play, if it has one yet.
            void add(string type, string id, double missedAt, double from, bool firstTry)
            {
                int end = lines.FindIndex(l => l.Contains($"\"id\":\"{id}\"", StringComparison.Ordinal) && l.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal));
                lines.Insert(end < 0 ? lines.Count : end,
                    $"{{\"t\":\"{type}\",\"id\":\"{id}\",\"from\":{from},\"missed\":{missedAt},\"to\":0,\"speed\":0.9,\"first\":{(firstTry ? "true" : "false")},\"repeating\":false,\"hit\":0}}");
            }
        }

        /// <summary>
        /// The first note after a rewind doesn't make a place hard, or the next play would be slower there. Older plays don't say which it was, but how many notes had been hit.
        /// </summary>
        [Test]
        public void TestFirstNoteAfterARewindDoesntCount()
        {
            play(true);
            string end = lines[^1];
            lines.RemoveAt(lines.Count - 1);
            lines.Add("{\"t\":\"section\",\"id\":\"p0\",\"start\":30,\"end\":70}");
            rewind(30, "\"hit\":0,\"onlyFirstNote\":true");
            rewind(40, "\"hit\":1,\"onlyFirstNote\":false");
            rewind(30, "\"hit\":0,\"onlyFirstNote\":false"); // Over and over.
            rewind(30, "\"hit\":0"); // Older.
            rewind(50, "\"hit\":2");
            lines.Add("{\"t\":\"clean\",\"id\":\"p0\",\"from\":70,\"speed\":0.9,\"next\":null}");
            lines.Add(end);

            var (_, repeated) = PracticeHistory.LastPlays(lines, "a", "osu", new[] { "RO" }).Single().TriesOf(Enumerable.Range(0, 10).Select(i => i * 10d).ToArray());

            Assert.That(repeated.Where(t => t.missed).Select(t => t.to), Is.EqualTo(new[] { 4, 3, 5 }));

            void rewind(double missed, string rest) => lines.Add($"{{\"t\":\"rewind\",\"id\":\"p0\",\"from\":{missed},\"missed\":{missed},\"speed\":0.9,\"first\":false,\"repeating\":true,{rest}}}");
        }

        [Test]
        public void TestDamagedAndOlderLines()
        {
            lines.Add("{\"t\":\"play\",\"id\":\"cut o");
            lines.Add("{\"t\":\"play\",\"id\":\"old\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{\"acronym\":\"RO\"}],\"map\":\"a\",\"start\":0.0,\"end\":100.0}");
            lines.Add("{\"t\":\"end\",\"id\":\"old\",\"reached\":null,\"finished\":false}");
            lines.Add("{\"t\":\"end\",\"id\":\"old\",\"reached\":100.0,\"finished\":true}");
            Assert.That(keptUp(), Is.Null);
            Assert.That(PracticeHistory.LastPlays(lines, "a", "osu", new[] { "RO" }).Single().TriesOf(new[] { 10d, 20 }).first, Has.Count.EqualTo(2));
        }
    }
}
