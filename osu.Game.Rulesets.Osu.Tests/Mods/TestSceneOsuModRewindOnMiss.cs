// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Graphics.Containers;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Judgements;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Scoring;
using osu.Game.Tests.Visual;
using osu.Game.Utils;
using osuTK;
using osuTK.Input;

namespace osu.Game.Rulesets.Osu.Tests.Mods
{
    public partial class TestSceneOsuModRewindOnMiss : OsuModTestScene
    {
        private static Slider slider(double startTime)
        {
            var result = new Slider
            {
                StartTime = startTime,
                Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(300, 0) }),
            };

            result.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());
            return result;
        }

        private static Spinner spinner(double startTime, double duration) => new Spinner { StartTime = startTime, Duration = duration };

        private static JudgementResult resultOf(HitObject hitObject, HitResult type)
            => new JudgementResult(hitObject, hitObject.CreateJudgement()) { Type = type };

        [TestCase(HitResult.Great, false)]
        [TestCase(HitResult.Ok, false)]
        [TestCase(HitResult.Meh, false)]
        [TestCase(HitResult.Miss, true)]
        public void TestMissTriggers(HitResult type, bool expected)
            => Assert.That(new OsuModRewindOnMiss().ShouldRewind(resultOf(new HitCircle(), type)), Is.EqualTo(expected));

        [TestCase(HitResult.Great, false)]
        [TestCase(HitResult.Ok, true)]
        [TestCase(HitResult.Meh, true)]
        [TestCase(HitResult.Miss, true)]
        public void TestNotSSTriggers(HitResult type, bool expected)
            => Assert.That(new OsuModRewindOnNotSS().ShouldRewind(resultOf(new HitCircle(), type)), Is.EqualTo(expected));

        private static IEnumerable<object[]> sliderResults()
        {
            var slider = new Slider();

            yield return new object[] { "head miss", new SliderHeadCircle(), HitResult.Miss, true };
            yield return new object[] { "head hit", new SliderHeadCircle(), HitResult.Great, false };
            yield return new object[] { "tick miss", new SliderTick(), HitResult.LargeTickMiss, true };
            yield return new object[] { "repeat miss", new SliderRepeat(slider), HitResult.LargeTickMiss, true };
            yield return new object[] { "end dropped", new SliderTailCircle(slider), HitResult.IgnoreMiss, true };
            yield return new object[] { "end held", new SliderTailCircle(slider), HitResult.SliderTailHit, false };
            yield return new object[] { "classic end dropped", new SliderTailCircle(slider) { ClassicSliderBehaviour = true }, HitResult.SmallTickMiss, true };
            yield return new object[] { "classic slider missed", new Slider { ClassicSliderBehaviour = true }, HitResult.Miss, true };
            yield return new object[] { "slider display result", new Slider(), HitResult.IgnoreMiss, false };
            yield return new object[] { "spinner tick", new SpinnerTick(), HitResult.IgnoreMiss, false };
            yield return new object[] { "spinner bonus", new SpinnerBonusTick(), HitResult.IgnoreMiss, false };
        }

        [TestCaseSource(nameof(sliderResults))]
        public void TestMissOnSliderParts(string name, HitObject hitObject, HitResult type, bool expected)
            => Assert.That(new OsuModRewindOnMiss().ShouldRewind(resultOf(hitObject, type)), Is.EqualTo(expected), name);

        [TestCaseSource(nameof(sliderResults))]
        public void TestNotSSOnSliderParts(string name, HitObject hitObject, HitResult type, bool expected)
            => Assert.That(new OsuModRewindOnNotSS().ShouldRewind(resultOf(hitObject, type)), Is.EqualTo(expected), name);

        [Test]
        public void TestNotSSOnSliderTicks()
        {
            var mod = new OsuModRewindOnNotSS();

            Assert.That(mod.ShouldRewind(resultOf(new SliderTick(), HitResult.LargeTickHit)), Is.False);
            Assert.That(mod.ShouldRewind(resultOf(new SliderTick(), HitResult.LargeTickMiss)), Is.True);
        }

        [Test]
        public void TestNotSSIgnoresSpinnerBonus()
        {
            // Not getting bonus spins doesn't cost an SS.
            Assert.That(new OsuModRewindOnNotSS().ShouldRewind(resultOf(new SpinnerBonusTick(), HitResult.IgnoreMiss)), Is.False);
        }

        [Test]
        public void TestRewindModsAreMutuallyExclusive()
            => Assert.That(ModUtils.CheckCompatibleSet(new Mod[] { new OsuModRewindOnMiss(), new OsuModRewindOnNotSS() }), Is.False);

        [Test]
        public void TestNotSSRewindsThenResumes()
        {
            bool sawPass = false, sawRewind = false;

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnNotSS(),
                Autoplay = false,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new HitCircle { StartTime = 3000, Position = new Vector2(256, 192) },
                    },
                },
                PassCondition = () =>
                {
                    double t = Player.GameplayClockContainer.CurrentTime;

                    if (t > 3000)
                        sawPass = true;
                    if (sawPass && t < 2600)
                        sawRewind = true;

                    return sawRewind && t > 2800 && !Player.GameplayState.HasFailed;
                },
            });
        }

        [Test]
        public void TestRewoundMissLeavesNoMissMarkBehind()
        {
            bool sawMark = false, rewound = false;
            TestPlayer? watched = null;

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = false,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new HitCircle { StartTime = 3000, Position = new Vector2(256, 192) },
                    },
                },
                PassCondition = () =>
                {
                    // Pop-ups are off in play; turn them on to check an undone miss's mark is cleared.
                    Player.DrawableRuleset.Playfield.DisplayJudgements.Value = true;

                    double t = Player.GameplayClockContainer.CurrentTime;
                    int marks = Player.ChildrenOfType<DrawableOsuJudgement>().Count(j => j.JudgedHitObject != null);

                    // The mark is only there for a few frames, and this isn't checked in every one.
                    if (watched != Player)
                    {
                        var player = watched = Player;
                        player.OnUpdate += _ => sawMark |= player.GameplayClockContainer.CurrentTime > 3000
                                                          && player.ChildrenOfType<DrawableOsuJudgement>().Any(j => j.JudgedHitObject != null);
                    }

                    if (sawMark && t < 2600)
                        rewound = true;

                    // Before the circle comes around again, its miss has been undone, so nothing can still be waiting to show it.
                    return rewound && t < 2900 && marks == 0;
                },
            });
        }

        [Test]
        public void TestEscStillPausesInARewindLoop()
        {
            bool sawMiss = false, rewinding = false;
            Stopwatch? sinceResume = null;

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = false, // no input -> misses the circle every time, so it rewinds forever
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new HitCircle { StartTime = 3000, Position = new Vector2(256, 192) },
                    },
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            AddUntilStep("missed, and rewinding", () =>
            {
                double t = Player.GameplayClockContainer.CurrentTime;

                if (t > 3000)
                    sawMiss = true;
                if (sawMiss && t < 2900)
                    rewinding = true;

                return rewinding;
            });
            double pausedAt = 0;

            AddAssert("can pause during the rewind", () =>
            {
                pausedAt = Player.GameplayClockContainer.CurrentTime;
                return Player.Pause();
            });
            AddStep("resume", () =>
            {
                Player.GameplayClockContainer.Start();
                sinceResume = Stopwatch.StartNew();
            });
            AddUntilStep("a real second has passed", () => sinceResume!.ElapsedMilliseconds > 1200);
            // Rewinds keep song time from getting a second past the first pause, which is what used to block Esc.
            AddAssert("song time still within a second of the first pause", () => Player.GameplayClockContainer.CurrentTime < pausedAt + 1000);
            AddAssert("can pause again", () => Player.Pause());
        }

        [Test]
        public void TestHitAfterResumingFromAPauseInARewind()
        {
            bool sawMiss = false, rewinding = false;

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = false,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new HitCircle { StartTime = 3000, Position = new Vector2(256, 192) },
                    },
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            AddUntilStep("missed, and rewinding", () =>
            {
                double t = Player.GameplayClockContainer.CurrentTime;

                if (t > 3000)
                    sawMiss = true;
                if (sawMiss && t < 2900)
                    rewinding = true;

                return rewinding;
            });

            // The orange circle only appears when the cursor is over the playfield.
            AddStep("cursor over the playfield", () => InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(new Vector2(100, 100))));
            AddStep("pause", () => Player.Pause());
            AddStep("resume", () => Player.Resume());
            AddUntilStep("orange circle shown", () => Player.ChildrenOfType<OsuResumeOverlay>().Single().State.Value == Visibility.Visible);
            AddStep("point at the orange circle", () =>
                InputManager.MoveMouseTo(Player.ChildrenOfType<OsuResumeOverlay.OsuClickToResumeCursor>().Single().ScreenSpaceDrawQuad.Centre + new Vector2(1)));
            AddStep("click it", () =>
            {
                InputManager.PressKey(Key.Z);
                InputManager.ReleaseKey(Key.Z);
            });
            AddUntilStep("playing again", () => !Player.GameplayClockContainer.IsPaused.Value);
            AddAssert("game isn't waiting to ignore a press", () =>
                !Player.ChildrenOfType<OsuResumeOverlay.OsuResumeOverlayInputBlocker>().Single().BlockNextPress);

            AddStep("aim at the circle", () => InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(new Vector2(256, 192))));

            // Test steps only run every so often, too coarse to hit a circle on time, so check every frame instead.
            ScheduledDelegate? hitter = null;
            bool pressed = false;

            AddStep("hit it when it's due", () => hitter = Scheduler.AddDelayed(() =>
            {
                // A failed step leaves this running into the next test, after its player has gone.
                if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                    return;

                double t = Player.GameplayClockContainer.CurrentTime;

                if (pressed || !Player.GameplayClockContainer.IsRunning || t < 2990 || t > 3040)
                    return;

                pressed = true;
                InputManager.PressKey(Key.Z);
                InputManager.ReleaseKey(Key.Z);
            }, 0, true));

            AddUntilStep("pressed", () => pressed);
            AddUntilStep("the hit counted", () => Player.ScoreProcessor.HitEvents.Any(e => e.Result.IsHit()));
            AddStep("stop", () => hitter?.Cancel());
        }

        /// <summary>
        /// A spinner kept its spins through a rewind: it showed and scored the same count straight away, and spinning
        /// it again didn't count until time passed where it was last spun.
        /// </summary>
        [Test]
        public void TestSpinnerStartsAgainAfterARewind()
        {
            OsuSpinnerJudgementResult? spinnerResult = null;
            ScheduledDelegate? spinning = null;
            float angle = 0;
            bool stopped = false;

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = false,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        // Only spun twice at first, so missed.
                        new Spinner { StartTime = 1000, EndTime = 4000, Position = new Vector2(256, 192) },
                        new HitCircle { StartTime = 6000, Position = new Vector2(450, 300) },
                    },
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            AddStep("hold a button and keep circling", () =>
            {
                InputManager.PressKey(Key.Z);
                spinning = Scheduler.AddDelayed(() =>
                {
                    // A failed step leaves this running into the next test, after its player has gone.
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    spinnerResult ??= Player.DrawableRuleset.Playfield.AllHitObjects.OfType<DrawableSpinner>().FirstOrDefault()?.Result;
                    stopped |= spinnerResult?.TotalRotation >= 720;

                    if (stopped && Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds == 0)
                        return;

                    angle += 0.5f;
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(new Vector2(256 + 80 * MathF.Cos(angle), 192 + 80 * MathF.Sin(angle))));
                }, 0, true);
            });

            AddUntilStep("spun twice", () => stopped);

            AddUntilStep("rewound to the spinner, with its spins gone", () =>
                Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds > 0
                && Player.GameplayClockContainer.CurrentTime <= 1000
                && spinnerResult!.TotalRotation == 0);

            AddUntilStep("spinning again counts", () => spinnerResult!.TotalRotation >= 720);

            AddStep("stop", () =>
            {
                spinning?.Cancel();
                InputManager.ReleaseKey(Key.Z);
            });
        }

        /// <summary>
        /// "make so rewinds cant go before a spinner" (2026-12-24): a note missed after one is played again without it.
        /// </summary>
        [Test]
        public void TestASpinnerThatsDoneStaysDone()
        {
            ScheduledDelegate? spinning = null;
            float angle = 0;
            var again = new List<string>();

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = false,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new HitCircle { StartTime = 500, Position = new Vector2(256, 192) },
                        new Spinner { StartTime = 1000, EndTime = 4000, Position = new Vector2(256, 192) },
                        // Never pressed, so missed.
                        new HitCircle { StartTime = 4300, Position = new Vector2(450, 300) },
                    },
                },
                PassCondition = () => true,
            });

            AddStep("spin it", () => spinning = Scheduler.AddDelayed(() =>
            {
                if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                    return;

                double time = Player.GameplayClockContainer.CurrentTime;
                int rewinds = Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds;

                if (time < 700 && rewinds == 0)
                {
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(new Vector2(256, 192)));

                    if (time >= 500)
                        InputManager.PressKey(Key.Z);
                }
                else if (time < 4100)
                {
                    angle += 0.5f;
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(new Vector2(256 + 80 * MathF.Cos(angle), 192 + 80 * MathF.Sin(angle))));
                }

                if (rewinds > 0 && Player.ScoreProcessor.HitEvents.All(e => e.HitObject is not Spinner))
                    again.Add($"the spinner at {time:N0}");

                if (rewinds > 0 && Player.DrawableRuleset.Playfield.AllHitObjects.OfType<DrawableSpinner>().Any())
                    again.Add($"on the screen at {time:N0}");
            }, 0, true));

            AddUntilStep("rewound a few times", () => Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds, () => Is.GreaterThanOrEqualTo(3));

            AddStep("stop", () =>
            {
                spinning?.Cancel();
                InputManager.ReleaseKey(Key.Z);
            });

            AddAssert("only ever spun once", () => again.Distinct().Take(5), () => Is.Empty);
        }

        [Test]
        public void TestMissRewindsThenResumes()
        {
            bool sawMiss = false, sawRewind = false;

            CreateModTest(new ModTestData
            {
                Mod = new OsuModRewindOnMiss(),
                Autoplay = false, // no input at all -> the circle is missed
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new HitCircle { StartTime = 3000, Position = new Vector2(256, 192) },
                    },
                },
                PassCondition = () =>
                {
                    double t = Player.GameplayClockContainer.CurrentTime;

                    if (!sawMiss && t > 3000)
                        sawMiss = true;

                    // missed at 3000 -> rewinds to a bit before the circle
                    if (sawMiss && t < 2600)
                        sawRewind = true;

                    // then the music has to start moving forwards again, without failing
                    return sawRewind && t > 2800 && !Player.GameplayState.HasFailed;
                },
            });
        }
    }
}
