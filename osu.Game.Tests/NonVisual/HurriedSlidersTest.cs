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
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Whether the player needs practice at sliders with the next note right after them (<see cref="HurriedSliders"/>, 2026-12-26: "if somoane gets this and dosent need slider practice to not apear for them").
    /// </summary>
    [TestFixture]
    public class HurriedSlidersTest
    {
        private const int sliders = 60;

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
        /// Every third one has the next note 50 ms after it, and the others 300 ms.
        /// </summary>
        private static bool isHurried(int slider) => slider % 3 == 0;

        private static double startOf(int slider) => 1000 + slider * 600;

        private static double endOf(int slider) => startOf(slider) + (isHurried(slider) ? 550 : 300);

        /// <param name="map">The map.</param>
        /// <param name="letGo">Which were let go of at the first try.</param>
        /// <param name="sameDay">Whether it's the same day as the play before.</param>
        private void play(string map, Func<int, bool> letGo, bool sameDay = false)
        {
            string id = $"p{lines.Count}";

            add(lines, new
            {
                t = "play", v = 26, id, at = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(sameDay ? day : ++day), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } },
                map, title = $"song {map} [hard]", stars = 4, start = startOf(0), end = startOf(sliders),
            });
            add(lines, new { t = "demands", id, effort = new MeasuredMapSpeed(mapOf().Playable.HitObjects, 30).Effort });

            for (int i = 0; i < sliders; i++)
            {
                if (letGo(i))
                    add(lines, new { t = "rewind", id, missed = startOf(i) + 40, speed = 1, first = true, cause = "timing" });
            }

            add(lines, new { t = "end", id, reached = startOf(sliders), finished = true });
            add(noteLines, new
            {
                t = "notes", id, ruleset = "osu", objects = Enumerable.Range(0, sliders).Select(i => new[] { startOf(i), endOf(i) }),
                tries = Enumerable.Range(0, sliders).Select(i => new object?[] { startOf(i), 5, 0, 1 }),
            });

            static void add(List<string> to, object line) => to.Add(JsonConvert.SerializeObject(line));
        }

        private PracticeSpots spots(params string[] there) => new PracticeSpots(lines, "osu", 0, hash => there.Contains(hash) ? mapOf() : null);

        private HurriedSliders held => spots().Sliders(noteLines);

        private static PracticeSpots.Map mapOf()
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo },
                HitObjects = Enumerable.Range(0, sliders).Select(i => (HitObject)new Slider
                {
                    // Only the second half has hurried ones, at the same time as the others otherwise.
                    StartTime = startOf(i), Position = new Vector2(100 + i % 5 * 20, 100 + i % 7 * 20), SliderVelocityMultiplier = 1,
                    Path = new SliderPath(new[] { new PathControlPoint(Vector2.Zero, PathType.LINEAR), new PathControlPoint(new Vector2(i >= sliders / 2 && isHurried(i) ? 55 : 30, 0)) }),
                }).ToList(),
            };

            foreach (var hitObject in beatmap.HitObjects)
                hitObject.ApplyDefaults(beatmap.ControlPointInfo, new BeatmapDifficulty { SliderMultiplier = 1 });

            return new PracticeSpots.Map(beatmap, beatmap);
        }

        private static readonly string[] five_maps = { "a", "b", "c", "d", "e" };

        [Test]
        public void TestNeededWhenHurriedOnesAreLetGoOf()
        {
            foreach (string map in five_maps)
                play(map, i => isHurried(i) && i % 9 == 0);

            Assert.That(held.Needed(false), Is.True, held.Says);
            Assert.That(held.LetGo, Is.GreaterThan(0.25));
            Assert.That(held.OthersLetGo, Is.Zero);
            Assert.That(held.ShareOfMisses, Is.EqualTo(1));
            Assert.That(held.MapsLetGoOn, Is.EquivalentTo(five_maps));
        }

        [Test]
        public void TestNotNeededWhenNoneAreLetGoOf()
        {
            foreach (string map in five_maps)
                play(map, _ => false);

            Assert.That(held.Needed(false), Is.False);
            Assert.That(held.Needed(true), Is.False);
        }

        [Test]
        public void TestNotNeededWithoutARecord() => Assert.That(held.Needed(false), Is.False);

        /// <summary>
        /// Someone who lets go of all kinds alike has no such habit.
        /// </summary>
        [Test]
        public void TestNotNeededWhenItsAllSliders()
        {
            foreach (string map in five_maps)
                play(map, i => i % 7 == 0);

            Assert.That(held.Needed(false), Is.False, held.Says);
        }

        /// <summary>
        /// One map with a slider that's hard to hold isn't a habit.
        /// </summary>
        [Test]
        public void TestNotNeededForOneMap()
        {
            foreach (string map in five_maps)
                play(map, i => map == "a" && isHurried(i));

            Assert.That(held.Needed(false), Is.False, held.Says);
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
                play(map, isHurried, sameDay: true);
            }

            Assert.That(held.Needed(false), Is.False, held.Says);
        }

        /// <summary>
        /// Once they hold them the parts go, but not for a single good day.
        /// </summary>
        [Test]
        public void TestGoesOnceItStops()
        {
            for (int i = 0; i < 4; i++)
            {
                foreach (string map in five_maps)
                    play(map, s => isHurried(s) && s % 9 == 0);
            }

            play("a", _ => false);
            Assert.That(held.Needed(true), Is.True, held.Says);

            for (int i = 0; i < 12; i++)
            {
                foreach (string map in five_maps)
                    play(map, _ => false);
            }

            Assert.That(held.Needed(true), Is.False, held.Says);
        }

        /// <summary>
        /// Practised until it's held, a part stays until that's still so on another day.
        /// </summary>
        [Test]
        public void TestHeldOnReturn()
        {
            bool heldOnReturn() => held.HeldOnReturn("a", startOf(30), startOf(40));

            play("a", i => i == 33);
            play("a", _ => false, sameDay: true);
            Assert.That(heldOnReturn(), Is.False, "only later that day");

            play("a", i => i == 36);
            Assert.That(heldOnReturn(), Is.False, "another one let go of");

            play("a", i => i == 3);
            Assert.That(heldOnReturn(), Is.True);
            Assert.That(held.HeldOnReturn("b", startOf(30), startOf(40)), Is.False, "never played");
        }

        /// <summary>
        /// Where a map has them, and never where they're held by now.
        /// </summary>
        [Test]
        public void TestPartIsWhereTheyAre()
        {
            foreach (string map in five_maps)
                play(map, i => isHurried(i) && i % 9 == 0);

            var part = spots("new").SliderPart("new", 8, held);

            Assert.That(part, Is.Not.Null);
            Assert.That(part!.Value.spot.Sliders, Is.True);
            Assert.That(part.Value.spot.Start, Is.GreaterThanOrEqualTo(startOf(sliders / 2 - 8)));
            Assert.That(Enumerable.Range(0, sliders).Count(i => i >= sliders / 2 && isHurried(i) && startOf(i) >= part.Value.spot.Start && startOf(i) <= part.Value.spot.End), Is.GreaterThanOrEqualTo(3));

            Assert.That(spots("new").SliderPart("gone", 8, held), Is.Null);
            Assert.That(spots("new").SliderPart("new", 8, held, _ => false), Is.Null);
        }

        [Test]
        public void TestSavedInTheMap()
        {
            var part = new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Chosen: "123", Predicted: 0.4, Accuracy: 0.5, Sliders: true);
            var saved = PracticePart.Decode(part.Encode());

            Assert.That(saved.Sliders, Is.True);
            Assert.That(saved.Accuracy, Is.EqualTo(0.5));
            Assert.That(PracticePart.Decode((part with { Sliders = false }).Encode()).Sliders, Is.False);
        }
    }
}
