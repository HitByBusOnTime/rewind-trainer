// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Framework.Input.Bindings;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osu.Game.Tests.Visual;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects.Drawables;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.Taiko.UI;
using osu.Game.Rulesets.UI;
using osuTK.Input;

namespace osu.Game.Rulesets.Taiko.Tests.Mods
{
    public partial class TestSceneTaikoModRewind : TaikoModTestScene
    {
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
                // Pop-ups are off in play; turn them on to check an undone miss's mark is cleared.
                if (checkMarks)
                    ((TaikoPlayfield)Player.DrawableRuleset.Playfield).ShowJudgements = true;

                if (checkMarks && Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableJudgement>().Any(j => j.JudgedHitObject != null))
                    sawMark = true;

                return sawMiss = Player.GameplayClockContainer.CurrentTime > 3000;
            });
            AddUntilStep("rewound to before it", () =>
            {
                // The miss's mark is made just after the miss, so look for it here too.
                if (checkMarks && Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableJudgement>().Any(j => j.JudgedHitObject != null))
                    sawMark = true;

                return rewound = sawMiss && Player.GameplayClockContainer.CurrentTime < 2750;
            });
            AddUntilStep("plays on again", () => Player.GameplayClockContainer.CurrentTime > 2800 && Player.GameplayClockContainer.CurrentTime < 3000);
            AddAssert("didn't fail", () => !Player.GameplayState.HasFailed);

            if (checkMarks)
            {
                AddAssert("the miss showed a mark", () => sawMark);
                // The undone miss's mark mustn't still be waiting to show when the object comes round again.
                AddAssert("no old mark waiting to show", () => !Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableJudgement>().Any(j =>
                    j.JudgedHitObject != null && j.LifetimeStart > Player.GameplayClockContainer.CurrentTime && j.LifetimeEnd > j.LifetimeStart));
            }
        }

        [TestCase(HitResult.Great, false, false)]
        [TestCase(HitResult.Ok, false, true)]
        [TestCase(HitResult.Miss, true, true)]
        public void TestNoteTriggers(HitResult type, bool onMiss, bool onNotSS)
        {
            Assert.That(new TaikoModRewindOnMiss().ShouldRewind(resultOf(new Hit(), type)), Is.EqualTo(onMiss));
            Assert.That(new TaikoModRewindOnNotSS().ShouldRewind(resultOf(new Hit(), type)), Is.EqualTo(onNotSS));
        }

        [Test]
        public void TestBonusesNeverTrigger()
        {
            // Drumroll ticks and swells are bonus in taiko, so missing them costs nothing.
            foreach (var hitObject in new HitObject[] { new DrumRollTick(new DrumRoll()), new Swell() })
            {
                Assert.That(new TaikoModRewindOnMiss().ShouldRewind(resultOf(hitObject, HitResult.IgnoreMiss)), Is.False, hitObject.GetType().Name);
                Assert.That(new TaikoModRewindOnNotSS().ShouldRewind(resultOf(hitObject, HitResult.IgnoreMiss)), Is.False, hitObject.GetType().Name);
            }
        }

        private static DrumRoll drumRoll()
        {
            var roll = new DrumRoll { StartTime = 3000, Duration = 1000 };
            roll.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());
            return roll;
        }

        /// <summary>
        /// Plays one pass of a drumroll's ticks, hitting the first <paramref name="hits"/> of them, and returns whether it rewound.
        /// </summary>
        private static bool playDrumRoll(TaikoModRewind mod, DrumRoll roll, int hits)
        {
            var ticks = roll.NestedHitObjects.OfType<DrumRollTick>().ToList();
            bool rewound = false;

            for (int i = 0; i < ticks.Count; i++)
                rewound |= mod.ShouldRewind(resultOf(ticks[i], i < hits ? HitResult.SmallBonus : HitResult.IgnoreMiss));

            return rewound;
        }

        [Test]
        public void TestSkippedDrumRollRewinds()
        {
            var roll = drumRoll();
            int ticks = roll.NestedHitObjects.OfType<DrumRollTick>().Count();
            Assert.That(ticks, Is.GreaterThan(3));

            Assert.That(playDrumRoll(new TaikoModRewindOnMiss(), roll, 0), Is.True, "none hit, on miss");
            Assert.That(playDrumRoll(new TaikoModRewindOnNotSS(), roll, 0), Is.True, "none hit, not SS");
            Assert.That(playDrumRoll(new TaikoModRewindOnMiss(), roll, ticks / 2 - 1), Is.True, "under half hit");
            Assert.That(playDrumRoll(new TaikoModRewindOnMiss(), roll, (ticks + 1) / 2), Is.False, "half hit");
            Assert.That(playDrumRoll(new TaikoModRewindOnMiss(), roll, ticks), Is.False, "all hit");
        }

        [Test]
        public void TestDrumRollSettingOffNeverRewinds()
            => Assert.That(playDrumRoll(new TaikoModRewindOnMiss { DrumRollTicksToHit = { Value = 0 } }, drumRoll(), 0), Is.False);

        [Test]
        public void TestRetriedDrumRollIsJudgedAfresh()
        {
            var mod = new TaikoModRewindOnMiss();
            var roll = drumRoll();
            int ticks = roll.NestedHitObjects.OfType<DrumRollTick>().Count();

            Assert.That(playDrumRoll(mod, roll, 0), Is.True, "first try skipped");
            Assert.That(playDrumRoll(mod, roll, ticks), Is.False, "second try all hit");
            Assert.That(playDrumRoll(mod, roll, 0), Is.True, "third try skipped again");
        }

        [Test]
        public void TestSkippedDrumRollRewindsInPlay() => createRewindTest(new TaikoModRewindOnMiss(), drumRoll(), false);

        /// <summary>
        /// Hitting the drum when there's nothing there counts as a miss, but not when it's for a note, a drumroll or a swell.
        /// </summary>
        [TestCase(2500, TaikoAction.LeftCentre, true)]
        [TestCase(2500, TaikoAction.RightRim, true)]
        // Too early for the note at 3000 to be missed by it.
        [TestCase(2700, TaikoAction.LeftCentre, true)]
        // The other key on a note, a bit late. The other colour isn't for that note.
        [TestCase(2030, TaikoAction.RightCentre, false)]
        [TestCase(2030, TaikoAction.RightRim, true)]
        // In the drumroll and just after it, and the same for the swell.
        [TestCase(4130, TaikoAction.LeftCentre, false)]
        [TestCase(4650, TaikoAction.LeftRim, false)]
        [TestCase(6200, TaikoAction.LeftCentre, false)]
        [TestCase(6700, TaikoAction.LeftCentre, false)]
        [TestCase(7500, TaikoAction.LeftCentre, true)]
        // Before the first note.
        [TestCase(1000, TaikoAction.LeftCentre, false)]
        public void TestStrayPress(double time, TaikoAction action, bool rewinds)
        {
            testStrayPress(time, action, new TaikoModRewindOnMiss(), rewinds);
        }

        [Test]
        public void TestStrayPressSettingOff() => testStrayPress(2500, TaikoAction.LeftCentre, new TaikoModRewindOnMiss { RewindOnStrayPresses = { Value = false } }, false);

        [Test]
        public void TestStrayPressInOverload() => testStrayPress(2500, TaikoAction.LeftCentre, new TaikoModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } }, true);

        /// <summary>
        /// Each part of a map made of parts is like a map of its own: pressing just before it starts doesn't go back into the part before, and there's nothing to press for in between.
        /// </summary>
        [TestCase(6700, false)]
        [TestCase(7250, false)]
        [TestCase(7800, true)]
        public void TestStrayPressBetweenParts(double time, bool rewinds)
        {
            testStrayPress(time, TaikoAction.LeftCentre, new TaikoModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } }, rewinds,
                new PracticePart("one", 12000, 16000, 2000, new BeatmapDifficulty()), new PracticePart("two", 58000, 58000, 8000, new BeatmapDifficulty()));

            if (rewinds)
                AddAssert("not into the part before", () => landedAt, () => Is.GreaterThan(7000));
        }

        private double landedAt;

        private ScheduledDelegate? strayPlayer;

        private void testStrayPress(double time, TaikoAction action, ModRewind rewind, bool rewinds, params PracticePart[] parts)
        {
            double[] noteTimes = { 2000, 3000, 8000 };
            var pressed = new HashSet<double>();
            bool strayPressed = false;
            double rewoundAt = 0, furthest = 0;
            ModRewind mod = null!;

            CreateModTest(new ModTestData
            {
                // Slowed down so the test's per-frame presses land where they should.
                Mods = new Mod[] { rewind, new TaikoModHalfTime { SpeedChange = { Value = 0.5 } } },
                Autoplay = false,
                CreateBeatmap = () => new Beatmap
                {
                    PracticeParts = parts.ToList(),
                    HitObjects = noteTimes.Select(t => (HitObject)new Hit { StartTime = t })
                                          .Concat(new HitObject[] { new DrumRoll { StartTime = 4000, Duration = 500 }, new Swell { StartTime = 6000, Duration = 500, RequiredHits = 2 } })
                                          .OrderBy(o => o.StartTime).ToList(),
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            AddStep("play", () =>
            {
                // Still playing if an earlier test failed.
                strayPlayer?.Cancel();
                landedAt = double.PositiveInfinity;
                mod = Player.GameplayState.Mods.OfType<ModRewind>().Single();

                strayPlayer = Scheduler.AddDelayed(() =>
                {
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    double t = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                    if (mod.Rewinds > 0 && rewoundAt == 0)
                        rewoundAt = furthest;

                    if (mod.Rewinds > 0)
                        landedAt = Math.Min(landedAt, t);

                    if (!Player.GameplayClockContainer.IsRunning || mod.Rewinds > 0)
                        return;

                    furthest = Math.Max(furthest, t);

                    foreach (double note in noteTimes)
                    {
                        if (t >= note - 8 && t < note + 60 && pressed.Add(note))
                            press(TaikoAction.LeftCentre);
                    }

                    // The drumroll's ticks, and the two hits of the swell.
                    if (t >= 4000 && t < 4520 && pressed.Add(Math.Floor(t / 25) * 25))
                        press(TaikoAction.LeftCentre);
                    if (t >= 6020 && pressed.Add(6020))
                        press(TaikoAction.LeftCentre);
                    if (t >= 6060 && pressed.Add(6060))
                        press(TaikoAction.LeftRim);

                    if (!strayPressed && t >= time && t < time + 100)
                    {
                        strayPressed = true;
                        press(action);
                    }
                }, 0, true);
            });

            foreach (double milestone in new double[] { 2500, 4000, 5500, 7000 })
                AddUntilStep($"past {milestone}", () => mod.Rewinds > 0 || furthest > milestone);

            AddUntilStep("to the end, or rewound", () => mod.Rewinds > 0 || furthest > 8100);
            AddAssert("pressed it", () => strayPressed);

            if (rewinds)
            {
                AddAssert("rewound for it", () => rewoundAt, () => Is.InRange(time, time + 100));
                AddUntilStep("went back", () => landedAt, () => Is.LessThan(time));
                // Once landed, before playing on (which would reach those moments again and hide the fault).
                AddUntilStep("the drum isn't left lit from the press", () =>
                {
                    double now = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                    if (Player.GameplayClockContainer.IsRunning || now >= time)
                        return $"played on at {now:N0} with it lit";

                    return string.Join(", ", Player.DrawableRuleset.Playfield.ChildrenOfType<Drawable>().Where(d => d is IKeyBindingHandler<TaikoAction> && d is not DrawableHitObject && d is not Playfield)
                                                   .SelectMany(d => d.ChildrenOfType<Drawable>().Prepend(d))
                                                   .SelectMany(d => d.Transforms.Where(t => t.StartTime > now + 1).Select(t => $"{d.GetType().Name}.{t.TargetMember} at {t.StartTime:N0}")));
                }, () => Is.Empty);
                AddWaitStep("all the way", 5);
            }
            else
                AddAssert("played on", () => mod.Rewinds, () => Is.Zero);

            AddStep("stop", () => strayPlayer?.Cancel());

            void press(TaikoAction a)
            {
                var key = (Key)new TaikoRuleset().GetDefaultKeyBindings().First(b => b.GetAction<TaikoAction>() == a).KeyCombination.Keys.First();
                InputManager.PressKey(key);
                InputManager.ReleaseKey(key);
            }
        }

        [Test]
        public void TestMissRightAfterLandingStillRewinds()
        {
            // A stream long and dense enough that the rewind has to land in it.
            const double skipped = 10000;
            var noteTimes = new List<double>();
            for (double t = 1000; t <= 12000; t += 150)
                noteTimes.Add(t);

            Key key = Key.Unknown;
            var pressed = new HashSet<double>();
            bool rewoundOnce = false, resumed = false, done = false;
            double highest = double.NegativeInfinity, landing = double.MaxValue, furthest = double.NegativeInfinity;
            ScheduledDelegate? player = null;

            CreateModTest(new ModTestData
            {
                // Slowed down so the test's per-frame presses land on every note: frames in a test can be far apart in song time.
                Mods = new Mod[] { new TaikoModRewindOnMiss(), new TaikoModHalfTime { SpeedChange = { Value = 0.5 } } },
                Autoplay = false,
                CreateBeatmap = () => new Beatmap { HitObjects = noteTimes.Select(t => (HitObject)new Hit { StartTime = t }).ToList() },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            AddStep("find the key for a centre hit", () => key = (Key)new TaikoRuleset().GetDefaultKeyBindings()
                                                                                       .First(b => b.GetAction<TaikoAction>() == TaikoAction.LeftCentre)
                                                                                       .KeyCombination.Keys.First());

            // Hits every note on time apart from one, then after the rewind presses nothing, and measures how far play gets before rewinding again.
            AddStep("play", () => player = Scheduler.AddDelayed(() =>
            {
                if (Player?.GameplayClockContainer == null || !Player.IsLoaded || done)
                    return;

                double t = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                if (!rewoundOnce)
                {
                    // A rewind steps back a little each frame, so compare with the furthest point rather than the last frame.
                    highest = Math.Max(highest, t);

                    if (t < highest - 50)
                        rewoundOnce = true;
                    else if (Player.GameplayClockContainer.IsRunning)
                    {
                        foreach (double note in noteTimes)
                        {
                            if (note != skipped && !pressed.Contains(note) && t >= note - 8 && t < note + 70)
                            {
                                pressed.Add(note);
                                InputManager.PressKey(key);
                                InputManager.ReleaseKey(key);
                            }
                        }
                    }
                }
                else if (!resumed)
                {
                    // Still rewinding or in the get-ready pause.
                    landing = Math.Min(landing, t);

                    if (Player.GameplayClockContainer.IsRunning)
                    {
                        resumed = true;
                        furthest = t;
                    }
                }
                else
                {
                    furthest = Math.Max(furthest, t);

                    // The clock is held the moment the next rewind starts.
                    if (!Player.GameplayClockContainer.IsRunning || t < furthest - 50)
                        done = true;
                }

            }, 0, true));

            // Each step may only wait so long, and at half speed the skipped note is a while away.
            foreach (double milestone in new double[] { 1500, 3000, 4500, 6000, 7500, 9000 })
                AddUntilStep($"past {milestone}", () => rewoundOnce || Player.DrawableRuleset.FrameStableClock.CurrentTime > milestone);
            AddUntilStep("rewound for the skipped note", () => rewoundOnce);
            AddUntilStep("rewound again", () => done);
            AddAssert("missing the first note after landing rewinds again", () =>
            {
                TestContext.Progress.WriteLine($"AGAIN landed {landing:N0}, got to {furthest:N0} before rewinding again, pressed {pressed.Count} notes, last press {(pressed.Count > 0 ? pressed.Max() : 0):N0}");
                // Four notes before the skipped one.
                return furthest > 9400 && furthest < 9600;
            });
            AddStep("stop", () => player?.Cancel());
        }

        [Test]
        public void TestMissRewindsThenResumes() => createRewindTest(new TaikoModRewindOnMiss(), new Hit { StartTime = 3000 }, true);

        [Test]
        public void TestNotSSRewindsThenResumes() => createRewindTest(new TaikoModRewindOnNotSS(), new Hit { StartTime = 3000 }, false);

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
                Mod = new TaikoModRewindOnMiss(),
                Autoplay = true,
                CreateBeatmap = () => new Beatmap
                {
                    PracticeParts = new[] { new PracticePart("one", 12000, 13500, 2000, new BeatmapDifficulty(), Hidden: true), new PracticePart("two", 56000, 57500, 6000, new BeatmapDifficulty()) },
                    HitObjects = times.Select(t => (HitObject)new Hit { StartTime = t, Type = HitType.Centre }).ToList(),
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

                    foreach (var note in watched.DrawableRuleset.Playfield.AllHitObjects.OfType<DrawableHit>().Where(d => !d.Judged && now >= d.HitObject.StartTime - 200 && now <= d.HitObject.StartTime - 30))
                        seen[note.HitObject.StartTime] = note.Alpha > 0.5f;
                }, 0, true);
            });

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop watching", () => watcher?.Cancel());
            AddAssert("its first note is shown", () => seen.First(), () => Is.EqualTo(new KeyValuePair<double, bool>(2000, true)));
            AddAssert("the others are hidden", () => seen.Where(n => n.Key is > 2000 and < 5000).Select(n => n.Value).ToList(), () => Has.Count.GreaterThanOrEqualTo(4).And.All.False);
            AddAssert("the next part is shown", () => seen.Where(n => n.Key > 5000).Select(n => n.Value).ToList(), () => Has.Count.GreaterThanOrEqualTo(4).And.All.True);
        }
    }
}
