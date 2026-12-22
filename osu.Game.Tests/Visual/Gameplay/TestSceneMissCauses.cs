// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input.Bindings;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Taiko;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.UI;
using osuTK;
using osuTK.Input;

namespace osu.Game.Tests.Visual.Gameplay
{
    /// <summary>
    /// The record says why each note was missed, from the presses around it (2026-12-20, "the objective its perfect prediction"): on the miss's slip line,
    /// and after the time and result of its first try in the notes line. Hits have none.
    /// </summary>
    public partial class TestSceneMissCauses : PlayerTestScene
    {
        private Ruleset playing = new OsuRuleset();
        private IBeatmap? map;
        private ScheduledDelegate? presses;

        /// <summary>
        /// The first mark the rewind's pause showed, looked for every frame: it can be gone again before a step gets to look.
        /// </summary>
        private (Vector2 dot, Vector2 ring, float radius)? seenMark;

        private bool watchMark;

        protected override Ruleset CreatePlayerRuleset() => playing;

        protected override bool HasCustomSteps => true;

        protected override IBeatmap CreateBeatmap(RulesetInfo ruleset) => map ?? base.CreateBeatmap(ruleset);

        [TearDownSteps]
        public void StopPressing() => AddStep("stop pressing", () =>
        {
            presses?.Cancel();
            watchMark = false;
        });

        [Test]
        public void TestOsu()
        {
            var aimed = new Vector2(100, 100);
            var elsewhere = new Vector2(400, 250);
            var early = new Vector2(250, 300);
            var clicked = new Vector2(100, 300);
            bool[] done = new bool[3];

            play(new OsuRuleset(), new Beatmap
            {
                // The widest hit windows, so a frame late is still in time.
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4 },
                HitObjects = new List<HitObject>
                {
                    new HitCircle { StartTime = 1000, Position = aimed },
                    new HitCircle { StartTime = 2500, Position = new Vector2(400, 100) },
                    new HitCircle { StartTime = 4000, Position = early },
                    new HitCircle { StartTime = 5500, Position = clicked },
                },
            }, t =>
            {
                // In time, but with the cursor away from it.
                if (!done[0] && t >= 1000)
                    click(0, elsewhere);
                // Nothing for the second. On the third, 300 ms before it: the widest window to hit it is 200 ms.
                else if (!done[1] && t >= 3700)
                    click(1, early);
                // And the last one hit.
                else if (!done[2] && t >= 5500)
                    click(2, clicked);

                void click(int i, Vector2 at)
                {
                    done[i] = true;
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(at));
                    InputManager.PressKey(Key.Z);
                    InputManager.ReleaseKey(Key.Z);
                }
            });

            causesAre((1000, MissCauses.AIM), (2500, MissCauses.NONE), (4000, MissCauses.TIMING), (5500, null));
        }

        /// <summary>
        /// With a rewind mod the miss is on its rewind line, from the presses the rewind mod let through.
        /// </summary>
        [Test]
        public void TestRewindLine()
        {
            bool done = false;

            play(new OsuRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4 },
                HitObjects = new List<HitObject>
                {
                    new HitCircle { StartTime = 1000, Position = new Vector2(100, 100) },
                    new HitCircle { StartTime = 2500, Position = new Vector2(400, 100) },
                },
            }, t =>
            {
                // In time, with the cursor away from it; nothing after the rewind.
                if (!done && t >= 1000)
                {
                    done = true;
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(new Vector2(400, 250)));
                    InputManager.PressKey(Key.Z);
                    InputManager.ReleaseKey(Key.Z);
                }
            }, new Mod[] { new OsuModRewindOnMiss() }, "rewind");

            AddAssert("it was for aim", () => (string?)linesOf(PracticeLog.FILENAME).First(l => (string?)l["t"] == "rewind")["cause"], () => Is.EqualTo(MissCauses.AIM));
        }

        /// <summary>
        /// A slider left with the button held: the pause shows the follow circle where the ball was and a dot where the cursor was, and the record says it was behind the ball
        /// (2026-12-21: 908 rewinds of the player's were sliders let go of this way).
        /// </summary>
        [Test]
        public void TestSliderLeftIsMarked()
        {
            var head = new Vector2(100, 192);
            bool held = false;

            AddStep("watch for the mark", () => watchMark = true);

            play(new OsuRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4 },
                HitObjects = new List<HitObject>
                {
                    new Slider { StartTime = 1000, Position = head, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(300, 0) }) },
                    new HitCircle { StartTime = 5000, Position = new Vector2(400, 100) },
                },
            }, t =>
            {
                // On the head in time, then held where it was while the ball goes on: its first tick is missed with the cursor behind it.
                if (!held && t >= 1000)
                {
                    held = true;
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(head));
                    InputManager.PressKey(Key.Z);
                }
            }, new Mod[] { new OsuModRewindOnMiss() }, "play");

            AddUntilStep("the mark shows the ball's follow circle and the cursor", () => seenMark is { } m
                                                                                       && Vector2.Distance(Player.DrawableRuleset.Playfield.ScreenSpaceToGamefield(m.dot), head) < 3
                                                                                       && Player.DrawableRuleset.Playfield.ScreenSpaceToGamefield(m.ring).X > head.X + 100);
            AddStep("let go", () => InputManager.ReleaseKey(Key.Z));
            AddUntilStep("rewound", () => linesOf(PracticeLog.FILENAME).Any(l => (string?)l["t"] == "rewind"));
            AddAssert("for aim", () => (string?)rewindLine()["cause"], () => Is.EqualTo(MissCauses.AIM));
            AddAssert("at a slider", () => (bool?)rewindLine()["aimSlider"], () => Is.True);
            AddAssert("behind the ball", () => (string?)rewindLine()["aimKind"], () => Is.EqualTo(AimMiss.SHORT));
            AddAssert("by more than a follow circle", () => (double)rewindLine()["aimAlong"]!, () => Is.LessThan(-1));
        }

        /// <summary>
        /// The column next to it pressed in time: the pause marks the note's column and the one pressed, and the record says which. With stray presses
        /// counted it rewinds by that rule at once, before the note is missed (60 of the player's 130 rewinds for a wrong key).
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestManiaWrongKeyIsMarked(bool strayPresses)
        {
            Key pressing = Key.Unknown;
            int pressed = 0;

            AddStep("watch for the mark", () => watchMark = true);

            play(new ManiaRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0 },
                HitObjects = new List<HitObject>
                {
                    // Hit first: the record starts at the first result.
                    new Note { StartTime = 1000, Column = 1 },
                    new Note { StartTime = 2500, Column = 0 },
                    new Note { StartTime = 5000, Column = 1 },
                },
            }, t =>
            {
                if (pressing == Key.Unknown)
                {
                    int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                    pressing = (Key)new ManiaRuleset().GetDefaultKeyBindings(columns).First(b => b.GetAction<ManiaAction>() == ManiaAction.Key2).KeyCombination.Keys.First();
                }

                if (pressed < 2 && t >= (pressed == 0 ? 1000 : 2500))
                {
                    pressed++;
                    InputManager.PressKey(pressing);
                    InputManager.ReleaseKey(pressing);
                }
            }, new Mod[] { new ManiaModRewindOnMiss { RewindOnStrayPresses = { Value = strayPresses } } }, "play");

            AddUntilStep("the mark is on the note's column, its dot on the next", () =>
            {
                if (seenMark is not { } m)
                    return false;

                var columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).Stages[0].Columns;
                return Math.Abs(m.ring.X - columns[0].ScreenSpaceDrawQuad.Centre.X) < 2 && Math.Abs(m.dot.X - columns[1].ScreenSpaceDrawQuad.Centre.X) < 2
                                                                                       && Math.Abs(m.dot.Y - m.ring.Y) < 1;
            });
            AddUntilStep("rewound", () => linesOf(PracticeLog.FILENAME).Any(l => (string?)l["t"] == "rewind"));
            AddAssert("a wrong key", () => (string?)rewindLine()["cause"], () => Is.EqualTo(MissCauses.WRONG));
            AddAssert(strayPresses ? "by the rule" : "by the miss", () => (bool?)rewindLine()["rule"] == true, () => Is.EqualTo(strayPresses));
            AddAssert("one to the right", () => (int?)rewindLine()["wrongBy"], () => Is.EqualTo(1));
        }

        /// <summary>
        /// A key pressed so early in mania that the game misses the note: the ring is on the note, the dot below it where the press was.
        /// </summary>
        [Test]
        public void TestManiaEarlyPressIsMarked()
        {
            Key pressing = Key.Unknown;
            double meh = 0, miss = 0;
            var pressedFor = new HashSet<double>();
            double[] early = { 2500, 4000, 5500, 7000 };
            double last = 0;

            AddStep("watch for the mark", () => watchMark = true);

            play(new ManiaRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0 },
                HitObjects = early.Prepend(1000).Append(9000).Select(time => (HitObject)new Note { StartTime = time, Column = 1 }).ToList(),
            }, t =>
            {
                if (pressing == Key.Unknown)
                {
                    int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                    pressing = (Key)new ManiaRuleset().GetDefaultKeyBindings(columns).First(b => b.GetAction<ManiaAction>() == ManiaAction.Key2).KeyCombination.Keys.First();
                    var windows = Player.GameplayState.Beatmap.HitObjects[1].HitWindows;
                    meh = windows.WindowFor(HitResult.Meh);
                    miss = windows.WindowFor(HitResult.Miss);
                }

                // A slow frame can skip a press: the note is missed without one and played again after the rewind. Another miss's mark isn't the one looked for.
                if (t < last - 100)
                    pressedFor.RemoveWhere(note => note >= t);
                last = t;

                if (seenMark is { } seen && seen.dot.Y <= seen.ring.Y + 10)
                    seenMark = null;

                if (seenMark != null)
                    return;

                // Hit on time, then so early that the game misses it: before the Meh window, inside the miss window. A slow frame can make that a hit, so there are a few to try.
                foreach (double note in early.Prepend(1000))
                {
                    if (!pressedFor.Contains(note) && (note == 1000 ? t >= 1000 : t >= note - (meh + 2 * miss) / 3 && t < note))
                    {
                        pressedFor.Add(note);
                        InputManager.PressKey(pressing);
                        InputManager.ReleaseKey(pressing);
                    }
                }
            }, new Mod[] { new ManiaModRewindOnMiss() }, "play");

            AddUntilStep("the ring is on the note, the dot below it where the press was", () =>
            {
                if (seenMark is not { } m)
                    return false;

                var column = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).Stages[0].Columns[1];
                return Math.Abs(m.ring.X - column.ScreenSpaceDrawQuad.Centre.X) < 2 && Math.Abs(m.dot.X - m.ring.X) < 1 && m.dot.Y > m.ring.Y + 10;
            });
            AddUntilStep("rewound", () => timedLine() != null);
            AddAssert("timing", () => (string?)timedLine()!["cause"], () => Is.EqualTo(MissCauses.TIMING));
            AddAssert("early by as much as it was pressed", () => (double?)timedLine()!["offBy"], () => Is.InRange(-miss, -meh));
        }

        /// <summary>
        /// The mark stays on its note when play goes on, and through a rewind for something else, until the section is played through (2026-12-22).
        /// </summary>
        [Test]
        public void TestMarkStaysUntilTheSectionIsPassed()
        {
            Key pressing = Key.Unknown;
            double meh = 0, miss = 0, last = 0, marked = double.NaN;
            var pressedFor = new HashSet<double>();
            double[] notes = { 1000, 2500, 4000, 5500, 7000, 9000 };
            double early = double.NaN;
            int rewindsAtMark = 0;
            bool whilePlaying = false, afterAnother = false;
            float offTheNote = 0;

            play(new ManiaRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0 },
                HitObjects = notes.Select(time => (HitObject)new Note { StartTime = time, Column = 1 }).ToList(),
            }, t =>
            {
                if (pressing == Key.Unknown)
                {
                    int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                    pressing = (Key)new ManiaRuleset().GetDefaultKeyBindings(columns).First(b => b.GetAction<ManiaAction>() == ManiaAction.Key2).KeyCombination.Keys.First();
                    var windows = Player.GameplayState.Beatmap.HitObjects[1].HitWindows;
                    meh = windows.WindowFor(HitResult.Meh);
                    miss = windows.WindowFor(HitResult.Miss);
                }

                if (t < last - 100)
                    pressedFor.RemoveWhere(note => note >= t);

                bool shown = markShown() != null, forwards = t > last;
                last = t;
                int rewinds = Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds;

                if (double.IsNaN(marked) && shown)
                {
                    marked = early;
                    rewindsAtMark = rewinds;
                }

                if (!double.IsNaN(marked) && shown)
                {
                    if (forwards && t < marked - 300 && t > marked - 1400)
                    {
                        var column = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).Stages[0].Columns[1];
                        offTheNote = Math.Max(offTheNote, Math.Abs(markShown()!.Value.ring.Y - column.HitObjectContainer.ScreenSpacePositionAtTime(marked).Y));
                        whilePlaying = true;
                    }

                    afterAnother |= rewinds > rewindsAtMark;
                }

                foreach (double note in notes)
                {
                    // The one before it is left out, for a rewind with nothing to show, until that was seen.
                    if (pressedFor.Contains(note) || t >= note + 60 || (note < marked && !afterAnother))
                        continue;

                    bool tooEarly = double.IsNaN(marked) && note > 1000 && note < 9000;

                    if (t >= (tooEarly ? note - (meh + 2 * miss) / 3 : note))
                    {
                        if (tooEarly)
                            early = note;

                        pressedFor.Add(note);
                        InputManager.PressKey(pressing);
                        InputManager.ReleaseKey(pressing);
                    }
                }
            }, new Mod[] { new ManiaModRewindOnMiss() }, "play");

            AddUntilStep("shown after a rewind for another note", () => afterAnother);
            AddUntilStep("and while playing", () => whilePlaying);
            AddAssert("on its note all the time", () => offTheNote, () => Is.LessThan(30));
            AddUntilStep("played past the note", () => Player.DrawableRuleset.FrameStableClock.CurrentTime > marked + 400);
            AddUntilStep("gone then", markShown, () => Is.Null);
        }

        /// <summary>
        /// The same in taiko, where the notes come from the right.
        /// </summary>
        [Test]
        public void TestTaikoEarlyPressIsMarked()
        {
            double ok = 0, miss = 0;
            var pressedFor = new HashSet<double>();
            double[] early = { 2500, 4000, 5500, 7000 };
            double last = 0;

            AddStep("watch for the mark", () => watchMark = true);

            play(new TaikoRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0 },
                HitObjects = early.Prepend(1000).Append(9000).Select(time => (HitObject)new Hit { StartTime = time, Type = HitType.Centre }).ToList(),
            }, t =>
            {
                if (miss == 0)
                {
                    var windows = Player.GameplayState.Beatmap.HitObjects[1].HitWindows;
                    ok = windows.WindowFor(HitResult.Ok);
                    miss = windows.WindowFor(HitResult.Miss);
                }

                // As in mania: a skipped press is tried again after the rewind, and another miss's mark isn't the one looked for.
                if (t < last - 100)
                    pressedFor.RemoveWhere(note => note >= t);
                last = t;

                if (seenMark is { } seen && seen.dot.X >= seen.ring.X - 10)
                    seenMark = null;

                if (seenMark != null)
                    return;

                // Past the Ok window, inside the miss window. A slow frame can make that a hit, so there are a few to try.
                foreach (double note in early.Prepend(1000))
                {
                    if (!pressedFor.Contains(note) && (note == 1000 ? t >= 1000 : t >= note - (ok + 2 * miss) / 3 && t < note))
                    {
                        pressedFor.Add(note);
                        var key = (Key)new TaikoRuleset().GetDefaultKeyBindings().First(b => b.GetAction<TaikoAction>() == TaikoAction.LeftCentre).KeyCombination.Keys.First();
                        InputManager.PressKey(key);
                        InputManager.ReleaseKey(key);
                    }
                }
            }, new Mod[] { new TaikoModRewindOnMiss() }, "play");

            AddUntilStep("the dot is before the note, nearer the drum", () => seenMark is { } m && m.dot.X < m.ring.X - 10 && Math.Abs(m.dot.Y - m.ring.Y) < 1);
            AddUntilStep("rewound", () => timedLine() != null);
            AddAssert("timing", () => (string?)timedLine()!["cause"], () => Is.EqualTo(MissCauses.TIMING));
        }

        /// <summary>
        /// A fruit far to the left of where the catcher stayed: the ring where it came down, the dot at the catcher, and the catcher stopped short of it.
        /// </summary>
        [Test]
        public void TestCatchMissIsMarked()
        {
            AddStep("watch for the mark", () => watchMark = true);

            play(new CatchRuleset(), new Beatmap
            {
                HitObjects = new List<HitObject>
                {
                    new Fruit { StartTime = 1000, X = 256 },
                    new Fruit { StartTime = 2500, X = 60 },
                    new Fruit { StartTime = 5000, X = 256 },
                },
            }, _ => { }, new Mod[] { new CatchModRewindOnMiss() }, "play");

            AddUntilStep("the ring is left of the catcher, on its line", () => seenMark is { } m && m.dot.X > m.ring.X + 50 && Math.Abs(m.dot.Y - m.ring.Y) < 1);
            AddUntilStep("rewound", () => linesOf(PracticeLog.FILENAME).Any(l => (string?)l["t"] == "rewind"));
            AddAssert("aim", () => (string?)rewindLine()["cause"], () => Is.EqualTo(MissCauses.AIM));
            AddAssert("short of it", () => (string?)rewindLine()["aimKind"], () => Is.EqualTo(AimMiss.SHORT));
        }

        /// <summary>
        /// The first rewind with a press to say how far off it was: a skipped press may have caused one before it.
        /// </summary>
        private JObject? timedLine() => linesOf(PracticeLog.FILENAME).FirstOrDefault(l => (string?)l["t"] == "rewind" && l["offBy"]?.Type is JTokenType.Float or JTokenType.Integer);

        private JObject rewindLine() => linesOf(PracticeLog.FILENAME).First(l => (string?)l["t"] == "rewind");

        private (Vector2 dot, Vector2 ring, float radius)? markShown()
        {
            var overlay = Player.ChildrenOfType<CompositeDrawable>().FirstOrDefault(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal));
            return ((Vector2 dot, Vector2 ring, float radius)?)overlay?.GetType().GetProperty("MissMarkShown")!.GetValue(overlay);
        }

        [Test]
        public void TestMania()
        {
            var keys = new Key[2];
            bool[] done = new bool[2];

            play(new ManiaRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0 },
                HitObjects = new List<HitObject>
                {
                    new Note { StartTime = 1000, Column = 0 },
                    new Note { StartTime = 2500, Column = 0 },
                    new Note { StartTime = 4000, Column = 1 },
                },
            }, t =>
            {
                if (keys[0] == Key.Unknown)
                {
                    int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;
                    var bindings = new ManiaRuleset().GetDefaultKeyBindings(columns).ToList();
                    keys[0] = (Key)bindings.First(b => b.GetAction<ManiaAction>() == ManiaAction.Key1).KeyCombination.Keys.First();
                    keys[1] = (Key)bindings.First(b => b.GetAction<ManiaAction>() == ManiaAction.Key2).KeyCombination.Keys.First();
                }

                // The other column in time for the first; nothing for the second; the third hit.
                if (!done[0] && t >= 1000)
                    press(0, keys[1]);
                else if (!done[1] && t >= 4000)
                    press(1, keys[1]);

                void press(int i, Key key)
                {
                    done[i] = true;
                    InputManager.PressKey(key);
                    InputManager.ReleaseKey(key);
                }
            });

            causesAre((1000, MissCauses.WRONG), (2500, MissCauses.NONE), (4000, null));
        }

        [Test]
        public void TestTaiko()
        {
            bool[] done = new bool[2];

            play(new TaikoRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0 },
                HitObjects = new List<HitObject>
                {
                    new Hit { StartTime = 1000, Type = HitType.Centre },
                    new Hit { StartTime = 2500, Type = HitType.Centre },
                    new Hit { StartTime = 4000, Type = HitType.Rim },
                },
            }, t =>
            {
                // A rim for a centre in time; nothing for the second; the rim one hit.
                if (!done[0] && t >= 1000)
                    press(0);
                else if (!done[1] && t >= 4000)
                    press(1);

                void press(int i)
                {
                    done[i] = true;
                    var key = (Key)new TaikoRuleset().GetDefaultKeyBindings().First(b => b.GetAction<TaikoAction>() == TaikoAction.LeftRim).KeyCombination.Keys.First();
                    InputManager.PressKey(key);
                    InputManager.ReleaseKey(key);
                }
            });

            causesAre((1000, MissCauses.WRONG), (2500, MissCauses.NONE), (4000, null));
        }

        /// <summary>
        /// Plays the map, pressing as <paramref name="everyFrame"/> says: to its end without a rewind mod (so <see cref="osu.Game.Screens.Play.NormalPlayRecord"/> writes it),
        /// or until the record has a line of the type <paramref name="until"/>.
        /// </summary>
        private void play(Ruleset ruleset, IBeatmap beatmap, Action<double> everyFrame, Mod[]? mods = null, string until = "end")
        {
            // A test that ends while its player still plays leaves it writing the record for a moment.
            AddUntilStep("nothing recorded", () =>
            {
                seenMark = null;

                try
                {
                    LocalStorage.Delete(PracticeLog.FILENAME);
                    LocalStorage.Delete(PracticeLog.NOTES_FILENAME);
                    return true;
                }
                catch (IOException)
                {
                    return false;
                }
            });
            AddStep($"play {ruleset.Description}", () =>
            {
                playing = ruleset;
                map = beatmap;
                LoadPlayer(mods ?? Array.Empty<Mod>());
            });
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddStep("press as scripted", () =>
            {
                presses?.Cancel();
                var player = Player;

                presses = Scheduler.AddDelayed(() =>
                {
                    // A test that failed may have left its own running.
                    if (Player != player)
                        return;

                    if (watchMark && seenMark == null && Player.IsLoaded)
                        seenMark = markShown();

                    if (Player.GameplayClockContainer?.IsRunning == true)
                        everyFrame(Player.DrawableRuleset.FrameStableClock.CurrentTime);
                }, 0, true);
            });
            AddUntilStep($"played until a line of {until}", () => linesOf(PracticeLog.FILENAME).Any(l => (string?)l["t"] == until));
        }

        private void causesAre(params (double note, string? cause)[] expected)
        {
            foreach (var (note, cause) in expected)
            {
                AddAssert($"slip at {note:N0}: {cause ?? "a hit"}", () => linesOf(PracticeLog.FILENAME).Where(l => (string?)l["t"] == "slip" && Math.Abs((double)l["missed"]! - note) < 1)
                                                                                           .Select(l => (string?)l["cause"]).SingleOrDefault(), () => Is.EqualTo(cause));
                AddAssert($"first try at {note:N0}", () =>
                {
                    var tries = linesOf(PracticeLog.NOTES_FILENAME).Single(l => (string?)l["t"] == "notes")["tries"]!.OfType<JArray>();
                    var found = tries.Single(t => Math.Abs((double)t[0] - note) < 1);
                    return found.Count == 5 ? $"missed, {(string?)found[4]}" : (int)found[2] == 1 ? "missed" : "hit";
                }, () => Is.EqualTo(cause == null ? "hit" : $"missed, {cause}"));
            }
        }

        private List<JObject> linesOf(string file)
        {
            if (!LocalStorage.Exists(file))
                return new List<JObject>();

            using (var stream = LocalStorage.GetStream(file, FileAccess.Read, FileMode.Open))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd().Split('\n').Where(l => l.Length > 0).Select(JObject.Parse).ToList();
        }
    }
}
