// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Scoring;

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
            var circles = new[] { 1000.0, 1500, 2000, 2500 }.Select(t => new HitCircle { StartTime = t }).ToList();
            var held = new Slider { StartTime = 3000, Path = new SliderPath(new[] { new PathControlPoint(osuTK.Vector2.Zero, PathType.LINEAR), new PathControlPoint(new osuTK.Vector2(200, 0)) }) };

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

            // The main record stays as it was.
            Assert.That(File.ReadAllText(storage.GetFullPath(PracticeLog.FILENAME)), Does.Not.Contain("\"tries\""));
        }

        private static JudgementResult result(HitObject hitObject, HitResult type, double offset)
            => new JudgementResult(hitObject, hitObject.CreateJudgement()) { Type = type, TimeOffset = offset };
    }
}
