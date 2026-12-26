// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.Events;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.Objects.Drawables;
using osu.Game.Rulesets.Mania.Skinning.Legacy;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play;
using osu.Game.Skinning;
using osu.Game.Tests.Visual;
using osuTK.Input;

namespace osu.Game.Rulesets.Mania.Tests.Mods
{
    public partial class TestSceneManiaModRewindOverload : ModTestScene
    {
        protected override Ruleset CreatePlayerRuleset() => new ManiaRuleset();

        private ScheduledDelegate? player;

        [TearDownSteps]
        public void TearDownPlayer() => AddStep("stop playing", () =>
        {
            player?.Cancel();
            RunUpChoice.AlwaysInTests = 4;
            FrameStabilityContainer.StrictClockJumpsInTests = false;
        });

        /// <summary>
        /// The test before this one may still be writing its last line.
        /// </summary>
        private bool forgetPlays()
        {
            try
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        /// <summary>
        /// A long note that was held isn't held again for what comes after it, and a spot where its start was missed doesn't go on until its end.
        /// </summary>
        [Test]
        public void TestLongNotesArentHeldOverAndOver()
        {
            const double hold_start = 2500;
            const double hold_end = 5500;

            ManiaHitObject[] notes = new[] { 1000d, 1300, 1600, 1900, 2200, 5800, 6100, 6400, 6700 }
                                     .Select((t, i) => (ManiaHitObject)new Note { StartTime = t, Column = 1 + i % 2 })
                                     .Append(new HoldNote { StartTime = hold_start, Duration = hold_end - hold_start, Column = 0 }).ToArray();

            double[] lastPress = null!;
            var heldUntil = new Dictionary<int, double>();
            double leaveAlone = hold_start;
            double furthest = 0;
            var landings = new List<(double from, double to)>();
            Key[] keys = null!;
            ModRewind mod = null!;

            AddUntilStep("never played before", forgetPlays);

            CreateModTest(new ModTestData
            {
                Mod = new ManiaModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 }, CleanPasses = { Value = 1 } },
                Autoplay = false,
                CreateBeatmap = () =>
                {
                    var beatmap = new ManiaBeatmap(new StageDefinition(4));
                    beatmap.HitObjects.AddRange(notes);
                    // For bar lines, which are never judged.
                    beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 300 });
                    return beatmap;
                },
                PassCondition = () => true,
            });

            AddStep("play, missing the start of the long note", () =>
            {
                mod = Player.GameplayState.Mods.OfType<ModRewind>().Single();
                notes = Player.GameplayState.Beatmap.HitObjects.Cast<ManiaHitObject>().ToArray();
                int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                lastPress = Enumerable.Repeat(double.NegativeInfinity, columns).ToArray();

                var bindings = new ManiaRuleset().GetDefaultKeyBindings(columns).ToArray();
                keys = Enumerable.Range(0, columns).Select(i => (Key)bindings.First(b => b.GetAction<ManiaAction>() == ManiaAction.Key1 + i).KeyCombination.Keys.First()).ToArray();

                player = Scheduler.AddDelayed(() =>
                {
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    double t = Player.GameplayClockContainer.CurrentTime;

                    foreach (var (column, end) in heldUntil.ToArray())
                    {
                        if (t < end && t > lastPress[column] - 100)
                            continue;

                        heldUntil.Remove(column);
                        InputManager.ReleaseKey(keys[column]);
                    }

                    if (!Player.GameplayClockContainer.IsRunning)
                        return;

                    if (t < furthest - 100)
                    {
                        landings.Add((furthest, t));
                        furthest = t;
                    }

                    furthest = Math.Max(furthest, t);

                    foreach (var note in notes)
                    {
                        int column = note.Column;

                        if (t < lastPress[column] - 100)
                            lastPress[column] = double.NegativeInfinity;

                        if (note.StartTime == leaveAlone || t < note.StartTime - 10 || t > note.StartTime + 125 || lastPress[column] >= note.StartTime - 20 || heldUntil.ContainsKey(column))
                            continue;

                        lastPress[column] = t;
                        heldUntil[column] = note is HoldNote ? note.GetEndTime() + 20 : note.StartTime + 40;
                        InputManager.PressKey(keys[column]);
                    }
                }, 0, true);
            });

            AddUntilStep("stuck at it", () => mod.Rewinds >= 3);
            AddStep("hit it now, but not a note after it", () =>
            {
                landings.Clear();
                leaveAlone = 6100;
            });
            AddUntilStep("held it to the end", () => furthest > hold_end);
            AddAssert("only once", () => landings.Where(l => l.from > hold_start + 200).Select(l => l.from), () => Is.All.LessThan(hold_start + 1000));
            AddUntilStep("missed the one after it", () => landings.Count > 0 && landings[^1].from > hold_end);
            AddAssert("landed inside the long note", () => landings[^1].to, () => Is.InRange(hold_start + 1000, 5900));
            AddStep("hit that too", () => leaveAlone = double.NaN);
            AddUntilStep("all hit", () => Player.ScoreProcessor.HasCompleted.Value || furthest > 6900);
            AddAssert("nothing missed", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss) + Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.ComboBreak), () => Is.Zero);
            AddAssert("and nothing counted twice or left out", () => Player.ScoreProcessor.JudgedHits, () => Is.EqualTo(notes.Sum(n => n is HoldNote ? 4 : 1)));
        }

        [Resolved]
        private SkinManager skins { get; set; } = null!;

        /// <summary>
        /// What was reported: after a rewind into the middle of a long note that was held to its end, its light stayed on in the column, without a note and without a key pressed.
        /// </summary>
        /// <param name="together">Whether the miss comes at the very moment the long note ends, when it's still there.</param>
        [TestCase(false)]
        [TestCase(true)]
        public void TestNoHoldLightIsLeftOn(bool together)
        {
            const double hold_end = 3800;
            const double missed = 4200;

            ManiaHitObject[] notes = null!;
            Key[] keys = null!;
            double[] lastPress = null!;
            var heldUntil = new Dictionary<int, double>();
            ModRewind mod = null!;
            double landed = 0;
            bool litWhileHeld = false;
            var litAfter = new List<double>();

            AddUntilStep("never played before", forgetPlays);
            AddStep("classic skin", () =>
            {
                skins.CurrentSkinInfo.Value = skins.DefaultClassicSkin.SkinInfo;
                RunUpChoice.AlwaysInTests = 4;
            });

            CreateModTest(new ModTestData
            {
                Mod = new ManiaModRewindOverloadOnMiss(),
                Autoplay = false,
                CreateBeatmap = () =>
                {
                    var beatmap = new ManiaBeatmap(new StageDefinition(4));
                    beatmap.HitObjects.Add(new HoldNote { StartTime = 1500, Duration = hold_end - 1500, Column = 0 });
                    beatmap.HitObjects.AddRange(new[] { 2400d, 2700, 3000, 3300, 3600, missed, 4500, 4800, 5100 }.Select((t, i) => new Note { StartTime = t, Column = 1 + i % 2 }));
                    beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 300 });
                    return beatmap;
                },
                PassCondition = () => true,
            });

            AddStep("play, missing a note once", () =>
            {
                mod = Player.GameplayState.Mods.OfType<ModRewind>().Single();
                notes = Player.GameplayState.Beatmap.HitObjects.Cast<ManiaHitObject>().ToArray();
                int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                lastPress = Enumerable.Repeat(double.NegativeInfinity, columns).ToArray();

                var bindings = new ManiaRuleset().GetDefaultKeyBindings(columns).ToArray();
                keys = Enumerable.Range(0, columns).Select(i => (Key)bindings.First(b => b.GetAction<ManiaAction>() == ManiaAction.Key1 + i).KeyCombination.Keys.First()).ToArray();

                if (together)
                {
                    Player.DrawableRuleset.NewResult += r =>
                    {
                        if (r.HitObject is HoldNote && mod.Rewinds == 0)
                            Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableNote>().Single(n => n.HitObject?.StartTime == missed).MissForcefully();
                    };
                }

                player = Scheduler.AddDelayed(() =>
                {
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    double t = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                    foreach (var (column, end) in heldUntil.ToArray())
                    {
                        if (t < end && t > lastPress[column] - 100)
                            continue;

                        heldUntil.Remove(column);
                        InputManager.ReleaseKey(keys[column]);
                    }

                    bool lit = Player.DrawableRuleset.Playfield.ChildrenOfType<Column>().Any(c => c.TopLevelContainer.Children.Any(d => d is HitTargetInsetContainer && d.Alpha > 0.01f));

                    if (mod.Rewinds == 0)
                        litWhileHeld |= lit && t > 2000 && t < 3500;

                    if (!Player.GameplayClockContainer.IsRunning)
                        return;

                    if (mod.Rewinds > 0)
                    {
                        if (landed == 0)
                            landed = t;

                        if (lit)
                            litAfter.Add(t);
                    }

                    foreach (var note in notes)
                    {
                        int column = note.Column;

                        if (t < lastPress[column] - 100)
                            lastPress[column] = double.NegativeInfinity;

                        if ((note.StartTime == missed && mod.Rewinds == 0) || t < note.StartTime - 10 || t > note.StartTime + 125 || lastPress[column] >= note.StartTime - 20 || heldUntil.ContainsKey(column))
                            continue;

                        lastPress[column] = t;
                        heldUntil[column] = note is HoldNote ? note.GetEndTime() : note.StartTime + 40;
                        InputManager.PressKey(keys[column]);
                    }
                }, 0, true);
            });

            AddUntilStep("rewound", () => mod.Rewinds, () => Is.GreaterThan(0));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value || Player.DrawableRuleset.FrameStableClock.CurrentTime > 5200);
            AddAssert("the light was on while it was held", () => litWhileHeld);
            AddAssert("landed inside the long note", () => landed, () => Is.InRange(1600, hold_end));
            AddAssert("no light after that", () => litAfter, () => Is.Empty);
            AddStep("back to the default skin", () => skins.CurrentSkinInfo.SetDefault());
        }

        /// <summary>
        /// Going back to a spot after the map is one jump over everything that was played since, also over long notes and into a spot with one.
        /// </summary>
        /// <summary>
        /// Every note is hit, but now and then another key is pressed too.
        /// </summary>
        /// <summary>
        /// After a rewind the music starts a little before the first note. A key pressed then that can't miss anything goes through as usual (its light shows), and isn't a stray press;
        /// one that would miss the first note by being early for it is held back, and the note can still be hit (2026-12-21: "i press J after a rewind and it does nothing for a short period").
        /// </summary>
        [Test]
        public void TestPressesBeforeTheFirstNoteAfterARewind()
        {
            ManiaHitObject[] notes = Enumerable.Range(0, 30).Select(i => (ManiaHitObject)new Note { StartTime = 1000 + i * 300, Column = 0 }).ToArray();
            Key[] keys = null!;
            ModRewind mod = null!;
            PressProbe probe = null!;
            bool resumed = false, freePressed = false, earlyPressed = false;
            double first = double.NaN, lastPress = double.NegativeInfinity, early = double.NaN;
            int rewindsThen = -1, rewindsSeen = 0, rewindsAtFree = -1;
            bool freeRewound = false;

            AddUntilStep("never played before", forgetPlays);

            CreateModTest(new ModTestData
            {
                Mods = new Mod[] { new ManiaModRewindOverloadOnMiss(), new ManiaModHalfTime { SpeedChange = { Value = 0.5 } } },
                Autoplay = false,
                CreateBeatmap = () =>
                {
                    var beatmap = new ManiaBeatmap(new StageDefinition(4));
                    beatmap.HitObjects.AddRange(notes);
                    beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 300 });
                    return beatmap;
                },
                PassCondition = () => true,
            });

            AddStep("play, missing one note until both presses are made", () =>
            {
                mod = Player.GameplayState.Mods.OfType<ModRewind>().Single();
                notes = Player.GameplayState.Beatmap.HitObjects.Cast<ManiaHitObject>().ToArray();
                int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                var bindings = new ManiaRuleset().GetDefaultKeyBindings(columns).ToArray();
                keys = Enumerable.Range(0, columns).Select(i => (Key)bindings.First(b => b.GetAction<ManiaAction>() == ManiaAction.Key1 + i).KeyCombination.Keys.First()).ToArray();

                // Behind the rewind's overlay, in front of the notes: it hears what gets through to them.
                Player.DrawableRuleset.Overlays.Add(probe = new PressProbe { Depth = float.MaxValue });

                player = Scheduler.AddDelayed(() =>
                {
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    double t = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                    if (t < lastPress - 100)
                        lastPress = double.NegativeInfinity;

                    // A stray press would rewind before that note.
                    if (rewindsAtFree >= 0 && mod.Rewinds != rewindsAtFree)
                    {
                        freeRewound = t < first;
                        rewindsAtFree = -1;
                    }

                    if (rewindsAtFree >= 0 && t > first)
                        rewindsAtFree = -1;

                    if (!Player.GameplayClockContainer.IsRunning)
                        return;

                    // The time to press early is a few hundredths of a second, so a slow frame can miss it: then it's tried again after the next rewind.
                    if (mod.Rewinds > rewindsSeen)
                    {
                        rewindsSeen = mod.Rewinds;
                        resumed = false;
                    }

                    if (mod.Rewinds > 0 && !resumed)
                    {
                        resumed = true;
                        first = notes.Where(n => n.StartTime > t).Min(n => n.StartTime);
                    }

                    if (resumed && t < first && !(freePressed && earlyPressed))
                    {
                        var note = notes.First(n => n.StartTime == first);
                        double miss = note.HitWindows.WindowFor(HitResult.Miss), meh = note.HitWindows.WindowFor(HitResult.Meh);

                        // A column with no notes, while nothing is near.
                        if (!freePressed && t < first - miss - 20)
                        {
                            freePressed = true;
                            rewindsAtFree = mod.Rewinds;
                            tap(3);
                        }
                        // The note's column, when pressing it would be an early miss.
                        else if (!earlyPressed && t > first - miss + 2 && t < first - meh - 2)
                        {
                            earlyPressed = true;
                            early = t;
                            tap(0);
                        }

                        if (freePressed && earlyPressed)
                            rewindsThen = mod.Rewinds;

                        if (early == t)
                            return;
                    }

                    foreach (var note in notes)
                    {
                        if (note.StartTime == 4000 && !(freePressed && earlyPressed))
                            continue;

                        if (t >= note.StartTime - 10 && t <= note.StartTime + 60 && lastPress < note.StartTime - 20)
                        {
                            lastPress = t;
                            tap(note.Column);
                        }
                    }

                    void tap(int column)
                    {
                        InputManager.PressKey(keys[column]);
                        InputManager.ReleaseKey(keys[column]);
                    }
                }, 0, true);
            });

            AddUntilStep("pressed both before the first note after the rewind", () => freePressed && earlyPressed);
            AddUntilStep("past that note", () => Player.DrawableRuleset.FrameStableClock.CurrentTime > first + 200);
            AddAssert("the free press went through", () => probe.Pressed.Any(p => p.action == ManiaAction.Key4));
            AddAssert("and was no stray press", () => freeRewound, () => Is.False);
            AddAssert("the early one was held back", () => probe.Pressed.Count(p => p.action == ManiaAction.Key1 && Math.Abs(p.time - early) < 1), () => Is.Zero);
            AddAssert("no rewind for either, and the note was hit", () => mod.Rewinds, () => Is.EqualTo(rewindsThen));
        }

        /// <summary>
        /// A key pressed too early for the first note after a rewind, and still down when the note gets to the line, hits it then. It used to do nothing, and the note was missed (2026-12-22).
        /// Let go of just before the line it counts too.
        /// </summary>
        [TestCase("while going back", false)]
        [TestCase("just too early", false)]
        [TestCase("just too early", true)]
        [TestCase("let go before the line", false)]
        public void TestKeyHeldIntoTheFirstNoteAfterARewind(string when, bool longNotes)
        {
            const double missed = 4200;
            ManiaHitObject[] notes = Enumerable.Range(0, 20).Select(i => longNotes
                ? (ManiaHitObject)new HoldNote { StartTime = 1000 + i * 400, Duration = 200, Column = 0 }
                : new Note { StartTime = 1000 + i * 400, Column = 0 }).ToArray();
            ModRewind mod = null!;
            Key key = Key.Unknown;
            double first = double.NaN, pressedAt = double.NaN, normalPress = double.NegativeInfinity;
            double? hitAt = null;
            int rewindsSeen = 0, rewindsAtPress = -1;
            bool down = false, tried = false, done = false;

            AddUntilStep("never played before", forgetPlays);

            CreateModTest(new ModTestData
            {
                Mods = new Mod[] { new ManiaModRewindOverloadOnMiss(), new ManiaModHalfTime { SpeedChange = { Value = 0.5 } } },
                Autoplay = false,
                CreateBeatmap = () =>
                {
                    var beatmap = new ManiaBeatmap(new StageDefinition(4));
                    beatmap.HitObjects.AddRange(notes);
                    beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 400 });
                    return beatmap;
                },
                PassCondition = () => true,
            });

            AddStep("play, missing one note until the key was held into the first", () =>
            {
                mod = Player.GameplayState.Mods.OfType<ModRewind>().Single();
                notes = Player.GameplayState.Beatmap.HitObjects.Cast<ManiaHitObject>().ToArray();
                int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                key = (Key)new ManiaRuleset().GetDefaultKeyBindings(columns).First(b => b.GetAction<ManiaAction>() == ManiaAction.Key1).KeyCombination.Keys.First();

                Player.DrawableRuleset.NewResult += r =>
                {
                    if (tried && !done && r.HitObject.StartTime == first && r.IsHit && !double.IsNaN(pressedAt))
                        hitAt ??= r.TimeAbsolute;
                };

                player = Scheduler.AddDelayed(() =>
                {
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    double t = Player.DrawableRuleset.FrameStableClock.CurrentTime;
                    var window = notes[0] is HoldNote hold ? hold.Head.HitWindows : notes[0].HitWindows;
                    double miss = window.WindowFor(HitResult.Miss), meh = window.WindowFor(HitResult.Meh);

                    if (mod.Rewinds > rewindsSeen)
                    {
                        // Before the rewind has landed. A slow frame can skip the right time to press, so it's tried after each one.
                        rewindsSeen = mod.Rewinds;
                        release();
                        normalPress = double.NegativeInfinity;
                        first = double.NaN;
                        tried = hitAt != null;

                        if (when == "while going back" && !tried)
                            pressEarly(t);
                    }

                    if (!Player.GameplayClockContainer.IsRunning)
                        return;

                    if (rewindsSeen > 0 && double.IsNaN(first))
                        first = notes.Where(n => n.StartTime > t).Min(n => n.StartTime);

                    if (when != "while going back" && !tried && !double.IsNaN(first) && t > first - miss + 2 && t < first - meh - 2)
                        pressEarly(t);

                    if (tried && !done)
                    {
                        // Held to the line and a bit after it, or to the end of the long note.
                        double until = when == "let go before the line" ? first - meh * 0.6 : first + (longNotes ? 200 : 40);

                        if (t < until)
                            return;

                        release();
                        normalPress = first;

                        // A slow frame skipped the time to let go of it before the line: once more, after the next rewind.
                        if (when == "let go before the line" && hitAt >= first)
                        {
                            hitAt = null;
                            done = true;
                            return;
                        }

                        done = hitAt != null || t > first;

                        if (hitAt == null && when != "let go before the line")
                            return;
                    }

                    foreach (var note in notes)
                    {
                        if (note.StartTime == missed && hitAt == null)
                            continue;

                        if (!down && t >= note.StartTime - 10 && t <= note.StartTime + 60 && normalPress < note.StartTime)
                        {
                            normalPress = note.StartTime;
                            InputManager.PressKey(key);
                            down = true;
                        }
                    }

                    if (down && (!tried || done) && t >= normalPress + (longNotes ? 195 : 30))
                        release();
                }, 0, true);

                void pressEarly(double t)
                {
                    tried = true;
                    done = false;
                    pressedAt = t;
                    rewindsAtPress = mod.Rewinds;
                    InputManager.PressKey(key);
                    down = true;
                }

                void release()
                {
                    if (down)
                        InputManager.ReleaseKey(key);
                    down = false;
                }
            });

            AddUntilStep("the note was hit by the held key", () => hitAt != null);
            AddAssert(when == "let go before the line" ? "when it was let go of" : "at the line", () => hitAt - first,
                () => when == "let go before the line" ? Is.InRange(-100, -5) : Is.InRange(0, 60));
            AddUntilStep("played on", () => Player.DrawableRuleset.FrameStableClock.CurrentTime > first + 350);
            AddAssert("without another rewind", () => mod.Rewinds, () => Is.EqualTo(rewindsAtPress));
        }

        private partial class PressProbe : Component, IKeyBindingHandler<ManiaAction>
        {
            public readonly List<(ManiaAction action, double time)> Pressed = new List<(ManiaAction, double)>();

            public bool OnPressed(KeyBindingPressEvent<ManiaAction> e)
            {
                Pressed.Add((e.Action, Time.Current));
                return false;
            }

            public void OnReleased(KeyBindingReleaseEvent<ManiaAction> e)
            {
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TestPlaysOnAfterASlip(bool strict)
        {
            ManiaHitObject[] notes = Enumerable.Range(0, 30).Select(i => (ManiaHitObject)new Note { StartTime = 1000 + i * 300, Column = 1 + i % 2 }).ToArray();
            double[] lastPress = null!;
            var heldUntil = new Dictionary<int, double>();
            var strays = new List<double>();
            double furthest = 0, last = 0;
            double speedBefore = 0, speedAfter = double.PositiveInfinity;
            int rewinds = 0;
            // On a busy computer a note can be missed too, so it has to be about the right ones.
            var rewoundAt = new List<double>();
            Key[] keys = null!;
            ModRewind mod = null!;

            AddUntilStep("never played before", forgetPlays);

            CreateModTest(new ModTestData
            {
                // Slower, so a frame doesn't skip a note.
                Mods = new Mod[] { new ManiaModRewindOverloadOnMiss { RewindOnEverySlip = { Value = strict } }, new ManiaModHalfTime { SpeedChange = { Value = 0.5 } } },
                Autoplay = false,
                CreateBeatmap = () =>
                {
                    var beatmap = new ManiaBeatmap(new StageDefinition(4));
                    beatmap.HitObjects.AddRange(notes);
                    beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 300 });
                    return beatmap;
                },
                PassCondition = () => true,
            });

            AddStep("play, with a stray press", () =>
            {
                strays.Add(2650);
                mod = Player.GameplayState.Mods.OfType<ModRewind>().Single();
                notes = Player.GameplayState.Beatmap.HitObjects.Cast<ManiaHitObject>().ToArray();
                int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                lastPress = Enumerable.Repeat(double.NegativeInfinity, columns).ToArray();
                int unused = Enumerable.Range(0, columns).Except(notes.Select(n => n.Column)).First();

                var bindings = new ManiaRuleset().GetDefaultKeyBindings(columns).ToArray();
                keys = Enumerable.Range(0, columns).Select(i => (Key)bindings.First(b => b.GetAction<ManiaAction>() == ManiaAction.Key1 + i).KeyCombination.Keys.First()).ToArray();

                player = Scheduler.AddDelayed(() =>
                {
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    double t = Player.GameplayClockContainer.CurrentTime;

                    if (furthest < 2650)
                        speedBefore = mod.Speed.Value;
                    else if (furthest < 2950)
                        speedAfter = Math.Min(speedAfter, mod.Speed.Value);

                    if (mod.Rewinds > rewinds)
                    {
                        rewinds = mod.Rewinds;
                        rewoundAt.Add(last);
                    }

                    foreach (var (column, end) in heldUntil.ToArray())
                    {
                        if (t < end && t > lastPress[column] - 100)
                            continue;

                        heldUntil.Remove(column);
                        InputManager.ReleaseKey(keys[column]);
                    }

                    if (!Player.GameplayClockContainer.IsRunning)
                        return;

                    furthest = Math.Max(furthest, t);
                    last = t;

                    if (strays.Count > 0 && t >= strays[0] && t < strays[0] + 100 && !heldUntil.ContainsKey(unused))
                    {
                        strays.RemoveAt(0);
                        press(unused);
                    }

                    foreach (var note in notes)
                    {
                        if (t < lastPress[note.Column] - 100)
                            lastPress[note.Column] = double.NegativeInfinity;

                        if (t >= note.StartTime - 10 && t <= note.StartTime + 125 && lastPress[note.Column] < note.StartTime - 20 && !heldUntil.ContainsKey(note.Column))
                            press(note.Column);
                    }

                    void press(int column)
                    {
                        lastPress[column] = t;
                        heldUntil[column] = t + 40;
                        InputManager.PressKey(keys[column]);
                    }
                }, 0, true);
            });

            AddUntilStep("past the stray press", () => furthest > 4000);
            AddAssert(strict ? "rewound" : "played on", () => rewoundFor(2650), () => Is.EqualTo(strict ? 1 : 0));
            // Pressing a key too many is about how keys are pressed, which slowing down doesn't help.
            AddAssert("the speed stays", () => speedAfter, () => Is.EqualTo(speedBefore));

            if (!strict)
            {
                AddStep("two soon after each other", () => strays.AddRange(new[] { 5350d, 5950 }));
                AddUntilStep("rewound for the second", () => rewoundFor(5950), () => Is.EqualTo(1));
                AddAssert("not for the first", () => rewoundFor(5350), () => Is.Zero);
                AddStep("the same one again", () => strays.Add(5350));
                AddUntilStep("rewound for that", () => rewoundFor(5350), () => Is.EqualTo(1));
                AddUntilStep("past it", () => furthest > 7500);
                AddAssert("no more of them", () => rewoundFor(5350) + rewoundFor(5950), () => Is.EqualTo(2));
            }

            AddAssert("nothing missed", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);

            int rewoundFor(double stray) => rewoundAt.Count(t => t >= stray && t < stray + 110);
        }

        [Test]
        public void TestComesBackToASpotWithLongNotes()
        {
            const double stuck_at = 3000;

            ManiaHitObject[] notes = Enumerable.Range(0, 24).Select(i => 1200d + i * 300).Select((t, i) => i % 5 == 2
                ? (ManiaHitObject)new HoldNote { StartTime = t, Duration = 500, Column = i % 4 }
                : new Note { StartTime = t, Column = i % 4 }).ToArray();

            double[] lastPress = null!;
            var heldUntil = new Dictionary<int, double>();
            bool hitting = false;
            Key[] keys = null!;
            ModRewind mod = null!;
            string record = string.Empty;
            string typesIn(string id) => string.Join(' ', record.Split('\n').Where(l => !l.Contains("\"id\":\"earlier\"", StringComparison.Ordinal) && l.Contains(id, StringComparison.Ordinal)));

            AddStep("practised there before, and came back to it", () =>
            {
                FrameStabilityContainer.StrictClockJumpsInTests = true;
                LocalStorage.Delete(PracticeLog.FILENAME);

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write("{\"t\":\"play\",\"v\":9,\"id\":\"earlier\",\"ruleset\":\"mania\",\"mod\":\"RO\",\"mods\":[{\"acronym\":\"RO\"}],\"map\":\"\",\"start\":1200,\"end\":8100}\n"
                                 + "{\"t\":\"section\",\"id\":\"earlier\",\"start\":2000,\"end\":4000,\"later\":true}\n"
                                 + "{\"t\":\"end\",\"id\":\"earlier\",\"reached\":8100,\"finished\":true,\"mapSpeed\":1,\"usualSpeed\":1,\"topSpeed\":1}\n");
                }
            });

            CreateModTest(new ModTestData
            {
                Mod = new ManiaModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 } },
                Autoplay = false,
                CreateBeatmap = () =>
                {
                    var beatmap = new ManiaBeatmap(new StageDefinition(4));
                    beatmap.HitObjects.AddRange(notes);
                    // For bar lines, which are never judged.
                    beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 300 });
                    return beatmap;
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            AddStep("play, leaving the spot alone at first", () =>
            {
                mod = Player.GameplayState.Mods.OfType<ModRewind>().Single();
                // The game may play it with more columns than it was made with.
                notes = Player.GameplayState.Beatmap.HitObjects.Cast<ManiaHitObject>().ToArray();
                int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                lastPress = Enumerable.Repeat(double.NegativeInfinity, columns).ToArray();

                // Each has a second one which is empty.
                var bindings = new ManiaRuleset().GetDefaultKeyBindings(columns).ToArray();
                keys = Enumerable.Range(0, columns).Select(i => (Key)bindings.First(b => b.GetAction<ManiaAction>() == ManiaAction.Key1 + i).KeyCombination.Keys.First()).ToArray();

                player = Scheduler.AddDelayed(() =>
                {
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    double t = Player.GameplayClockContainer.CurrentTime;

                    foreach (var (column, end) in heldUntil.ToArray())
                    {
                        if (t < end && t > lastPress[column] - 100)
                            continue;

                        heldUntil.Remove(column);
                        InputManager.ReleaseKey(keys[column]);
                    }

                    if (!Player.GameplayClockContainer.IsRunning)
                        return;

                    foreach (var note in notes)
                    {
                        int column = note.Column;

                        if (t < lastPress[column] - 40)
                            lastPress[column] = double.NegativeInfinity;

                        // Late still hits, up to about 150 ms. A busy computer can skip over a hundred at once.
                        if ((note.StartTime == stuck_at && !hitting) || t < note.StartTime - 10 || t > note.StartTime + 125 || lastPress[column] >= note.StartTime - 20 || heldUntil.ContainsKey(column))
                            continue;

                        lastPress[column] = t;
                        heldUntil[column] = note.GetEndTime();
                        InputManager.PressKey(keys[column]);
                    }
                }, 0, true);
            });

            // A step may only take ten seconds.
            foreach (int times in new[] { 2, 4, 6, 8, 10 })
                AddUntilStep($"rewound {times} times", () => mod.Rewinds >= times);

            AddStep("start hitting it", () => hitting = true);
            AddUntilStep("left it", () => mod.ComesBack.Value, () => Is.EqualTo(ModRewind.ComingBack.AfterTheMap));
            AddUntilStep("halfway through the rest", () => mod.ComesBack.Value == ModRewind.ComingBack.Now || Player.DrawableRuleset.FrameStableClock.CurrentTime > (stuck_at + Player.GameplayState.Beatmap.HitObjects.Max(h => h.StartTime)) / 2);
            AddUntilStep("the map was finished", () => mod.ComesBack.Value, () => Is.EqualTo(ModRewind.ComingBack.Now));
            AddAssert("with all of it hit", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);
            AddUntilStep("went back", () => Player.DrawableRuleset.FrameStableClock.CurrentTime, () => Is.LessThan(stuck_at));
            AddUntilStep("playing it", () => Player.GameplayClockContainer.IsRunning && Player.DrawableRuleset.FrameStableClock.CurrentTime > stuck_at);
            AddUntilStep("enough after a few more", () => mod.ComesBack.Value, () => Is.EqualTo(ModRewind.ComingBack.Nothing));

            AddUntilStep("read the record", () =>
            {
                try
                {
                    using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                    using (var reader = new StreamReader(stream))
                        record = reader.ReadToEnd();

                    return record.Contains("backDone", StringComparison.Ordinal);
                }
                catch (IOException)
                {
                    return false;
                }
            });
            AddAssert("clean passes after the map", () => typesIn("\"t\":\"backClean\""), () => Is.Not.Empty);
            AddAssert("without missing the long notes", () => typesIn("\"t\":\"backRewind\""), () => Is.Empty);
        }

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

        /// <summary>
        /// The faster the music, the closer together the notes. At a change of the speed they go there smoothly, as with a change at every note they kept jumping.
        /// </summary>
        [Test]
        public void TestNotesGlideToAnotherSpeed()
        {
            double before = 0;
            var seen = new List<double>();

            CreateModTest(new ModTestData
            {
                Mod = new ManiaModDoubleTime { SpeedChange = { Value = 1.01 } },
                Autoplay = true,
                CreateBeatmap = () =>
                {
                    var beatmap = new ManiaBeatmap(new StageDefinition(4));
                    beatmap.HitObjects.AddRange(Enumerable.Range(0, 60).Select(i => new Note { StartTime = 1000 + i * 300, Column = i % 4 }));
                    return beatmap;
                },
                PassCondition = () => true,
            });

            double range() => ((DrawableManiaRuleset)Player.DrawableRuleset).ScrollingInfo.TimeRange.Value;

            AddUntilStep("playing", () => Player.DrawableRuleset.FrameStableClock.CurrentTime > 1000);
            AddStep("faster", () =>
            {
                before = range();
                Player.GameplayState.Mods.OfType<ManiaModDoubleTime>().Single().SpeedChange.Value = 1.5;
                player = Scheduler.AddDelayed(() => seen.Add(range()), 0, true);
            });
            AddUntilStep("as far apart as at that speed", () => range(), () => Is.EqualTo(before * 1.5 / 1.01).Within(before * 0.002));
            AddAssert("went there smoothly", () => seen.Count(r => r > before * 1.02 && r < before * 1.46), () => Is.GreaterThan(5));
            AddAssert("and only that way", () => seen, () => Is.Ordered);
        }

        /// <summary>
        /// The lanes are only covered in the parts of a Practice map that are played with Hidden, from where their music starts (<see cref="HiddenParts"/>, 2026-12-26: "make it so some parts in the practice maps use the hidden mod when necesary").
        /// </summary>
        [Test]
        public void TestOnePartIsHidden()
        {
            double[] times = Enumerable.Range(0, 6).Select(i => 4000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 9000 + i * 300d)).ToArray();
            var covered = new List<(double at, float most)>();

            CreateModTest(new ModTestData
            {
                Mod = new ManiaModRewindOnMiss(),
                Autoplay = true,
                CreateBeatmap = () =>
                {
                    var beatmap = new ManiaBeatmap(new StageDefinition(4))
                    {
                        PracticeParts = new[] { new PracticePart("one", 12000, 13500, 4000, new BeatmapDifficulty(), Hidden: true), new PracticePart("two", 56000, 57500, 9000, new BeatmapDifficulty()) },
                    };
                    beatmap.HitObjects.AddRange(times.Select((t, i) => new Note { StartTime = t, Column = i % 4 }));
                    // The music starts a measure before the first note.
                    beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 300 });
                    return beatmap;
                },
                PassCondition = () => true,
            });

            AddStep("watch the lanes", () =>
            {
                var watched = Player;
                covered.Clear();
                player = Scheduler.AddDelayed(() =>
                {
                    if (Player == watched && watched.IsLoaded && watched.GameplayClockContainer.IsRunning)
                        covered.Add((watched.DrawableRuleset.FrameStableClock.CurrentTime, watched.DrawableRuleset.Playfield.ChildrenOfType<PlayfieldCoveringWrapper>().Max(c => c.Coverage.Value)));
                }, 0, true);
            });

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop watching", () => player?.Cancel());
            AddAssert("covered in it", () => covered.Where(c => c.at is > 2900 and < 5450).Select(c => c.most).ToList(), () => Has.Count.GreaterThan(20).And.All.InRange(0.15f, 0.6f));
            AddAssert("not before its music", () => covered.Where(c => c.at < 2700).Select(c => c.most), () => Is.Not.Empty.And.All.Zero);
            AddAssert("nor after its last note", () => covered.Where(c => c.at > 5600).Select(c => c.most).ToList(), () => Has.Count.GreaterThan(20).And.All.Zero);
        }
    }
}
