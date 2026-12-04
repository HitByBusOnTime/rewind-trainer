// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Tests.Visual;

namespace osu.Game.Rulesets.Mania.Tests.Mods
{
    /// <summary>
    /// Mania shows no judgement pop-up at all: not for hits, not for misses.
    /// </summary>
    public partial class TestSceneManiaHitJudgementsHidden : ModTestScene
    {
        protected override Ruleset CreatePlayerRuleset() => new ManiaRuleset();

        private bool sawHitJudgement, sawMissJudgement;
        private ScheduledDelegate? watcher;

        private void watchJudgements() => AddStep("watch the judgements shown", () =>
        {
            sawHitJudgement = sawMissJudgement = false;
            watcher = Scheduler.AddDelayed(() =>
            {
                if (Player?.DrawableRuleset == null)
                    return;

                foreach (var judgement in Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableManiaJudgement>().Where(j => j.IsAlive && j.Result != null))
                {
                    if (judgement.Result!.IsHit)
                        sawHitJudgement = true;
                    else
                        sawMissJudgement = true;
                }
            }, 0, true);
        });

        [Test]
        public void TestHitsShowNothing()
        {
            CreateModTest(new ModTestData
            {
                Mod = new ManiaModColumnColours(),
                Autoplay = true,
                CreateBeatmap = () => new Beatmap { HitObjects = Enumerable.Range(0, 8).Select(i => (HitObject)new Note { StartTime = 1000 + i * 250, Column = i % 4 }).ToList() },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            watchJudgements();
            AddUntilStep("all the notes were hit", () => Player.ScoreProcessor.JudgedHits, () => Is.EqualTo(8));
            AddAssert("no judgement showed", () => sawHitJudgement, () => Is.False);
            AddAssert("scored as 300s, never Perfect or Good", () =>
                Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Great) == 8
                && Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Perfect) == 0
                && Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Good) == 0);
            AddStep("stop watching", () => watcher?.Cancel());
        }

        [Test]
        public void TestMissesShowNothing()
        {
            CreateModTest(new ModTestData
            {
                Mod = new ManiaModColumnColours(),
                Autoplay = false,
                CreateBeatmap = () => new Beatmap { HitObjects = new List<HitObject> { new Note { StartTime = 1000 } } },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            watchJudgements();
            AddUntilStep("the note was missed", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.EqualTo(1));
            AddWaitStep("give a pop-up time to show", 5);
            AddAssert("no MISS showed", () => sawMissJudgement, () => Is.False);
            AddAssert("no hit judgement showed", () => sawHitJudgement, () => Is.False);
            AddStep("stop watching", () => watcher?.Cancel());
        }
    }
}
