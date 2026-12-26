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
    /// Whether, and at what jumps, the player's hand leaves a circle too late (<see cref="LateLeaving"/>, 2026-12-24: "yes, build it when there's enough data").
    /// </summary>
    [TestFixture]
    public class LateLeavingTest
    {
        private const int circles = 90;

        /// <summary>
        /// Of circles of size 5, as it's written in the record.
        /// </summary>
        private const double radius = 32;

        private readonly List<string> lines = new List<string>();
        private readonly List<string> noteLines = new List<string>();
        private int day;

        [SetUp]
        public void SetUp()
        {
            day = 0;
            lines.Clear();
            noteLines.Clear();
        }

        /// <summary>
        /// Every third jump is a short quick one, the others are far and slow.
        /// </summary>
        private static bool isShort(int circle) => circle > 0 && circle % 3 == 0;

        private static double startOf(int circle) => 1000 + Enumerable.Range(1, circle).Sum(i => isShort(i) ? 120d : 400);

        /// <summary>
        /// Short ones are 3 radii long, and in the second half of the map a bit less or more in turns. The others are 6.
        /// </summary>
        private static double lengthOf(int circle) => isShort(circle) ? circle < circles / 2 ? 3 : circle % 2 == 0 ? 2.6 : 3.4 : 6;

        private static Vector2 positionOf(int circle) => new Vector2((float)Math.Round(200 + Enumerable.Range(1, circle).Sum(i => (i % 2 == 0 ? -1 : 1) * lengthOf(i) * radius)), 200);

        /// <param name="map">The map.</param>
        /// <param name="left">Which were left for too late at the first try.</param>
        /// <param name="came">Which the cursor came too late at for another reason.</param>
        /// <param name="sameDay">Whether it's the same day as the play before.</param>
        /// <param name="version">The version of the record.</param>
        /// <param name="places">Whether it was recorded where the circles were.</param>
        /// <param name="parts">The parts it's made of, if it's a Practice map.</param>
        private void play(string map, Func<int, bool> left, Func<int, bool>? came = null, bool sameDay = false, int version = 27, bool places = true, object[]? parts = null)
        {
            string id = $"p{lines.Count}";

            add(lines, new
            {
                t = "play", v = version, id, at = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(sameDay ? day : ++day), ruleset = "osu", mod = "RO",
                mods = new object[] { new { acronym = "RO" } }, map, title = $"song {map} [hard]", stars = 4, start = startOf(0), end = startOf(circles - 1), parts,
            });
            add(lines, new { t = "demands", id, effort = new MeasuredMapSpeed(mapOf().Playable.HitObjects, 30).Effort });

            bool missed(int i) => left(i) || came?.Invoke(i) == true;

            for (int i = 0; i < circles; i++)
            {
                if (missed(i))
                    add(lines, new { t = "rewind", id, missed = startOf(i), speed = 1, first = true, cause = "aim", says = left(i) ? "left too late" : "cursor too late" });
            }

            add(lines, new { t = "end", id, reached = startOf(circles - 1), finished = true });
            add(noteLines, new
            {
                t = "notes", id, ruleset = "osu", objects = Enumerable.Range(0, circles).Select(i => new[] { startOf(i), startOf(i) }),
                tries = Enumerable.Range(0, circles).Select(i => new object?[] { startOf(i), missed(i) ? null : 5, missed(i) ? 1 : 0, 1 }),
                places = places ? Enumerable.Range(0, circles).Select(i => new[] { (int)positionOf(i).X, (int)positionOf(i).Y }) : null,
                radius,
            });

            static void add(List<string> to, object line) => to.Add(JsonConvert.SerializeObject(line));
        }

        private PracticeSpots spots(params string[] there) => new PracticeSpots(lines, "osu", 0, hash => there.Contains(hash) ? mapOf() : null);

        private LateLeaving leaving => spots().Leaving(noteLines);

        private static PracticeSpots.Map mapOf()
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                Difficulty = new BeatmapDifficulty { CircleSize = 5 },
                HitObjects = Enumerable.Range(0, circles).Select(i => (HitObject)new HitCircle { StartTime = startOf(i), Position = positionOf(i) }).ToList(),
            };

            foreach (var hitObject in beatmap.HitObjects)
                hitObject.ApplyDefaults(beatmap.ControlPointInfo, beatmap.Difficulty);

            return new PracticeSpots.Map(beatmap, beatmap);
        }

        private static readonly string[] five_maps = { "a", "b", "c", "d", "e" };

        private static bool sometimes(int circle) => isShort(circle) && circle % 9 == 0;

        private void leaveLate(bool places = true)
        {
            // One of them is both.
            foreach (string map in five_maps)
                play(map, sometimes, i => i % 10 == 1, places: places);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TestNeededWhenItsMoreThanChance(bool places)
        {
            leaveLate(places);

            // Without where they were in the record it's looked up in the maps.
            var found = spots(five_maps).Leaving(noteLines);

            Assert.That(found.Needed(false), Is.True, found.Says);
            Assert.That(found.LeftLate, Is.EqualTo(5 * 9));
            Assert.That(found.CameLate, Is.EqualTo(5 * 17));
            Assert.That(found.ShareOfMisses, Is.EqualTo(9 / 17d).Within(0.01));
            Assert.That(found.MapsLeftLateOn, Is.EquivalentTo(five_maps));
        }

        /// <summary>
        /// Leaving later than usual happens now and then to everyone whose cursor comes too late.
        /// </summary>
        [Test]
        public void TestNotNeededByChance()
        {
            foreach (string map in five_maps)
                play(map, i => i is 9 or 18 or 27, i => i % 5 == 1);

            Assert.That(leaving.Needed(false), Is.False, leaving.Says);
        }

        [Test]
        public void TestNotNeededWithoutIt()
        {
            Assert.That(leaving.Needed(false), Is.False, "nothing played");

            foreach (string map in five_maps)
                play(map, _ => false, i => i % 10 == 1);

            Assert.That(leaving.Needed(false), Is.False);
            Assert.That(leaving.Needed(true), Is.False);
        }

        /// <summary>
        /// One map with a hard place isn't a habit.
        /// </summary>
        [Test]
        public void TestNotNeededForOneMap()
        {
            foreach (string map in five_maps)
                play(map, i => map == "a" && isShort(i));

            Assert.That(leaving.Needed(false), Is.False, leaving.Says);
        }

        /// <summary>
        /// Before it was looked at, every late cursor just came too late.
        /// </summary>
        [Test]
        public void TestOlderPlaysSayNothing()
        {
            for (int i = 0; i < 10; i++)
                play("old", _ => false, c => c % 2 == 0, version: 20);

            leaveLate();
            Assert.That(leaving.Needed(false), Is.True, leaving.Says);
            Assert.That(leaving.CameLate, Is.EqualTo(5 * 17));
        }

        /// <summary>
        /// What's done later on the same day isn't what's left of it.
        /// </summary>
        [Test]
        public void TestOnlyTheFirstTryOfADayCounts()
        {
            foreach (string map in five_maps)
            {
                play(map, _ => false);
                play(map, isShort, sameDay: true);
            }

            Assert.That(leaving.Needed(false), Is.False, leaving.Says);
        }

        /// <summary>
        /// Once they leave in time the parts go, but not for a single good day.
        /// </summary>
        [Test]
        public void TestGoesOnceItStops()
        {
            leaveLate();
            play("a", _ => false);
            Assert.That(leaving.Needed(true), Is.True, leaving.Says);

            for (int i = 0; i < 12; i++)
            {
                foreach (string map in five_maps)
                    play(map, _ => false, c => c % 30 == 1);
            }

            Assert.That(leaving.Needed(true), Is.False, leaving.Says);
        }

        /// <summary>
        /// What happens at one kind of jump tells about others like it, in any map.
        /// </summary>
        [Test]
        public void TestLikelierAtJumpsLikeThose()
        {
            leaveLate();
            var found = leaving;
            double usual = found.ChanceAt(new LateLeaving.Jump(5000, 50, false));

            Assert.That(usual, Is.EqualTo(found.Usual).Within(0.01), "nothing like it was played");
            Assert.That(found.ChanceAt(new LateLeaving.Jump(125, 3.2, false)), Is.GreaterThan(2 * usual));
            Assert.That(found.ChanceAt(new LateLeaving.Jump(400, 6, false)), Is.LessThan(usual / 2));
            Assert.That(found.ChanceAt(new LateLeaving.Jump(125, 3.2, true)), Is.InRange(usual, found.ChanceAt(new LateLeaving.Jump(125, 3.2, false))), "after a slider it's another one, but not altogether");
        }

        /// <summary>
        /// Practised until it's hit, a part stays until that's still so on another day.
        /// </summary>
        [Test]
        public void TestHitOnReturn()
        {
            bool hitOnReturn() => leaving.HitOnReturn("a", startOf(30), startOf(40));

            play("a", i => i == 33);
            play("a", _ => false, sameDay: true);
            Assert.That(hitOnReturn(), Is.False, "only later that day");

            play("a", _ => false, i => i == 36);
            Assert.That(hitOnReturn(), Is.False, "another one missed");

            play("a", i => i == 3);
            Assert.That(hitOnReturn(), Is.True);
            Assert.That(leaving.HitOnReturn("b", startOf(30), startOf(40)), Is.False, "never played");
        }

        /// <summary>
        /// The same jump many times in a row teaches that one, so the part is where they aren't all the same.
        /// </summary>
        [Test]
        public void TestPartHasDifferentJumps()
        {
            leaveLate();

            var part = spots("new").LeavingPart("new", 10, leaving);

            Assert.That(part, Is.Not.Null);
            Assert.That(part!.Value.spot.Leaving, Is.True);
            Assert.That(part.Value.spot.Sliders, Is.False);
            Assert.That(Enumerable.Range(0, circles).Count(i => isShort(i) && startOf(i) >= part.Value.spot.Start && startOf(i) <= part.Value.spot.End), Is.EqualTo(4), "as many of them as can be");

            Assert.That(spots("new").LeavingPart("gone", 10, leaving), Is.Null);
            Assert.That(spots("new").LeavingPart("new", 10, leaving, _ => false), Is.Null);

            var one = new LateLeaving.Jump(120, 3, false);
            Assert.That(one.IsLike(one with { Distance = 3.1 }), Is.True);
            Assert.That(one.IsLike(one with { Distance = 3.6 }), Is.False);
            Assert.That(one.IsLike(one with { Time = 150 }), Is.False);
            Assert.That(one.IsLike(one with { AfterSlider = true }), Is.False);
        }

        /// <summary>
        /// In a Practice map it's about the map each part is from, and the way from one part to the next isn't a jump.
        /// </summary>
        [Test]
        public void TestPartsCountForTheirMaps()
        {
            object part(string map, int from, int to) => new { map, start = startOf(from) + 50000, end = startOf(to) + 50000, at = startOf(from) };

            play("practice", i => i is 9 or 31, parts: new[] { part("x", 0, 30), part("y", 31, 60) });

            Assert.That(leaving.LeftLate, Is.EqualTo(1), "not the first note of the second part");
            Assert.That(leaving.MapsLeftLateOn, Is.EqualTo(new[] { "x" }));
            play("practice", _ => false, parts: new[] { part("x", 0, 30), part("y", 31, 60) });
            Assert.That(leaving.HitOnReturn("y", startOf(40) + 50000, startOf(50) + 50000), Is.True);
        }

        [Test]
        public void TestJumpsOfAMap()
        {
            var beatmap = new Beatmap
            {
                Difficulty = new BeatmapDifficulty { CircleSize = 5, SliderMultiplier = 1 },
                HitObjects =
                {
                    new HitCircle { StartTime = 1000, Position = new Vector2(100) },
                    new HitCircle { StartTime = 1300, Position = new Vector2(100, 200) },
                    new HitCircle { StartTime = 1600, Position = new Vector2(100, 230) },
                    new Slider { StartTime = 2000, Position = new Vector2(100, 100), Path = new SliderPath(new[] { new PathControlPoint(Vector2.Zero), new PathControlPoint(new Vector2(50, 0)) }) },
                    new HitCircle { StartTime = 3000, Position = new Vector2(250, 100) },
                    new HitCircle { StartTime = 5000, Position = new Vector2(100, 200) },
                    new Spinner { StartTime = 5300, Duration = 500 },
                    new HitCircle { StartTime = 6000, Position = new Vector2(100, 200) },
                }
            };

            foreach (var hitObject in beatmap.HitObjects)
                hitObject.ApplyDefaults(beatmap.ControlPointInfo, beatmap.Difficulty);

            var jumps = LateLeaving.JumpsOf(beatmap);

            Assert.That(jumps.Keys, Is.EqualTo(new[] { 1300d, 2000, 3000 }), "not to one that touches, nor with much time, nor around spinners");
            Assert.That(jumps[1300].Distance, Is.EqualTo(100 / radius).Within(0.05));
            Assert.That(jumps[1300].Time, Is.EqualTo(300));
            Assert.That(jumps[1300].AfterSlider, Is.False);
            Assert.That(jumps[3000].AfterSlider, Is.True);
            Assert.That(jumps[3000].Distance, Is.EqualTo(100 / radius).Within(0.05), "from the slider's end");
            Assert.That(jumps[3000].Time, Is.EqualTo(500).Within(1));
        }

        [Test]
        public void TestSavedInTheMap()
        {
            var part = new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Chosen: "123", Predicted: 0.4, Accuracy: 0.5, Leaving: true, Hidden: true);
            var saved = PracticePart.Decode(part.Encode());

            Assert.That(saved.Leaving, Is.True);
            Assert.That(saved.Sliders, Is.False);
            Assert.That(saved.Hidden, Is.True);
            Assert.That(saved.Accuracy, Is.EqualTo(0.5));
            Assert.That(PracticePart.Decode((part with { Leaving = false }).Encode()).Leaving, Is.False);
        }
    }
}
