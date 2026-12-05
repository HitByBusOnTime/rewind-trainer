// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.Taiko.UI;
using osu.Game.Tests.Visual;

namespace osu.Game.Rulesets.Taiko.Tests.Mods
{
    /// <summary>
    /// No GREAT / GOOD / MISS pops up in taiko, while the scoring is the same as ever and the drum still shows each hit.
    /// </summary>
    public partial class TestSceneTaikoJudgementsHidden : TaikoModTestScene
    {
        private bool sawJudgement, sawExplosion;
        private ScheduledDelegate? watcher;

        private void watchJudgements() => AddStep("watch the judgements shown", () =>
        {
            sawJudgement = sawExplosion = false;
            watcher = Scheduler.AddDelayed(() =>
            {
                if (Player?.DrawableRuleset == null)
                    return;

                if (Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableTaikoJudgement>().Any(j => j.IsAlive && j.Result != null))
                    sawJudgement = true;

                if (Player.DrawableRuleset.Playfield.ChildrenOfType<HitExplosion>().Any(e => e.IsAlive && e.JudgedObject != null))
                    sawExplosion = true;
            }, 0, true);
        });

        [Test]
        public void TestHitsShowNothing()
        {
            CreateModTest(new ModTestData
            {
                Mod = new TaikoModMuted(),
                Autoplay = true,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = Enumerable.Range(0, 6).Select(i => (HitObject)new Hit { StartTime = 1000 + i * 300, Type = i % 2 == 0 ? HitType.Centre : HitType.Rim }).ToList(),
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            watchJudgements();
            AddUntilStep("all the notes were hit", () => Player.ScoreProcessor.JudgedHits, () => Is.EqualTo(6));
            AddAssert("no GREAT showed", () => sawJudgement, () => Is.False);
            AddAssert("the drum still showed the hits", () => sawExplosion);
            AddAssert("still scored as GREATs", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Great), () => Is.EqualTo(6));
            AddStep("stop watching", () => watcher?.Cancel());
        }

        [Test]
        public void TestMissesShowNothing()
        {
            CreateModTest(new ModTestData
            {
                Mod = new TaikoModMuted(),
                Autoplay = false,
                CreateBeatmap = () => new Beatmap { HitObjects = new List<HitObject> { new Hit { StartTime = 1000 } } },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            watchJudgements();
            AddUntilStep("the note was missed", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.EqualTo(1));
            AddWaitStep("give a pop-up time to show", 5);
            AddAssert("no MISS showed", () => sawJudgement, () => Is.False);
            AddStep("stop watching", () => watcher?.Cancel());
        }
    }
}
