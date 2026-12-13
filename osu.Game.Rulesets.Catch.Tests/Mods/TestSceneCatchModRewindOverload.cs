// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using NUnit.Framework;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Game.Rulesets.Catch.Beatmaps;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Screens.Play;
using osu.Game.Tests.Visual;
using osuTK;

namespace osu.Game.Rulesets.Catch.Tests.Mods
{
    public partial class TestSceneCatchModRewindOverload : ModTestScene
    {
        protected override Ruleset CreatePlayerRuleset() => new CatchRuleset();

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
                Mod = new CatchModMuted(),
                Autoplay = true,
                CreateBeatmap = () => new CatchBeatmap()
                {
                    HitObjects =
                    {
                        new Fruit { StartTime = 1000, OriginalX = 100 },
                        new Fruit { StartTime = 1600, OriginalX = 400 },
                        new JuiceStream { StartTime = 3000, OriginalX = 100, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(200, 0) }) },
                        new Fruit { StartTime = 8000, OriginalX = 256 },
                    }
                },
                PassCondition = () => Player?.ScoreProcessor?.HasCompleted.Value == true && Player.ScoreProcessor.Accuracy.Value == 1 && Player.GameplayClockContainer.GetTrueGameplayRate() == rate,
            });

            AddStep("play it fast", () => Player.GameplayClockContainer.AdjustmentsFromMods.AddAdjustment(AdjustableProperty.Tempo, new BindableDouble(rate)));
        }
    }
}
