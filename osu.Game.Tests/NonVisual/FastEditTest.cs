// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Screens.Edit;
using osu.Game.Tests.Beatmaps;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class FastEditTest
    {
        /// <summary>
        /// An osu! map 10 s long: a circle every second from 0 to 10 s.
        /// </summary>
        private static Beatmap osuMap()
        {
            var beatmap = new Beatmap
            {
                BeatmapInfo =
                {
                    Ruleset = new OsuRuleset().RulesetInfo,
                    DifficultyName = "Insane",
                    Difficulty = { CircleSize = 4 },
                },
            };

            for (int i = 0; i <= 10; i++)
                beatmap.HitObjects.Add(new HitCircle { StartTime = i * 1000, Position = new Vector2(40 + i * 40, 100) });

            return beatmap;
        }

        [Test]
        public void TestExactCopyFromALittleBeforeThePointPlayed()
        {
            var working = new TestWorkingBeatmap(osuMap());

            var copy = FastEdit.MakePracticeCopy(working, new OsuRuleset().RulesetInfo, 6000, new[] { "Insane" });

            // 2% of 10 s is 0.2 s, so everything from 5.8 s on is kept and everything before it removed.
            Assert.That(copy.HitObjects.Select(h => h.StartTime), Is.EqualTo(new double[] { 6000, 7000, 8000, 9000, 10000 }));

            // From 6.4 s, the run-up starts at 6.2 s, so the object at 6 s goes too (5% would have kept it).
            var later = FastEdit.MakePracticeCopy(working, new OsuRuleset().RulesetInfo, 6400, new[] { "Insane" });
            Assert.That(later.HitObjects.Select(h => h.StartTime), Is.EqualTo(new double[] { 7000, 8000, 9000, 10000 }));
            Assert.That(copy.BeatmapInfo.DifficultyName, Is.EqualTo("Insane (fast edit)"));
            Assert.That(copy.BeatmapInfo.EditorTimestamp, Is.EqualTo(6000), "the editor opens where play was");
            Assert.That(copy.BeatmapInfo.Ruleset.ShortName, Is.EqualTo("osu"));
            Assert.That(copy.BeatmapInfo.ID, Is.Not.EqualTo(working.BeatmapInfo.ID));
            Assert.That(working.Beatmap.HitObjects, Has.Count.EqualTo(11), "the map played is untouched");
        }

        [Test]
        public void TestNameDoesNotClashWithAnEarlierOne()
        {
            var copy = FastEdit.MakePracticeCopy(new TestWorkingBeatmap(osuMap()), new OsuRuleset().RulesetInfo, 6000, new[] { "Insane", "Insane (fast edit)" });

            Assert.That(copy.BeatmapInfo.DifficultyName, Is.Not.EqualTo("Insane (fast edit)"));
            Assert.That(copy.BeatmapInfo.DifficultyName, Does.StartWith("Insane (fast edit)"));
        }

        [Test]
        public void TestAConvertBecomesADifficultyInTheModePlayed()
        {
            var working = new TestWorkingBeatmap(osuMap());
            var mania = new ManiaRuleset().RulesetInfo;

            var copy = FastEdit.MakePracticeCopy(working, mania, 6000, new[] { "Insane" });

            Assert.That(copy.BeatmapInfo.Ruleset.ShortName, Is.EqualTo("mania"));
            Assert.That(copy.HitObjects, Is.Not.Empty);
            Assert.That(copy.HitObjects, Has.All.InstanceOf<ManiaHitObject>(), "the notes as played in mania");
            Assert.That(copy.HitObjects.Min(h => h.StartTime), Is.GreaterThanOrEqualTo(5500));

            // Saved with its key count, which places the notes in their columns: as many as the conversion made.
            int keys = copy.HitObjects.Cast<ManiaHitObject>().Max(h => h.Column) + 1;
            Assert.That(copy.Difficulty.CircleSize, Is.EqualTo(keys));
            Assert.That(copy.BeatmapInfo.Difficulty.CircleSize, Is.EqualTo(keys));
            Assert.That(keys, Is.GreaterThan(1));

            Assert.That(working.BeatmapInfo.Ruleset.ShortName, Is.EqualTo("osu"), "the map played is untouched");
            Assert.That(working.BeatmapInfo.Difficulty.CircleSize, Is.EqualTo(4));
        }
    }
}
