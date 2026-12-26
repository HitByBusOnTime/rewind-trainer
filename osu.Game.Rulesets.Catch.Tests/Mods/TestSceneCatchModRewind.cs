// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Threading;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Tests.Visual;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.Objects.Drawables;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Catch.UI;
using osuTK.Input;

namespace osu.Game.Rulesets.Catch.Tests.Mods
{
    public partial class TestSceneCatchModRewind : ModTestScene
    {
        protected override Ruleset CreatePlayerRuleset() => new CatchRuleset();

        private static JudgementResult resultOf(HitObject hitObject, HitResult type)
            => new JudgementResult(hitObject, hitObject.CreateJudgement()) { Type = type };

        private bool sawMiss, rewound;

        private void createRewindTest(Mod mod, HitObject missed, bool checkMarks)
        {
            sawMiss = rewound = false;
            bool sawMark = false;

            CreateModTest(new ModTestData
            {
                Mod = mod,
                Autoplay = false, // no input, so the object is missed and rewound over and over
                CreateBeatmap = () => new Beatmap { HitObjects = new List<HitObject> { missed } },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            AddUntilStep("missed", () =>
            {
                if (checkMarks && Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableJudgement>().Any(j => j.JudgedHitObject != null))
                    sawMark = true;

                // Fruit is judged right when it gets there, so the rewind starts before a step may see the time past it.
                return sawMiss = Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds > 0;
            });
            AddUntilStep("rewound to before it", () =>
            {
                // The miss's mark is made just after the miss, so look for it here too.
                if (checkMarks && Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableJudgement>().Any(j => j.JudgedHitObject != null))
                    sawMark = true;

                return rewound = sawMiss && Player.GameplayClockContainer.CurrentTime < 2600;
            });
            AddUntilStep("plays on again", () => Player.GameplayClockContainer.IsRunning && Player.GameplayClockContainer.CurrentTime < 3000);
            AddAssert("didn't fail", () => !Player.GameplayState.HasFailed);

            if (checkMarks)
            {
                AddAssert("the miss showed a mark", () => sawMark);
                // The undone miss's mark mustn't still be waiting to show when the object comes round again.
                AddAssert("no old mark waiting to show", () => !Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableJudgement>().Any(j =>
                    j.JudgedHitObject != null && j.LifetimeStart > Player.GameplayClockContainer.CurrentTime && j.LifetimeEnd > j.LifetimeStart));
            }
        }

        [Test]
        public void TestTriggers()
        {
            var onMiss = new CatchModRewindOnMiss();
            var onNotSS = new CatchModRewindOnNotSS();

            Assert.That(onMiss.ShouldRewind(resultOf(new Fruit(), HitResult.Miss)), Is.True, "fruit");
            Assert.That(onMiss.ShouldRewind(resultOf(new Droplet(), HitResult.LargeTickMiss)), Is.True, "droplet");
            Assert.That(onMiss.ShouldRewind(resultOf(new Fruit(), HitResult.Great)), Is.False, "caught fruit");

            // Tiny droplets only cost accuracy in catch.
            Assert.That(onMiss.ShouldRewind(resultOf(new TinyDroplet(), HitResult.SmallTickMiss)), Is.False, "tiny droplet, on miss");
            Assert.That(onNotSS.ShouldRewind(resultOf(new TinyDroplet(), HitResult.SmallTickMiss)), Is.True, "tiny droplet, not SS");

            // Bananas are a bonus.
            Assert.That(onMiss.ShouldRewind(resultOf(new Banana(), HitResult.IgnoreMiss)), Is.False, "banana, on miss");
            Assert.That(onNotSS.ShouldRewind(resultOf(new Banana(), HitResult.IgnoreMiss)), Is.False, "banana, not SS");
        }

        [Test]
        public void TestMoveKeyHeldThroughARewindStillMoves()
        {
            float startX = 0;

            createRewindTest(new CatchModRewindOnMiss(), new Fruit { StartTime = 3000, X = 0 }, false);

            AddUntilStep("paused after a rewind", () => !Player.GameplayClockContainer.IsRunning && Player.GameplayClockContainer.CurrentTime < 2600);
            AddStep("press and hold left", () =>
            {
                startX = Player.ChildrenOfType<Catcher>().First().X;
                InputManager.PressKey(Key.Left);
            });
            AddUntilStep("the catcher moves left", () => Player.ChildrenOfType<Catcher>().First().X < startX - 20);
            AddStep("let go", () => InputManager.ReleaseKey(Key.Left));
        }

        [Test]
        public void TestCatcherGoesBackToWhereItWas()
        {
            bool moved = false, pastMiss = false;
            ScheduledDelegate? player = null;

            CreateModTest(new ModTestData
            {
                Mod = new CatchModRewindOnMiss(),
                Autoplay = false,
                // Fruit right where the catcher starts, then one far to the left. The rewind for that one lands at 2.5 s.
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new Fruit { StartTime = 1000, X = CatchPlayfield.CENTER_X },
                        new Fruit { StartTime = 1600, X = CatchPlayfield.CENTER_X },
                        new Fruit { StartTime = 2200, X = CatchPlayfield.CENTER_X },
                        new Fruit { StartTime = 3000, X = 0 },
                    },
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            // After where the rewind will land, the catcher goes to the far right, so the fruit on the left is missed.
            AddStep("play", () => player = Scheduler.AddDelayed(() =>
            {
                if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                    return;

                double t = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                if (!moved && Player.GameplayClockContainer.IsRunning && t > 2700)
                {
                    moved = true;
                    Player.ChildrenOfType<CatcherArea>().First().SetCatcherPosition(CatchPlayfield.WIDTH);
                }

                if (t > 3000)
                    pastMiss = true;
            }, 0, true));

            AddUntilStep("moved away", () => moved);
            AddUntilStep("missed and rewound", () => pastMiss && Player.DrawableRuleset.FrameStableClock.CurrentTime < 2600);
            AddUntilStep("the catcher is back where it was then", () => Math.Abs(Player.ChildrenOfType<Catcher>().First().X - CatchPlayfield.CENTER_X) < 5);
            AddStep("stop", () => player?.Cancel());
        }

        // Far to the side, away from where the catcher starts.
        [Test]
        public void TestMissRewindsThenResumes() => createRewindTest(new CatchModRewindOnMiss(), new Fruit { StartTime = 3000, X = 0 }, false);

        [Test]
        public void TestNotSSRewindsThenResumes() => createRewindTest(new CatchModRewindOnNotSS(), new Fruit { StartTime = 3000, X = 0 }, false);

        /// <summary>
        /// A part of a Practice map can be played with Hidden (<see cref="HiddenParts"/>, 2026-12-26: "make it so some parts in the practice maps use the hidden mod when necesary").
        /// </summary>
        [Test]
        public void TestOnePartIsHidden()
        {
            double[] times = Enumerable.Range(0, 6).Select(i => 2000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 6000 + i * 300d)).ToArray();
            var seen = new SortedDictionary<double, bool>();
            ScheduledDelegate? watcher = null;

            CreateModTest(new ModTestData
            {
                Mod = new CatchModRewindOnMiss(),
                Autoplay = true,
                CreateBeatmap = () => new Beatmap
                {
                    PracticeParts = new[] { new PracticePart("one", 12000, 13500, 2000, new BeatmapDifficulty(), Hidden: true), new PracticePart("two", 56000, 57500, 6000, new BeatmapDifficulty()) },
                    HitObjects = times.Select(t => (HitObject)new Fruit { StartTime = t, X = 256 }).ToList(),
                },
                PassCondition = () => true,
            });

            AddStep("watch what can be seen", () =>
            {
                var watched = Player;
                seen.Clear();
                watcher = Scheduler.AddDelayed(() =>
                {
                    if (Player != watched || !watched.IsLoaded)
                        return;

                    double now = watched.DrawableRuleset.FrameStableClock.CurrentTime;

                    foreach (var note in watched.DrawableRuleset.Playfield.AllHitObjects.OfType<DrawableFruit>().Where(d => !d.Judged && now >= d.HitObject.StartTime - 200 && now <= d.HitObject.StartTime - 30))
                        seen[note.HitObject.StartTime] = note.Alpha > 0.5f;
                }, 0, true);
            });

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop watching", () => watcher?.Cancel());
            AddAssert("its first note is shown", () => seen.First(), () => Is.EqualTo(new KeyValuePair<double, bool>(2000, true)));
            AddAssert("the others are hidden", () => seen.Where(n => n.Key is > 2000 and < 5000).Select(n => n.Value).ToList(), () => Has.Count.GreaterThanOrEqualTo(4).And.All.False);
            AddAssert("what was caught is still on the plate", () => ((CatchPlayfield)Player.DrawableRuleset.Playfield).Catcher.CatchFruitOnPlate);
            AddAssert("the next part is shown", () => seen.Where(n => n.Key > 5000).Select(n => n.Value).ToList(), () => Has.Count.GreaterThanOrEqualTo(4).And.All.True);
        }
    }
}
