// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// A map that's a section cut out of another one, and what each of them learns from plays of the other.
    /// </summary>
    [TestFixture]
    public class SharedNotesTest
    {
        /// <summary>
        /// The whole map: 200 notes, one every 300 ms, from 10 s on.
        /// </summary>
        private static HitObject[] notes(int from = 0, int to = 200, Func<int, Vector2>? at = null)
            => Enumerable.Range(from, to - from).Select(i => (HitObject)new HitCircle { StartTime = time(i), Position = at?.Invoke(i) ?? new Vector2(i * 37 % 500, i * 61 % 380) }).ToArray();

        private static double time(int note) => 10000 + note * 300;

        private static Beatmap map(IEnumerable<HitObject> objects) => new Beatmap { HitObjects = objects.ToList() };

        private static double[] starts(IEnumerable<HitObject> objects) => objects.Select(o => o.StartTime).ToArray();

        [Test]
        public void TestFindsTheSection()
        {
            Assert.That(SharedNotes.SectionsOf(map(notes(120, 160)), map(notes())), Is.EqualTo(new[] { (time(120), time(159)) }));
            Assert.That(SharedNotes.SectionsOf(map(notes()), map(notes(120, 160))), Is.EqualTo(new[] { (time(120), time(159)) }));
            Assert.That(SharedNotes.SectionsOf(map(notes()), map(notes())), Is.EqualTo(new[] { (time(0), time(199)) }));

            // Two cuts of the same map, which overlap.
            Assert.That(SharedNotes.SectionsOf(map(notes(0, 100)), map(notes(80, 160))), Is.EqualTo(new[] { (time(80), time(99)) }));
        }

        [Test]
        public void TestChangedNotesSplitIt()
        {
            var changed = notes(100, 160).Where((_, i) => i != 20).ToArray();
            ((HitCircle)changed[40]).Position += new Vector2(10);

            Assert.That(SharedNotes.SectionsOf(map(changed), map(notes())), Is.EqualTo(new[] { (time(100), time(119)), (time(121), time(140)), (time(142), time(159)) }));
        }

        [Test]
        public void TestOtherDifficultiesAreOtherMaps()
        {
            // The same rhythm somewhere else, and every fifth note in the same place.
            Assert.That(SharedNotes.SectionsOf(map(notes(at: i => new Vector2(i * 53 % 500, 100))), map(notes())), Is.Empty);
            Assert.That(SharedNotes.SectionsOf(map(notes().Where((_, i) => i % 5 == 0)), map(notes())), Is.Empty);
        }

        private readonly List<string> lines = new List<string>();

        [SetUp]
        public void SetUp() => lines.Clear();

        private static string number(double value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Plays a map at a speed, missing some notes.
        /// </summary>
        private void play(string map, int from, int to, double speed, double? topSpeed = null, int[]? missed = null, string more = "", int? reached = null, string mod = "RO")
        {
            string id = $"p{lines.Count}";

            lines.Add($"{{\"t\":\"play\",\"id\":\"{id}\",\"ruleset\":\"osu\",\"mod\":\"{mod}\",\"mods\":[{{\"acronym\":\"{mod}\"}}],\"map\":\"{map}\",\"start\":{number(time(from))},\"end\":{number(time(to - 1))},\"speedsUp\":true}}");
            lines.Add($"{{\"t\":\"speed\",\"id\":\"{id}\",\"at\":{number(time(from))},\"speed\":{number(speed)}}}");

            foreach (int note in missed ?? Array.Empty<int>())
                lines.Add($"{{\"t\":\"rewind\",\"id\":\"{id}\",\"missed\":{number(time(note))},\"speed\":{number(speed)},\"first\":true}}");

            if (more.Length > 0)
                lines.AddRange(more.Replace("ID", id).Split('\n'));

            lines.Add($"{{\"t\":\"end\",\"id\":\"{id}\",\"reached\":{number(time(reached ?? to - 1))},\"finished\":{(reached == null ? "true" : "false")},\"usualSpeed\":{number(speed)},\"topSpeed\":{number(topSpeed ?? speed)}}}");
        }

        private static Dictionary<string, SharedNotes> shared(string map, int from, int to)
            => new Dictionary<string, SharedNotes> { [map] = new SharedNotes(new[] { (time(from), time(to - 1)) }) };

        private static readonly string[] mods = { "RO" };

        private MeasuredMapSpeed next(string map, int from, int to, IReadOnlyDictionary<string, SharedNotes>? parts = null, double expected = 1.5, string mod = "RO")
            => new MeasuredMapSpeed(notes(from, to), 30, null, PracticeHistory.LastPlays(lines, map, "osu", new[] { mod }, parts), expectedFor: _ => expected);

        private static int[] every(int count, int from, int to) => Enumerable.Range(from, to - from).Where(i => i % count == count - 1).ToArray();

        [Test]
        public void TestACutStartsAtTheSpeedOfTheWholeMap()
        {
            for (int i = 0; i < 6; i++)
                play("whole", 0, 200, 0.9, missed: every(33, 0, 200));

            double speed = next("cut", 120, 160, shared("whole", 120, 160)).Speed;

            Assert.That(speed, Is.InRange(0.8, 1.17));
            Assert.That(next("cut", 120, 160).Speed, Is.InRange(1.2, 1.4), "not without having anything in common");
            Assert.That(next("cut", 120, 160, shared("whole", 120, 160), mod: "OS").Speed, Is.InRange(1.2, 1.4), "nor when other things are a miss");
            Assert.That(next("cut", 120, 160, shared("whole", 120, 160), mod: "RW").Speed, Is.EqualTo(speed), "but however it's rewound");
        }

        [Test]
        public void TestPlaysOfACutCountForTheWholeMap()
        {
            for (int i = 0; i < 4; i++)
                play("whole", 0, 200, 0.8, missed: every(33, 0, 200));

            double before = next("whole", 0, 200).Speed;

            // Without a miss, twenty percent faster.
            for (int i = 0; i < 3; i++)
                play("cut", 120, 160, 1);

            Assert.That(next("whole", 0, 200).Speed, Is.EqualTo(before));
            Assert.That(next("whole", 0, 200, shared("cut", 120, 160)).Speed, Is.InRange(before * 1.04, before * 1.3));
        }

        [Test]
        public void TestAPlayThatDidntGetThereSaysNothing()
        {
            play("whole", 0, 200, 0.6, missed: new[] { 20, 60, 100 }, reached: 110);
            Assert.That(next("cut", 120, 160, shared("whole", 120, 160)).Speed, Is.EqualTo(next("cut", 120, 160).Speed));
        }

        private static double hardnessAt(HitObject[] map, int note, IEnumerable<EarlierPlay> plays)
            => new HardPlaces(starts(map), Enumerable.Repeat(1d, map.Length).ToArray(), plays.Select(p =>
            {
                p.PlayerSpeed = 0.9;
                return p;
            }).ToArray()).HardnessOf(Array.IndexOf(starts(map), time(note)));

        [Test]
        public void TestHardPlacesAreHardInBoth()
        {
            // The same two notes every time.
            for (int i = 0; i < 6; i++)
                play("whole", 0, 200, 0.9, missed: new[] { 30, 140, 142 });

            var cut = PracticeHistory.LastPlays(lines, "cut", "osu", mods, shared("whole", 120, 160));
            var whole = PracticeHistory.LastPlays(lines, "whole", "osu", mods);

            double inTheWhole = hardnessAt(notes(), 141, whole);
            Assert.That(inTheWhole, Is.LessThan(0.95));
            Assert.That(hardnessAt(notes(120, 160), 141, cut), Is.EqualTo(inTheWhole).Within(0.03), "as hard as there");
            Assert.That(hardnessAt(notes(120, 160), 125, cut), Is.EqualTo(1), "and the rest isn't");
            Assert.That(hardnessAt(notes(120, 160), 159, cut), Is.EqualTo(1), "nothing from after its end");

            // Practised until it isn't hard any more, in the cut.
            for (int i = 0; i < HardPlaces.PLAYS; i++)
                play("cut", 120, 160, 1);

            var after = PracticeHistory.LastPlays(lines, "whole", "osu", mods, shared("cut", 120, 160));
            Assert.That(hardnessAt(notes(), 141, after), Is.EqualTo(1), "learnt in the cut");
            Assert.That(hardnessAt(notes(), 30, after), Is.EqualTo(hardnessAt(notes(), 30, whole)).Within(0.02), "the rest is remembered as it was");
        }

        private static string spot(string type, int from, int to, string more = "") => $"{{\"t\":\"{type}\",\"id\":\"ID\",\"start\":{number(time(from) - 100)},\"end\":{number(time(to) + 1)}{more}}}";

        [Test]
        public void TestStuckSpotsAreSharedToo()
        {
            string passed = $"{{\"t\":\"clean\",\"id\":\"ID\",\"from\":{number(time(54))},\"speed\":0.7,\"next\":null}}";

            play("whole", 0, 200, 0.9, more: string.Join('\n',
                spot("section", 50, 54, ",\"later\":false"), passed,
                spot("section", 130, 134, ",\"later\":true"), passed, spot("left", 130, 134),
                spot("section", 180, 184, ",\"later\":true"), passed, spot("left", 180, 184)));

            var parts = shared("whole", 120, 160);
            var left = (time(130) - 100, time(134) + 1);

            Assert.That(PracticeHistory.SpotsOf(lines, "cut", "osu", mods, parts), Is.EqualTo(new[] { (left.Item1, left.Item2, true) }));
            Assert.That(PracticeHistory.UnfinishedSpots(lines, "cut", "osu", mods, parts), Is.EqualTo(new[] { left }));

            var events = PracticeHistory.LastPlays(lines, "cut", "osu", mods, parts).Single().Events;
            Assert.That(events.Count(e => e.Type == EarlierPlay.EventType.Spot), Is.EqualTo(1));
            Assert.That(events.Count(e => e.Type == EarlierPlay.EventType.Learnt), Is.EqualTo(1), "only of that one");

            // Got through it in the cut, but never to the other one.
            play("cut", 120, 160, 0.9);
            Assert.That(PracticeHistory.UnfinishedSpots(lines, "whole", "osu", mods, shared("cut", 120, 160)), Is.EqualTo(new[] { (time(180) - 100, time(184) + 1) }));
        }
    }
}
