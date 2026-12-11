// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Timing;
using osu.Game.Configuration;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Osu.Tests.Mods
{
    /// <summary>
    /// Rewind Trainer skips the waiting before the first object and in breaks by itself.
    /// Test clocks run much faster than real time, so these count the skips rather than time them.
    /// </summary>
    public partial class TestSceneAutoSkip : OsuModTestScene
    {
        private void autoSkip(bool on) => AddStep($"auto-skip {(on ? "on" : "off")}", () => LocalConfig.SetValue(OsuSetting.AutoSkip, on));

        private static Beatmap longIntro() => new Beatmap
        {
            HitObjects = new List<HitObject> { new HitCircle { StartTime = 15000, Position = new Vector2(256, 192) } },
        };

        private static Beatmap longBreak() => new Beatmap
        {
            HitObjects = new List<HitObject>
            {
                new HitCircle { StartTime = 1000, Position = new Vector2(256, 192) },
                new HitCircle { StartTime = 20000, Position = new Vector2(256, 192) },
            },
            Breaks = { new BreakPeriod(1500, 18800) },
        };

        private bool allHit() => Player.ScoreProcessor.HitEvents.All(e => e.Result.IsHit());

        [SetUpSteps]
        public void SetUpLenientClock() => AddStep("clock jumps as in tests", () => FrameStabilityContainer.StrictClockJumpsInTests = false);

        [OneTimeTearDown]
        public void TearDownStrictClock() => FrameStabilityContainer.StrictClockJumpsInTests = false;

        /// <summary>
        /// Release builds refuse a jump in time of more than half a second, which tests let through. The first auto-skip
        /// of a break was refused there: the song played on while gameplay stayed frozen at the start of the break.
        /// No autoplay, because a replay is always allowed to jump.
        /// </summary>
        [Test]
        public void TestBreakSkipDoesNotFreezeInReleaseBuilds()
        {
            autoSkip(true);
            AddStep("refuse big jumps, as release builds do", () => FrameStabilityContainer.StrictClockJumpsInTests = true);

            // No mod: the scene can't fail anyway, and a rewind mod would keep rewinding to the missed first circle.
            CreateModTest(new ModTestData
            {
                Autoplay = false,
                CreateBeatmap = longBreak,
                // Gameplay itself, not just the song, gets to the end of the break.
                PassCondition = () => Player.WaitsSkipped == 1 && Player.DrawableRuleset.FrameStableClock.CurrentTime > 17500,
            });
        }

        [Test]
        public void TestLongIntroIsSkipped()
        {
            autoSkip(true);

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = true,
                CreateBeatmap = longIntro,
                PassCondition = () => Player.ScoreProcessor.JudgedHits >= 1 && Player.WaitsSkipped == 1 && allHit(),
            });
        }

        [Test]
        public void TestLongBreakIsSkipped()
        {
            autoSkip(true);

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = true,
                CreateBeatmap = longBreak,
                // Skipped only once, and the circle after it still comes in time to be hit.
                PassCondition = () => Player.ScoreProcessor.JudgedHits >= 2 && Player.WaitsSkipped == 1 && allHit(),
            });
        }

        [Test]
        public void TestNothingIsSkippedWhenTurnedOff()
        {
            autoSkip(false);

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = true,
                CreateBeatmap = longBreak,
                PassCondition = () => Player.ScoreProcessor.JudgedHits >= 2 && Player.WaitsSkipped == 0,
            });
        }

        [Test]
        public void TestRewindsStillWork()
        {
            bool sawMiss = false, sawRewind = false;

            autoSkip(true);

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = false, // no input at all -> the circle is missed
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject> { new HitCircle { StartTime = 8000, Position = new Vector2(256, 192) } },
                },
                PassCondition = () =>
                {
                    double t = Player.GameplayClockContainer.CurrentTime;

                    if (!sawMiss && t > 8000)
                        sawMiss = true;

                    // missed at 8000 -> rewinds to 7500, which isn't skipped again
                    if (sawMiss && t < 7600)
                        sawRewind = true;

                    return sawRewind && t > 7800 && Player.WaitsSkipped == 1 && !Player.GameplayState.HasFailed;
                },
            });
        }
    }
}
