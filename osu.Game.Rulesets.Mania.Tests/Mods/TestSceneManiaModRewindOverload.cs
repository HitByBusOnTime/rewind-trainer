// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using NUnit.Framework;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Objects;
using osu.Game.Screens.Play;
using osu.Game.Tests.Visual;

namespace osu.Game.Rulesets.Mania.Tests.Mods
{
    public partial class TestSceneManiaModRewindOverload : ModTestScene
    {
        protected override Ruleset CreatePlayerRuleset() => new ManiaRuleset();

        /// <summary>
        /// The top speed is whatever the player can keep up, so the game itself has to keep up: every kind of object, hit by autoplay.
        /// </summary>
        [TestCase(1.5)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(5)]
        public void TestEveryObjectWorksFast(double rate)
        {
            CreateModTest(new ModTestData
            {
                Mod = new ManiaModMuted(),
                Autoplay = true,
                CreateBeatmap = () => new ManiaBeatmap(new StageDefinition(4))
                {
                    HitObjects =
                    {
                        new Note { StartTime = 1000, Column = 0 },
                        new Note { StartTime = 1000, Column = 2 },
                        new Note { StartTime = 1150, Column = 1 },
                        new Note { StartTime = 1300, Column = 1 },
                        new HoldNote { StartTime = 2000, Duration = 1500, Column = 3 },
                        new HoldNote { StartTime = 2500, Duration = 1000, Column = 0 },
                        new Note { StartTime = 5000, Column = 2 },
                    }
                },
                PassCondition = () => Player?.ScoreProcessor?.HasCompleted.Value == true && Player.ScoreProcessor.Accuracy.Value == 1 && Player.GameplayClockContainer.GetTrueGameplayRate() == rate,
            });

            AddStep("play it fast", () => Player.GameplayClockContainer.AdjustmentsFromMods.AddAdjustment(AdjustableProperty.Tempo, new BindableDouble(rate)));
        }
    }
}
