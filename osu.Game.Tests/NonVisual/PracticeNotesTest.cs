// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Taiko;
using osu.Game.Rulesets.Taiko.Objects;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// What's kept to look for a mistake made in every game mode: each first try, and when the map's notes are.
    /// </summary>
    [TestFixture]
    public class PracticeNotesTest
    {
        [Test]
        public void TestEveryFirstTryIsKept()
        {
            var circles = new[] { 1000.0, 1500, 2000, 2500 }.Select((t, i) => new HitCircle { StartTime = t, Position = new osuTK.Vector2(100 + 100 * i, 50) }).ToList();
            var held = new Slider { StartTime = 3000, Position = new osuTK.Vector2(10, 20), Path = new SliderPath(new[] { new PathControlPoint(osuTK.Vector2.Zero, PathType.LINEAR), new PathControlPoint(new osuTK.Vector2(200, 0)) }) };

            var beatmap = new Beatmap<OsuHitObject> { BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo } };
            beatmap.HitObjects.AddRange(circles);
            beatmap.HitObjects.Add(held);

            foreach (var h in beatmap.HitObjects)
                h.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());

            using var storage = new TemporaryNativeStorage("practice-notes");
            var log = new PracticeLog(storage, beatmap, new OsuRuleset(), new Mod[] { new OsuModRewindOverloadOnMiss() });

            log.Tried(result(circles[0], HitResult.Great, -20), 0.5, false);
            log.Tried(result(circles[1], HitResult.Miss, 0), 1, false);
            // Tried again after a rewind: not a first try.
            log.Tried(result(circles[1], HitResult.Great, 5), 1, false);
            // While a spot is repeated slower: says too little.
            log.Tried(result(circles[2], HitResult.Great, 5), 0.6, true);
            log.Tried(result(circles[3], HitResult.Ok, 30), 1.2, false);
            log.Tried(result(held.HeadCircle, HitResult.Great, 10), 1.2, false);
            // A tick isn't something to hit on time.
            log.Tried(result(held.NestedHitObjects.OfType<SliderTick>().FirstOrDefault() ?? (HitObject)held.TailCircle, HitResult.LargeTickHit, 0), 1.2, false);
            log.End(true);

            string[] lines = File.ReadAllLines(storage.GetFullPath(PracticeLog.NOTES_FILENAME));
            Assert.That(lines, Has.Length.EqualTo(1));

            var notes = JObject.Parse(lines[0]);
            Assert.That((string?)notes["ruleset"], Is.EqualTo("osu"));
            Assert.That(notes["objects"]!.Select(o => ((double)o[0]!, (double)o[1]!)), Is.EqualTo(new[] { (1000.0, 1000.0), (1500, 1500), (2000, 2000), (2500, 2500), (3000, held.EndTime) }).Within(0.1));

            var tries = notes["tries"]!.Select(t => ((double)t[0]!, (double?)t[1], (int)t[2]!, (double)t[3]!)).ToArray();
            Assert.That(tries, Is.EqualTo(new (double, double?, int, double)[] { (1000, -40, 0, 0.5), (1500, null, 1, 1), (2500, 25, 0, 1.2), (3000, 8.3, 0, 1.2) }));

            // Where each of those was, for a slider with its end.
            Assert.That(notes["places"]!.Select(p => p.Select(v => (int)v).ToArray()), Is.EqualTo(new[] { new[] { 100, 50 }, new[] { 200, 50 }, new[] { 400, 50 }, new[] { 10, 20, 210, 20 } }));
            Assert.That((double)notes["radius"]!, Is.EqualTo(32));

            // The main record stays as it was.
            Assert.That(File.ReadAllText(storage.GetFullPath(PracticeLog.FILENAME)), Does.Not.Contain("\"tries\""));
        }

        /// <summary>
        /// "just colect data so we can find out what its going on" (2026-12-25): how the tries after the first went, in what's shared, and the presses, which stay on this computer.
        /// </summary>
        [Test]
        public void TestOtherTriesAndPresses()
        {
            var circles = new[] { 1000.0, 1500 }.Select(t => new HitCircle { StartTime = t }).ToList();
            var beatmap = new Beatmap<OsuHitObject> { BeatmapInfo = { Ruleset = new OsuRuleset().RulesetInfo } };
            beatmap.HitObjects.AddRange(circles);

            foreach (var h in circles)
                h.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());

            using var storage = new TemporaryNativeStorage("practice-again");
            var log = new PracticeLog(storage, beatmap, new OsuRuleset(), new Mod[] { new OsuModRewindOverloadOnMiss() });

            log.Pressed(0, 1000);
            log.Tried(result(circles[0], HitResult.Great, 0), 1, false);
            // Another key while the first one is still down.
            log.Pressed(1, 1050);
            log.Released(0, 1080, 1);
            log.Released(1, 1130, 0.5);
            log.Pressed(0, 1420);
            log.Tried(result(circles[1], HitResult.Miss, -80), 1, false);

            // Back with the key still down, then late, then right in a slower pass.
            log.Pressed(1, 1000);
            log.Released(0, 1450, 1);
            log.Released(1, 1090, 1);
            log.Tried(result(circles[0], HitResult.Great, 0), 1, false);
            log.Tried(result(circles[1], HitResult.Miss, 90), 1, false);
            log.Tried(result(circles[1], HitResult.Great, 10), 0.5, true);
            log.End(true);

            var notes = JObject.Parse(File.ReadAllLines(storage.GetFullPath(PracticeLog.NOTES_FILENAME)).Single());
            Assert.That(notes["tries"]!.Count(), Is.EqualTo(2));
            Assert.That(numbers(notes["again"]!), Is.EqualTo(new[] { new double?[] { 1000, 0, 0, 1 }, new double?[] { 1500, null, 1, 1 }, new double?[] { 1500, 20, 0, 0.5 } }));

            var presses = JObject.Parse(File.ReadAllLines(storage.GetFullPath(PracticeLog.PRESSES_FILENAME)).Single());
            Assert.That((string?)presses["id"], Is.EqualTo((string?)notes["id"]));
            Assert.That(numbers(presses["presses"]!), Is.EqualTo(new[] { new double?[] { 1000, 0, 80 }, new double?[] { 1050, 1, 160 }, new double?[] { 1420, 0, null }, new double?[] { 1000, 1, 90 } }));

            // Nobody agreed to share those.
            Assert.That(notes.ContainsKey("presses"), Is.False);
            Assert.That(File.ReadAllText(storage.GetFullPath(PracticeLog.FILENAME)), Does.Not.Contain("\"presses\""));

            static double?[][] numbers(JToken list) => list.Select(l => l.Select(v => (double?)v).ToArray()).ToArray();
        }

        /// <summary>
        /// "add the habit finder to claudeflare data colection as well" (2026-12-25): what kind of place it was has to be in what's shared, as the map isn't.
        /// </summary>
        [Test]
        public void TestPlacesInTheOtherModes()
        {
            var mania = new HitObject[] { new Note { StartTime = 1000, Column = 2 }, new Note { StartTime = 1500, Column = 6 } };
            var taiko = new HitObject[] { new Hit { StartTime = 1000, Type = HitType.Centre }, new Hit { StartTime = 1500, Type = HitType.Rim } };
            var fruits = new HitObject[] { new Fruit { StartTime = 1000, X = 30 }, new Fruit { StartTime = 1500, X = 470.4f } };

            var inMania = record(new ManiaRuleset(), mania);
            Assert.That(placesIn(inMania), Is.EqualTo(new[] { 2, 6 }));
            Assert.That((int)inMania["keys"]!, Is.EqualTo(7));

            Assert.That(placesIn(record(new TaikoRuleset(), taiko)), Is.EqualTo(new[] { 0, 1 }));
            Assert.That(placesIn(record(new CatchRuleset(), fruits)), Is.EqualTo(new[] { 30, 470 }));

            static int[] placesIn(JObject line) => line["places"]!.Select(p => (int)p.Single()).ToArray();

            static JObject record(Ruleset ruleset, HitObject[] objects)
            {
                var beatmap = new Beatmap { BeatmapInfo = { Ruleset = ruleset.RulesetInfo } };
                beatmap.HitObjects.AddRange(objects);

                foreach (var h in objects)
                    h.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());

                using var storage = new TemporaryNativeStorage("practice-places");
                var log = new PracticeLog(storage, beatmap, ruleset, Array.Empty<Mod>());

                foreach (var h in objects)
                    log.Tried(result(h, HitResult.Great, 0), 1, false);

                log.End(true);
                return JObject.Parse(File.ReadAllLines(storage.GetFullPath(PracticeLog.NOTES_FILENAME)).Single());
            }
        }

        private static JudgementResult result(HitObject hitObject, HitResult type, double offset)
            => new JudgementResult(hitObject, hitObject.CreateJudgement()) { Type = type, TimeOffset = offset };
    }
}
