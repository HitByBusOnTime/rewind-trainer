// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using NUnit.Framework;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Taiko.Beatmaps;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Screens.Play;
using osu.Game.Tests.Visual;

namespace osu.Game.Rulesets.Taiko.Tests.Mods
{
    public partial class TestSceneTaikoModRewindOverload : ModTestScene
    {
        protected override Ruleset CreatePlayerRuleset() => new TaikoRuleset();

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
                Mod = new TaikoModMuted(),
                Autoplay = true,
                CreateBeatmap = () => new TaikoBeatmap()
                {
                    HitObjects =
                    {
                        new Hit { StartTime = 1000, Type = HitType.Centre },
                        new Hit { StartTime = 1150, Type = HitType.Rim },
                        new Hit { StartTime = 1300, Type = HitType.Centre },
                        new DrumRoll { StartTime = 2000, Duration = 1500 },
                        new Swell { StartTime = 4500, Duration = 2000 },
                        new Hit { StartTime = 8000, Type = HitType.Rim },
                    }
                },
                PassCondition = () => Player?.ScoreProcessor?.HasCompleted.Value == true && Player.ScoreProcessor.Accuracy.Value == 1 && Player.GameplayClockContainer.GetTrueGameplayRate() == rate,
            });

            AddStep("play it fast", () => Player.GameplayClockContainer.AdjustmentsFromMods.AddAdjustment(AdjustableProperty.Tempo, new BindableDouble(rate)));
        }
    }
}
