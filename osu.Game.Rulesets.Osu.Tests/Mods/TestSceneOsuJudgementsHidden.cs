// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osu.Game.Tests.Visual;
using osuTK;

namespace osu.Game.Rulesets.Osu.Tests.Mods
{
    /// <summary>
    /// No 300 / 100 / 50 / miss pops up in osu!, while the scoring is the same as ever.
    /// </summary>
    public partial class TestSceneOsuJudgementsHidden : OsuModTestScene
    {
        private bool sawJudgement;
        private ScheduledDelegate? watcher;

        private void watchJudgements() => AddStep("watch the judgements shown", () =>
        {
            sawJudgement = false;
            watcher = Scheduler.AddDelayed(() =>
            {
                if (Player?.DrawableRuleset != null && Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableOsuJudgement>().Any(j => j.IsAlive && j.Result != null))
                    sawJudgement = true;
            }, 0, true);
        });

        [Test]
        public void TestHitsShowNothing()
        {
            CreateModTest(new ModTestData
            {
                Mod = new OsuModMuted(),
                Autoplay = true,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = Enumerable.Range(0, 6).Select(i => (HitObject)new HitCircle { StartTime = 1000 + i * 300, Position = new Vector2(100 + i * 60, 192) }).ToList(),
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            watchJudgements();
            AddUntilStep("all the circles were hit", () => Player.ScoreProcessor.JudgedHits, () => Is.EqualTo(6));
            AddAssert("no 300 showed", () => sawJudgement, () => Is.False);
            AddAssert("still scored as 300s", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Great), () => Is.EqualTo(6));
            AddStep("stop watching", () => watcher?.Cancel());
        }

        [Test]
        public void TestMissesShowNothing()
        {
            CreateModTest(new ModTestData
            {
                Mod = new OsuModMuted(),
                Autoplay = false,
                CreateBeatmap = () => new Beatmap { HitObjects = new List<HitObject> { new HitCircle { StartTime = 1000, Position = new Vector2(256, 192) } } },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            watchJudgements();
            AddUntilStep("the circle was missed", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.EqualTo(1));
            AddWaitStep("give a pop-up time to show", 5);
            AddAssert("no miss showed", () => sawJudgement, () => Is.False);
            AddStep("stop watching", () => watcher?.Cancel());
        }
    }
}
