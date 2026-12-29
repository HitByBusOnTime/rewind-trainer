// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Input.Bindings;
using osu.Framework.Screens;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Input;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Configuration;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Taiko;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.Taiko.UI;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play;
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

        /// <summary>
        /// Never added, so it only hears of the plays.
        /// </summary>
        [Cached]
        private readonly AimAutoAdjust autoAdjust = new AimAutoAdjust();

        /// <summary>
        /// What led up to the last mark, as last shown.
        /// </summary>
        private (Vector2[] way, (Vector2 dot, string text)[] signs, string says)? seenLead;

        protected override Ruleset CreatePlayerRuleset() => playing;

        protected override bool HasCustomSteps => true;

        protected override IBeatmap CreateBeatmap(RulesetInfo ruleset) => map ?? base.CreateBeatmap(ruleset);

        [TearDownSteps]
        public void StopPressing() => AddStep("stop pressing", () =>
        {
            presses?.Cancel();
            watchMark = false;
            seenLead = null;
            lastSeen = backBy = 0;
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
        /// A mark doesn't show while a circle it isn't about lies over it, and is all the way back when its own circle appears, also if the other is still there (2026-12-22).
        /// </summary>
        [Test]
        public void TestMarkUnderAnotherCircle()
        {
            double[] times = { 1000, 1800, 2300 };
            Vector2 marked = new Vector2(300, 200);
            Vector2[] places = { new Vector2(80, 80), marked + new Vector2(30, 10), marked };
            bool[] pressed = new bool[3];
            var seen = new List<(double time, float hidden)>();
            double last = 0;

            play(new OsuRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4, ApproachRate = 9 },
                HitObjects = times.Select((time, i) => (HitObject)new HitCircle { StartTime = time, Position = places[i] }).ToList(),
            }, t =>
            {
                int rewinds = Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds;

                for (int i = 0; i < 3; i++)
                {
                    if (t < times[i] - 200)
                        pressed[i] = false;

                    if (t < times[i] || pressed[i])
                        continue;

                    pressed[i] = true;
                    // The last one is missed by aim the first time.
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(places[i] + (i == 2 && rewinds == 0 ? new Vector2(-70, 0) : Vector2.Zero)));
                    InputManager.PressKey(Key.Z);
                    InputManager.ReleaseKey(Key.Z);
                }

                if (t > last && rewinds > 0 && (float?)overlayValue("MissMarkHidden") is float hidden)
                    seen.Add((t, hidden));

                last = t;
            }, new Mod[] { new OsuModRewindOnMiss() }, "play");

            AddUntilStep("played through", () => Player.ScoreProcessor.HasCompleted.Value);
            // Circles are there 600 ms before their time on this map: the other from 1200 to 1800, its own from 1700.
            AddAssert("hidden while the other circle is there", () => seen.Where(s => s.time < 1550).Max(s => s.hidden), () => Is.GreaterThan(0.7f));
            AddAssert("back as its circle appears", () => seen.Where(s => s.time >= 1700).ToArray(), () => Is.Not.Empty.And.All.Matches<(double time, float hidden)>(s => s.hidden == 0));
            AddAssert("and not all at once", () => seen.Zip(seen.Skip(1)).Where(p => p.Second.time - p.First.time < 30).Max(p => Math.Abs(p.Second.hidden - p.First.hidden)), () => Is.LessThan(0.4f));
        }

        /// <summary>
        /// Where the circles of a play were clicked is kept with the tablet's or the mouse's settings, for <see cref="AimAutoAdjust"/> (2026-12-22): on the circle, and off it but in time.
        /// </summary>
        [Test]
        public void TestClicksAreKeptForAutoAdjust()
        {
            var settings = new AimSettings { Tablet = true, Area = new Vector2(140, 88), Middle = new Vector2(76, 48), Rotation = 180, Screen = new Vector2(900, 480) };
            double[] times = { 1000, 1500, 2000 };
            Vector2[] places = { new Vector2(100, 100), new Vector2(300, 200), new Vector2(400, 300) };
            Vector2[] offsets = { Vector2.Zero, new Vector2(10, -5), new Vector2(60, 0) };
            var done = new HashSet<int>();

            AddStep("with a tablet", () => AimSettings.InTests = settings);
            AddAssert("no play to look at", () => autoAdjust.Waiting, () => Is.Null);

            play(new OsuRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4 },
                HitObjects = times.Select((time, i) => (HitObject)new HitCircle { StartTime = time, Position = places[i] }).ToList(),
            }, t =>
            {
                for (int i = 0; i < times.Length; i++)
                {
                    if (t < times[i] || !done.Add(i))
                        continue;

                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(places[i] + offsets[i]));
                    InputManager.PressKey(Key.Z);
                    InputManager.ReleaseKey(Key.Z);
                }
            }, Array.Empty<Mod>(), "end");

            AddStep("leave", () => Player.Exit());
            AddUntilStep("three clicks with these settings", () => AimRecord.Read(LocalStorage, settings).plays.LastOrDefault()?.Count, () => Is.EqualTo(3));
            AddAssert("each as far off as it was", () => AimRecord.Read(LocalStorage, settings).plays.Last().Select((c, i) => (c.At - c.Target - offsets[i]).Length).Max(), () => Is.LessThan(1));
            AddAssert("from the circle before", () => AimRecord.Read(LocalStorage, settings).plays.Last().Skip(1).Select((c, i) => (c.Target - c.From - (places[i + 1] - places[i])).Length).Max(), () => Is.LessThan(1));
            AddUntilStep("to be looked at", () => autoAdjust.Waiting?.SameAs(settings) == true);
            AddAssert("none for other settings", () => AimRecord.Read(LocalStorage, settings with { Area = new Vector2(141, 88) }).plays, () => Is.Empty);
        }

        /// <summary>
        /// A click short of the circle says which of three it was: before the beat with the cursor there by then, on the beat with the cursor coming after it, or the cursor never got there.
        /// The same one at the same note again is counted, and another one starts over (2026-12-22).
        /// </summary>
        [Test]
        public void TestShortClickSaysWhyAndHowOften()
        {
            const double note = 2000;
            Vector2 place = new Vector2(350, 200), shortOfIt = new Vector2(290, 200);
            (double click, double arrive) soon = (note - 140, note - 100), late = (note - 10, note + 60), stopped = (note - 10, double.PositiveInfinity);
            var tries = new[] { soon, soon, late, stopped, stopped, stopped };
            int at = 0;
            bool clicked = false, arrived = false, firstHit = false;

            AddStep("watch for the mark", () => watchMark = true);
            play(new OsuRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4 },
                HitObjects = { new HitCircle { StartTime = 1000, Position = new Vector2(100, 200) }, new HitCircle { StartTime = note, Position = place } },
            }, t =>
            {
                if (wentBack(t))
                {
                    if (clicked)
                        at++;

                    clicked = arrived = false;
                    firstHit &= t > 1000;
                }

                slowBefore(t, new[] { note - 140, note - 100, note - 10, note + 60 });

                if (t >= 1000 && t < 1150 && !firstHit)
                {
                    firstHit = true;
                    clickAt(new Vector2(100, 200));
                }

                var (click, arrive) = at < tries.Length ? tries[at] : (note, double.PositiveInfinity);

                if (t >= click && !clicked)
                {
                    clicked = true;
                    clickAt(at < tries.Length ? shortOfIt : place);
                }
                else if (clicked && !arrived && t >= arrive)
                {
                    arrived = true;
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(place));
                }
            }, new Mod[] { new OsuModRewindOnMiss() }, "end");

            AddAssert("each says why, and counts the same one", () => linesOf(PracticeLog.FILENAME).Where(l => (string?)l["t"] == "rewind").Select(l => $"{l["says"]} {l["times"]}"),
                () => Is.EqualTo(new[] { "clicked too soon 1", "clicked too soon 2", "cursor too late 1", "stopped short 1", "stopped short 2", "stopped short 3" }));
            AddAssert("when the cursor came", () => linesOf(PracticeLog.FILENAME).Where(l => (string?)l["t"] == "rewind").Select(l => (double?)l["cursorCame"] ?? double.NaN).ToArray(),
                () => Has.Exactly(3).NaN.And.Exactly(2).InRange(-100d, 0d).And.Exactly(1).InRange(60d, 200d));
            AddAssert("shown", () => seenLead?.says, () => Is.EqualTo("stopped short ×3"));
        }

        /// <summary>
        /// A cursor that came too late as it left the circle before later than it does for hits: the mark is on that one, and says so (2026-12-24, "what causes late hand movement").
        /// One that left as usual and was slow on the way is still marked on the circle that was missed.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TestLeavingTheOneBeforeTooLate(bool sliders)
        {
            // After as many as it takes to know when the hand usually leaves, and a few more.
            const int count = 28, missed = 25;
            const double usual = 0.35, late = 0.85, arrives = 0.75;

            var objects = Enumerable.Range(0, count).Select(i =>
            {
                double start = 1000 + 500 * i;
                Vector2 at = new Vector2(i % 2 == 0 ? 60 : 420, 40 + 100 * (i / 2 % 4));
                return sliders && i % 2 == 0
                    ? (OsuHitObject)new Slider { StartTime = start, Position = at, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(40, 0) }) }
                    : new HitCircle { StartTime = start, Position = at };
            }).ToArray();

            int tried = 0;
            var clicked = new HashSet<int>();
            (double noteTime, Vector2 ring, string says)?[] seen = new (double, Vector2, string)?[2];

            AddStep("nothing seen", () =>
            {
                tried = 0;
                clicked.Clear();
                Array.Clear(seen);
            });

            play(new OsuRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4, SliderMultiplier = 2 },
                HitObjects = objects.Cast<HitObject>().ToList(),
            }, t =>
            {
                if (wentBack(t))
                {
                    if (clicked.Contains(missed))
                        tried++;

                    clicked.Clear();
                }

                slowBefore(t, new[] { objects[missed].StartTime, objects[missed].StartTime + 80 });

                // It's in time for all the others, and for this one from the third try on.
                (double leave, double arrive) moves(int to) => to != missed || tried > 1 ? (usual, arrives) : (tried == 0 ? late : usual, 1 + 80 / (objects[to].StartTime - objects[to - 1].GetEndTime()));

                Vector2 cursor = objects[0].Position;

                for (int i = 1; i < count; i++)
                {
                    double end = objects[i - 1].GetEndTime(), gap = objects[i].StartTime - end;
                    var (leave, arrive) = moves(i);

                    if (t < end)
                        break;

                    cursor = Vector2.Lerp(objects[i - 1].EndPosition, objects[i].Position, (float)Math.Clamp(((t - end) / gap - leave) / (arrive - leave), 0, 1));

                    if (t < end + gap * arrive)
                        break;
                }

                InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(cursor));

                int now = Array.FindLastIndex(objects, o => o.StartTime <= t);
                bool held = now >= 0 && objects[now] is Slider slider && t < slider.EndTime + 20;

                if (now >= 0 && t < objects[now].StartTime + 100 && clicked.Add(now))
                    InputManager.PressKey(Key.Z);
                else if (!held)
                    InputManager.ReleaseKey(Key.Z);

                if (tried > 0 && tried <= seen.Length && ((ValueTuple<Vector2[], (Vector2, string)[], string>?)overlayValue("LeadUpShown"))?.Item3 is { Length: > 0 } says
                    && ((double noteTime, Vector2 dot, Vector2 ring)[]?)overlayValue("MissMarksShown") is { Length: 1 } marks)
                    seen[tried - 1] = (marks[0].noteTime, Player.DrawableRuleset.Playfield.ToLocalSpace(marks[0].ring), says);
            }, new Mod[] { new OsuModRewindOnMiss() });

            AddAssert("left too late, then slow on the way", () => linesOf(PracticeLog.FILENAME).Where(l => (string?)l["t"] == "rewind").Select(l => (string?)l["says"]),
                () => Is.EqualTo(new[] { "left too late", "cursor too late" }));
            AddAssert("by how much", () => (double?)rewindLine()["leftLate"] / (objects[missed].StartTime - objects[missed - 1].GetEndTime()), () => Is.EqualTo(late - usual).Within(0.12));
            AddAssert("on the one before", () => seen[0]?.noteTime, () => Is.EqualTo(objects[missed - 1].GetEndTime()).Within(1));
            AddAssert("at its end", () => seen[0] is { } first ? Vector2.Distance(first.ring, objects[missed - 1].EndPosition) : double.NaN, () => Is.LessThan(2));
            AddAssert("and says so", () => seen[0]?.says, () => Is.EqualTo("left too late"));
            AddAssert("the other on the one missed", () => (seen[1]?.noteTime, seen[1]?.says), () => Is.EqualTo(((double?)objects[missed].StartTime, "cursor too late")));
        }

        private void clickAt(Vector2 position)
        {
            InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(position));
            InputManager.PressKey(Key.Z);
            InputManager.ReleaseKey(Key.Z);
        }

        [TearDownSteps]
        public override void TearDownSteps()
        {
            base.TearDownSteps();
            AddStep("without a tablet", () => AimSettings.InTests = null);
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
                if (wentBack(t))
                    pressedFor.RemoveWhere(note => note >= t);
                last = t;

                if (seenMark is { } seen && seen.dot.Y <= seen.ring.Y + 10)
                    seenMark = null;

                if (seenMark != null)
                {
                    slowBefore(t, Array.Empty<double>());
                    return;
                }

                // Hit on time, then so early that the game misses it: before the Meh window, inside the miss window. A slow frame can make that a hit, so there are a few to try.
                slowBefore(t, early.Where(note => !pressedFor.Contains(note)).Select(note => note - meh));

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
            AddUntilStep("says so", () => seenLead?.says, () => Is.EqualTo("too early"));
            AddAssert("with how the notes before it were pressed, on their column", () => seenLead!.Value.signs.All(s => Math.Abs(s.dot.X - seenMark!.Value.ring.X) < 2));
            AddUntilStep("no way of a cursor in the record", () => leadLine()["way"]!.Type == JTokenType.Null);
            AddUntilStep("rewound", () => timedLine() != null);
            AddAssert("timing", () => (string?)timedLine()!["cause"], () => Is.EqualTo(MissCauses.TIMING));
            AddAssert("early by as much as it was pressed", () => (double?)timedLine()!["offBy"], () => Is.InRange(-miss, -meh));
        }

        /// <summary>
        /// A chord in mania whose notes were all hit, but not together, rewinds: the mark is on the key that was furthest off (2026-12-23: "dose it have some mistake indicator for multiple key
        /// press at a same time miss for mania ?"). Nothing said why it went back.
        /// </summary>
        /// <param name="firstIsOff">The first key came too early and the other in time, or the first in time and the other too late.</param>
        [TestCase(true)]
        [TestCase(false)]
        public void TestManiaSplitChordIsMarked(bool firstIsOff)
        {
            playTwoKeys(2500, 2500, firstIsOff ? 2410 : 2500, firstIsOff ? 2500 : 2590, new ManiaModRewindOnMiss { ChordLimitMilliseconds = { Value = 30 } });
            twoKeysAreMarked(firstIsOff ? 0 : 1, 2500, firstIsOff, firstIsOff ? "too early" : "too late");
        }

        /// <summary>
        /// Two notes of their own in mania, pressed as if they were a chord: the mark is on the one that was pressed at the wrong time, also if it's the one before.
        /// </summary>
        /// <param name="firstIsOff">They were pressed when the second one had to be, or the first.</param>
        [TestCase(true)]
        [TestCase(false)]
        public void TestManiaNotesPressedTogetherAreMarked(bool firstIsOff)
        {
            double pressed = firstIsOff ? 2620 : 2500;
            playTwoKeys(2500, 2620, pressed, pressed, new ManiaModRewindOnMiss());
            twoKeysAreMarked(firstIsOff ? 0 : 1, firstIsOff ? 2500 : 2620, !firstIsOff, "pressed together");
        }

        /// <summary>
        /// What the mark said and which note it was on when it was first seen: the notes aren't pressed after the rewind, so another one follows.
        /// </summary>
        private (string says, double noteTime)? firstSaid;

        /// <summary>
        /// Plays a note in each of the first two columns of mania, pressing them once, at these times.
        /// </summary>
        private void playTwoKeys(double firstNote, double secondNote, double firstPress, double secondPress, ManiaModRewind mod)
        {
            var keys = new Key[2];
            bool[] pressed = new bool[2];

            AddStep("watch for the mark", () =>
            {
                watchMark = true;
                firstSaid = null;
            });

            play(new ManiaRuleset(), new Beatmap
            {
                // The widest hit windows, so each press is a hit on its own.
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0 },
                HitObjects = new List<HitObject>
                {
                    new Note { StartTime = firstNote, Column = 0 },
                    new Note { StartTime = secondNote, Column = 1 },
                    new Note { StartTime = 6000, Column = 0 },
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

                slowBefore(t, new[] { firstPress, secondPress }.Where((_, i) => !pressed[i]));

                for (int i = 0; i < 2; i++)
                {
                    if (pressed[i] || t < (i == 0 ? firstPress : secondPress))
                        continue;

                    pressed[i] = true;
                    InputManager.PressKey(keys[i]);
                    InputManager.ReleaseKey(keys[i]);
                }
            }, new Mod[] { mod }, "rewind");
        }

        private void twoKeysAreMarked(int column, double note, bool early, string says)
        {
            AddUntilStep($"the ring is on column {column + 1}, the dot where that key was pressed", () =>
            {
                if (seenMark is not { } m)
                    return false;

                var marked = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).Stages[0].Columns[column];
                return Math.Abs(m.ring.X - marked.ScreenSpaceDrawQuad.Centre.X) < 2 && Math.Abs(m.dot.X - m.ring.X) < 1 && (early ? m.dot.Y > m.ring.Y + 10 : m.dot.Y < m.ring.Y - 10);
            });
            AddUntilStep("says so", () => firstSaid?.says, () => Is.EqualTo(says));
            AddAssert("until that note is passed", () => firstSaid!.Value.noteTime, () => Is.EqualTo(note));
            AddAssert("for the rule", () => (bool?)rewindLine()["rule"], () => Is.True);
            AddAssert("in the record", () => (string?)rewindLine()["says"], () => Is.EqualTo(says));
            AddAssert("with how far off it was", () => (double?)rewindLine()["offBy"], () => early ? Is.InRange(-150, -60) : Is.InRange(60, 150));
        }

        /// <summary>
        /// The mark stays on its note when play goes on, until the section is played through. After another mistake only that one's shows (2026-12-22).
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TestMarkStaysUntilPassedOrAnotherMistake(bool another)
        {
            Key pressing = Key.Unknown;
            double meh = 0, miss = 0, last = 0, marked = double.NaN;
            var pressedFor = new HashSet<double>();
            double[] notes = { 1000, 2500, 4000, 5500, 7000, 9000 };
            double early = double.NaN;
            bool whilePlaying = false, afterAnother = false, earlierOneToo = false;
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

                if (wentBack(t))
                    pressedFor.RemoveWhere(note => note >= t);

                // The notes left out have marks too (only a ring), so it's looked for by its note.
                var marks = ((double noteTime, Vector2 dot, Vector2 ring)[]?)overlayValue("MissMarksShown") ?? Array.Empty<(double noteTime, Vector2 dot, Vector2 ring)>();
                var ofEarly = marks.Where(m => Math.Abs(m.noteTime - early) < 1 && m.dot != m.ring).ToArray();
                bool shown = ofEarly.Length > 0, forwards = t > last;
                last = t;

                if (double.IsNaN(marked) && shown)
                    marked = early;

                // The note before the marked one.
                afterAnother |= marks.Any(m => Math.Abs(m.noteTime - (marked - 1500)) < 1);
                earlierOneToo |= marks.Length > 1 || (afterAnother && shown);

                if (!double.IsNaN(marked) && shown)
                {
                    if (forwards && t < marked - 300 && t > marked - 1400)
                    {
                        var column = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).Stages[0].Columns[1];
                        offTheNote = Math.Max(offTheNote, Math.Abs(ofEarly[0].ring.Y - column.HitObjectContainer.ScreenSpacePositionAtTime(marked).Y));
                        whilePlaying = true;
                    }
                }

                // Before the others too: one that a slow frame went past is another mistake, with a mark of its own.
                slowBefore(t, notes.Where(note => !pressedFor.Contains(note)).Select(note => double.IsNaN(marked) && note > 1000 && note < 9000 ? note - meh : note).ToArray());

                foreach (double note in notes)
                {
                    // The one before it is left out, for a rewind for another note, until that was seen.
                    if (pressedFor.Contains(note) || t >= note + 60 || (another && note < marked && !afterAnother))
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

            if (another)
                AddUntilStep("the other mistake has a mark", () => afterAnother);
            else
            {
                AddUntilStep("shown while playing", () => whilePlaying);
                AddAssert("on its note all the time", () => offTheNote, () => Is.LessThan(30));
            }

            AddUntilStep("played past the note", () => Player.DrawableRuleset.FrameStableClock.CurrentTime > marked + 400);
            AddUntilStep("gone then", markShown, () => Is.Null);
            AddAssert("never two, and not the earlier one again", () => earlierOneToo, () => Is.False);
        }

        /// <summary>
        /// Every kind of mistake says what it was while the game waits after the rewind, and in the record (2026-12-24: "give a visual feedback to all the types of mistakes so every
        /// mistake has a reason"). Nothing was said for 158 of the player's last 380 rewinds, 89 of them sliders that were let go of.
        /// </summary>
        [TestCase("osu, clicked early", "too early")]
        [TestCase("osu, on it without a click", "not clicked in time")]
        [TestCase("osu, no click", "not pressed")]
        [TestCase("osu, the next one clicked", "skipped")]
        [TestCase("osu, slider let go of", "let go too early")]
        [TestCase("osu, slider let go of with strict tracking", "let go too early")]
        [TestCase("osu, slider let go of with the other button down", "let go too early")]
        [TestCase("osu, slider left for a moment with strict tracking", "left the slider")]
        [TestCase("osu, spinner", "not spun enough")]
        [TestCase("osu, hit early for SS", "not perfect, too early")]
        [TestCase("osu, hit late for SS", "not perfect, too late")]
        [TestCase("osu, relax", "not reached")]
        [TestCase("osu, nothing there", "extra click")]
        [TestCase("osu, clicked twice", "extra click")]
        [TestCase("osu, both buttons on a slider", "extra click")]
        [TestCase("osu, clicked long before", "too early")]
        [TestCase("taiko, the other colour", "wrong colour")]
        [TestCase("taiko, no press", "not pressed")]
        [TestCase("taiko, nothing there", "extra press")]
        [TestCase("taiko, drum roll", "too few hits")]
        [TestCase("taiko, hit late for SS", "not perfect, too late")]
        [TestCase("mania, no press", "not pressed")]
        [TestCase("mania, nothing there", "extra press")]
        [TestCase("mania, long note let go of", "let go too early")]
        [TestCase("mania, long note held on", "let go too late")]
        [TestCase("mania, key held", "held too long")]
        [TestCase("mania, hit early for SS", "not perfect, too early")]
        [TestCase("mania, long note let go of late for SS", "not perfect, let go too late")]
        public void TestEveryMistakeSaysWhy(string mistake, string says)
        {
            var place = new Vector2(150, 150);
            var next = new Vector2(400, 250);
            var circles = new HitObject[] { new HitCircle { StartTime = 2500, Position = place }, new HitCircle { StartTime = 2700, Position = next }, new HitCircle { StartTime = 6000, Position = place } };
            var slider = new HitObject[]
            {
                new Slider { StartTime = 2500, Position = place, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(300, 0) }) }, new HitCircle { StartTime = 6000, Position = place },
            };
            var hits = new HitObject[] { new Hit { StartTime = 1000 }, new Hit { StartTime = 2500 }, new Hit { StartTime = 6000 } };
            var notes = new HitObject[] { new Note { StartTime = 1000, Column = 1 }, new Note { StartTime = 2500, Column = 1 }, new Note { StartTime = 6000, Column = 1 } };
            var longNote = new HitObject[] { new Note { StartTime = 1000, Column = 1 }, new HoldNote { StartTime = 2500, Duration = 1500, Column = 1 }, new Note { StartTime = 6500, Column = 1 } };
            const string don = "don", kat = "kat", key = "key";

            switch (mistake)
            {
                case "osu, clicked early":
                    mistakeSays(new OsuRuleset(), circles, new OsuModRewindOnMiss(), says, (2200, () => tap(place)));
                    AddAssert("early by as much", () => (double?)rewindLine()["offBy"], () => Is.InRange(-300, -200));
                    break;

                case "osu, on it without a click":
                    mistakeSays(new OsuRuleset(), circles[..1].Append(circles[2]), new OsuModRewindOnMiss(), says, (2000, () => move(place)));
                    AddAssert("the cursor is on it", () => seenMark is { } m && Vector2.Distance(m.dot, m.ring) < 5);
                    break;

                case "osu, no click":
                    mistakeSays(new OsuRuleset(), circles, new OsuModRewindOnMiss(), says, (2000, () => move(new Vector2(20, 350))));
                    break;

                case "osu, the next one clicked":
                    mistakeSays(new OsuRuleset(), circles, new OsuModRewindOnMiss(), says, (2680, () => tap(next)));
                    AddAssert("from the click to the one skipped", () => seenMark is { } m && Vector2.Distance(Player.DrawableRuleset.Playfield.ScreenSpaceToGamefield(m.dot), next) < 5
                                                                                           && Vector2.Distance(Player.DrawableRuleset.Playfield.ScreenSpaceToGamefield(m.ring), place) < 5);
                    AddUntilStep("not what it was before, when it isn't clicked at all", () => (string?)linesOf(PracticeLog.FILENAME).Where(l => (string?)l["t"] == "rewind").ElementAtOrDefault(1)?["says"],
                        () => Is.EqualTo("not pressed"));
                    break;

                // "i press x and z with should be the hit in osu and it dosent count as a miss" (2026-12-24)
                case "osu, clicked twice":
                    mistakeSays(new OsuRuleset(), circles, new OsuModRewindOnMiss(), says, (2500, () => tap(place)), (2540, () => { press(place, Key.X); release(Key.X); }));
                    AddAssert("by the rule", () => (bool?)rewindLine()["rule"], () => Is.True);
                    break;

                case "osu, both buttons on a slider":
                    mistakeSays(new OsuRuleset(), slider, new OsuModRewindOnMiss(), says, (2500, () => press(place, Key.Z)), (2540, () => { press(place, Key.X); release(Key.X); release(Key.Z); }));
                    break;

                case "osu, clicked long before":
                    mistakeSays(new OsuRuleset(), new HitObject[] { new HitCircle { StartTime = 1000, Position = next }, new HitCircle { StartTime = 2500, Position = place } }, new OsuModRewindOnMiss(), says,
                        (1000, () => tap(next)), (2000, () => tap(place)));
                    break;

                case "osu, nothing there":
                    var nowhere = new Vector2(20, 350);
                    mistakeSays(new OsuRuleset(), circles, new OsuModRewindOnMiss(), says, (2500, () => tap(place)), (2700, () => tap(next)), (4000, () => tap(nowhere)));
                    AddAssert("where the click was", () => seenMark is { } m && Vector2.Distance(Player.DrawableRuleset.Playfield.ScreenSpaceToGamefield(m.dot), nowhere) < 5);
                    AddAssert("by the rule", () => (bool?)rewindLine()["rule"], () => Is.True);
                    break;

                case "osu, slider let go of":
                    mistakeSays(new OsuRuleset(), slider, new OsuModRewindOnMiss(), says, (2500, () => press(place, Key.Z)), (2600, () => release(Key.Z)));
                    AddAssert("where the button went up", () => ballOfMark(), () => Is.InRange(place.X, place.X + 100));
                    break;

                case "osu, slider let go of with strict tracking":
                    mistakeSays(new OsuRuleset(), slider, new Mod[] { new OsuModRewindOnMiss(), new OsuModStrictTracking() }, says, (2500, () => press(place, Key.Z)), (2600, () => release(Key.Z)));
                    AddAssert("where the button went up", () => ballOfMark(), () => Is.InRange(place.X, place.X + 100));
                    AddAssert("timing", () => (string?)rewindLine()["cause"], () => Is.EqualTo(MissCauses.TIMING));
                    break;

                case "osu, slider let go of with the other button down":
                    // Pressed somewhere else first: on the slider that would be the button it's followed with.
                    mistakeSays(new OsuRuleset(), slider, new Mod[] { new OsuModRewindOnMiss(), new OsuModStrictTracking() }, says,
                        (1500, () => press(next, Key.X)), (2500, () => press(place, Key.Z)), (2600, () => release(Key.Z)));
                    break;

                case "osu, slider left for a moment with strict tracking":
                    // Over the edge and back on it before the game says it's missed, a frame later. The button is down all the time (2026-12-29: it said "let go too early").
                    mistakeSays(new OsuRuleset(), slider, new Mod[] { new OsuModRewindOnMiss(), new OsuModStrictTracking() }, says, (2500, () => press(place, Key.Z)), (2560, () =>
                    {
                        var followed = Player.ChildrenOfType<DrawableSlider>().Single(s => s.HitObject.StartTime == 2500);
                        double left = 0;
                        // After it has seen where the cursor is. What's moved here counts from the next frame on.
                        followed.SliderInputManager.OnUpdate += _ =>
                        {
                            double now = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                            if (left == 0 && !followed.SliderInputManager.Tracking)
                                left = now;

                            move(followed.HitObject.StackedPositionAt(Math.Clamp((now - 2500) / followed.HitObject.Duration, 0, 1)) + new Vector2(0, left == 0 ? 190 : 0));
                        };
                    }));
                    AddAssert("aim", () => (string?)rewindLine()["cause"], () => Is.EqualTo(MissCauses.AIM));
                    break;

                case "osu, spinner":
                    mistakeSays(new OsuRuleset(), new HitObject[] { new Spinner { StartTime = 2000, Duration = 2000 }, circles[2] }, new OsuModRewindOnMiss(), says);
                    break;

                case "osu, hit early for SS":
                    mistakeSays(new OsuRuleset(), circles, new OsuModRewindOnNotSS(), says, (2350, () => tap(place)));
                    break;

                case "osu, hit late for SS":
                    mistakeSays(new OsuRuleset(), circles[..1].Append(circles[2]), new OsuModRewindOnNotSS(), says, (2620, () => tap(place)));
                    break;

                case "osu, relax":
                    mistakeSays(new OsuRuleset(), circles, new Mod[] { new OsuModRewindOnMiss(), new OsuModRelax() }, says, (2000, () => move(new Vector2(20, 350))));
                    break;

                case "taiko, the other colour":
                    mistakeSays(new TaikoRuleset(), hits, new TaikoModRewindOnMiss(), says, (1000, () => hit(don)), (2500, () => hit(kat)));
                    AddUntilStep("not what it was before, when nothing is pressed", () => (string?)linesOf(PracticeLog.FILENAME).Where(l => (string?)l["t"] == "rewind").ElementAtOrDefault(1)?["says"],
                        () => Is.EqualTo("not pressed"));
                    break;

                case "taiko, no press":
                    mistakeSays(new TaikoRuleset(), hits, new TaikoModRewindOnMiss(), says, (1000, () => hit(don)));
                    break;

                case "taiko, nothing there":
                    mistakeSays(new TaikoRuleset(), hits, new TaikoModRewindOnMiss(), says, (1000, () => hit(don)), (1700, () => hit(don)));
                    break;

                case "taiko, drum roll":
                    mistakeSays(new TaikoRuleset(), new[] { hits[0], new DrumRoll { StartTime = 2000, Duration = 1000 }, hits[2] }, new TaikoModRewindOnMiss(), says, (1000, () => hit(don)));
                    break;

                case "taiko, hit late for SS":
                    mistakeSays(new TaikoRuleset(), hits, new TaikoModRewindOnNotSS(), says, (1000, () => hit(don)), (2580, () => hit(don)));
                    break;

                case "mania, no press":
                    mistakeSays(new ManiaRuleset(), notes, new ManiaModRewindOnMiss(), says, (1000, () => hit(key)));
                    break;

                case "mania, nothing there":
                    mistakeSays(new ManiaRuleset(), notes, new ManiaModRewindOnMiss(), says, (1000, () => hit(key)), (1700, () => hit(key)));
                    break;

                case "mania, long note let go of":
                    mistakeSays(new ManiaRuleset(), longNote, new ManiaModRewindOnMiss(), says, (1000, () => hit(key)), (2500, () => InputManager.PressKey(keyOf(key))), (3000, () => InputManager.ReleaseKey(keyOf(key))));
                    AddAssert("a second before its end", () => (double?)rewindLine()["offBy"], () => Is.InRange(-1010, -900));
                    break;

                case "mania, long note held on":
                    mistakeSays(new ManiaRuleset(), longNote, new ManiaModRewindOnMiss { RewindOnHeldKeys = { Value = false } }, says, (1000, () => hit(key)), (2500, () => InputManager.PressKey(keyOf(key))));
                    break;

                case "mania, key held":
                    mistakeSays(new ManiaRuleset(), notes, new ManiaModRewindOnMiss { RewindOnHeldKeys = { Value = true } }, says, (1000, () => hit(key)), (2500, () => InputManager.PressKey(keyOf(key))));
                    AddAssert("on the note it was for", () => (double?)rewindLine()["offBy"], () => Is.InRange(50, 1500));
                    break;

                case "mania, hit early for SS":
                    mistakeSays(new ManiaRuleset(), notes, new ManiaModRewindOnNotSS(), says, (1000, () => hit(key)), (2400, () => hit(key)));
                    break;

                case "mania, long note let go of late for SS":
                    mistakeSays(new ManiaRuleset(), longNote[1..], new ManiaModRewindOnNotSS { RewindOnHeldKeys = { Value = false } }, says, (2500, () => InputManager.PressKey(keyOf(key))),
                        (4150, () => InputManager.ReleaseKey(keyOf(key))));
                    break;

                default:
                    throw new ArgumentException(mistake);
            }

            AddStep("let go of everything", () =>
            {
                foreach (var held in new[] { Key.Z, Key.X, keyOf(key) })
                    InputManager.ReleaseKey(held);
            });

            void move(Vector2 to) => InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(to));

            void press(Vector2 at, Key button)
            {
                move(at);
                InputManager.PressKey(button);
            }

            void release(Key button) => InputManager.ReleaseKey(button);

            void tap(Vector2 at)
            {
                press(at, Key.Z);
                release(Key.Z);
            }

            void hit(string what)
            {
                InputManager.PressKey(keyOf(what));
                InputManager.ReleaseKey(keyOf(what));
            }

            Key keyOf(string what)
            {
                if (what != key)
                    return (Key)new TaikoRuleset().GetDefaultKeyBindings().First(b => b.GetAction<TaikoAction>() == (what == don ? TaikoAction.LeftCentre : TaikoAction.LeftRim)).KeyCombination.Keys.First();

                int columns = (Player.DrawableRuleset.Playfield as ManiaPlayfield)?.TotalColumns ?? 4;
                return (Key)new ManiaRuleset().GetDefaultKeyBindings(columns).First(b => b.GetAction<ManiaAction>() == ManiaAction.Key2).KeyCombination.Keys.First();
            }

            // Not where the cursor was: it was on it.
            float ballOfMark() => seenMark!.Value.dot != seenMark!.Value.ring ? float.NaN : Player.DrawableRuleset.Playfield.ScreenSpaceToGamefield(seenMark!.Value.ring).X;
        }

        private void mistakeSays(Ruleset ruleset, IEnumerable<HitObject> objects, Mod mod, string says, params (double at, Action act)[] script) => mistakeSays(ruleset, objects, new[] { mod }, says, script);

        /// <summary>
        /// Plays once as scripted, for the first rewind to say why it was. The song goes slowly just before each press.
        /// </summary>
        private void mistakeSays(Ruleset ruleset, IEnumerable<HitObject> objects, Mod[] mods, string says, params (double at, Action act)[] script)
        {
            int done = 0;
            var said = new List<string>();

            AddStep("watch for the mark", () => watchMark = true);
            play(ruleset, new Beatmap { Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4 }, HitObjects = objects.ToList() }, t =>
            {
                if (seenLead is { says: { Length: > 0 } now } && !said.Contains(now))
                    said.Add(now);

                // What went wrong can still be outside the screen as long as the game waits. Then it's said as it comes in.
                if (overlayValue("MissWordsShown") is (RectangleF _, string words) && !said.Contains(words))
                    said.Add(words);

                slowBefore(t, script.Skip(done).Select(s => s.at));

                while (done < script.Length && t >= script[done].at)
                    script[done++].act();
            }, mods, "rewind");
            AddAssert("everything was pressed", () => done, () => Is.EqualTo(script.Length));
            AddAssert("in the record", () => (string?)rewindLine()["says"], () => Is.EqualTo(says));
            AddUntilStep("on the screen", () => seenLead?.says == says || said.Contains(says));
        }

        /// <summary>
        /// A click next to a circle that was in time for it is a miss (2026-12-24: "for osu make it so if i click outside of a circle it counts as a miss"): another click on the circle, still
        /// in time, doesn't hit it any more. Short of it, that waits for the cursor to get there, as that tells what was wrong.
        /// </summary>
        [TestCase(true, 330, AimMiss.PAST, "too far")]
        [TestCase(true, 130, AimMiss.SHORT, "cursor too late")]
        [TestCase(false, 330, null, null)]
        public void TestAClickNextToACircleIsAMiss(bool counts, float x, string? kind, string? says)
        {
            Vector2 first = new Vector2(50, 200), place = new Vector2(230, 200);
            (double at, Vector2 to)[] firstTry = { (1000, first), (2480, new Vector2(x, 200)), (2560, place), (4500, first) };
            var toClick = firstTry.ToList();
            bool besideIt = false;

            play(new OsuRuleset(), new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4 },
                HitObjects = { new HitCircle { StartTime = 1000, Position = first }, new HitCircle { StartTime = 2500, Position = place }, new HitCircle { StartTime = 4500, Position = first } },
            }, t =>
            {
                if (wentBack(t) && besideIt)
                    toClick = new (double at, Vector2 to)[] { (1000, first), (2500, place), (4500, first) }.Where(c => c.at >= t).ToList();

                slowBefore(t, toClick.Select(c => c.at));

                while (toClick.Count > 0 && t >= toClick[0].at)
                {
                    clickAt(toClick[0].to);
                    besideIt |= toClick[0].to.X == x;
                    toClick.RemoveAt(0);
                }
            }, new Mod[] { new OsuModRewindOnMiss { RewindOnStrayPresses = { Value = counts } } }, "end");

            AddAssert(counts ? "one rewind" : "no rewind", () => linesOf(PracticeLog.FILENAME).Count(l => (string?)l["t"] == "rewind"), () => Is.EqualTo(counts ? 1 : 0));

            if (counts)
            {
                AddAssert("a miss of that circle", () => ((double?)rewindLine()["missed"], (string?)rewindLine()["cause"], (bool?)rewindLine()["rule"] == true), () => Is.EqualTo((2500d, MissCauses.AIM, false)));
                AddAssert("in the right way", () => ((string?)rewindLine()["aimKind"], (string?)rewindLine()["says"]), () => Is.EqualTo((kind, says)));
            }
        }

        /// <summary>
        /// Clicks that hit nothing but have something to do: the other button to hold a slider on with, and those around a spinner.
        /// </summary>
        [Test]
        public void TestClicksForSomethingAreFine()
        {
            Vector2 first = new Vector2(100, 200), second = new Vector2(300, 100), start = new Vector2(100, 300), last = new Vector2(400, 200);
            var buttons = new HashSet<Key>();
            int done = 0;

            Vector2 ball(double t) => start + new Vector2((float)Math.Clamp((t - 5000) / 1500, 0, 1) * 300, 0);

            (double at, Action act)[] script =
            {
                (1000, () => clickAt(first)), (3500, () => clickAt(second)),
                (5000, () => { InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(start)); down(Key.Z); }), (5700, () => { up(Key.Z); down(Key.X); }), (6480, () => up(Key.X)),
                (7850, () => clickAt(first)), (8150, () => clickAt(second)), (8450, () => clickAt(first)),
                (10000, () => clickAt(last)),
            };

            void down(Key key) { buttons.Add(key); InputManager.PressKey(key); }
            void up(Key key) { buttons.Remove(key); InputManager.ReleaseKey(key); }

            var map = new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4, ApproachRate = 0, SliderMultiplier = 1, SliderTickRate = 1 },
                HitObjects =
                {
                    new HitCircle { StartTime = 1000, Position = first }, new HitCircle { StartTime = 3500, Position = second },
                    new Slider { StartTime = 5000, Position = start, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(300, 0) }) },
                    // Too short to need any turns.
                    new Spinner { StartTime = 8000, EndTime = 8300 }, new HitCircle { StartTime = 10000, Position = last },
                },
            };
            // 100 a beat: the slider takes 1500 ms.
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 500 });

            play(new OsuRuleset(), map, t =>
            {
                slowBefore(t, script.Skip(done).Select(s => s.at));

                if (buttons.Count > 0)
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(ball(t)));

                while (done < script.Length && t >= script[done].at)
                    script[done++].act();
            }, new Mod[] { new OsuModRewindOnMiss() }, "end");

            AddAssert("everything was clicked", () => done, () => Is.EqualTo(script.Length));
            AddAssert("no rewind", () => linesOf(PracticeLog.FILENAME).Where(l => (string?)l["t"] == "rewind").Select(l => l.ToString()), () => Is.Empty);
        }

        /// <summary>
        /// What was reported: on a fast map the words were at the top of the screen, over another note, while the mistake was still above it (2026-12-24: "it says the mistake but its off
        /// screen"). They come in with its mark, level with it or under it, and next to what the notes move in.
        /// </summary>
        [TestCase("mania")]
        [TestCase("taiko")]
        [TestCase("catch", Description = "\"same for taiko and catch\"")]
        public void TestTheWordsComeWithTheMark(string mode)
        {
            bool taiko = mode == "taiko", catching = mode == "catch";
            const double pressed = 2500;
            ScheduledDelegate? watcher = null;
            bool waitedInSilence = false;
            var inPlay = new List<string>();
            var wrong = new List<string>();

            AddStep("notes pass fast", () => ((ManiaRulesetConfigManager)RulesetConfigs.GetConfigFor(new ManiaRuleset())!).SetValue(ManiaRulesetSetting.ScrollSpeed, 40d));
            AddStep("watch the words", () =>
            {
                var playerBefore = Player;
                watcher = Scheduler.AddDelayed(() => watch(playerBefore), 0, true);
            });

            void watch(TestPlayer? playerBefore)
            {
                if (Player == playerBefore || Player?.IsLoaded != true || overlayValue("MissMarkShown") is not (Vector2 _, Vector2 mark, float radius))
                    return;

                double time = Player.DrawableRuleset.FrameStableClock.CurrentTime;
                var words = (((RectangleF at, string)?)overlayValue("MissWordsShown"))?.at;
                var screen = Player.DrawableRuleset.ScreenSpaceDrawQuad.AABBFloat;

                if (Player.GameplayClockContainer.IsRunning)
                {
                    if (words is not { } at || time > pressed)
                        return;

                    // Where the notes are (in catch the fruit it's about), and how far from being level with the mark or right under it.
                    var notes = Player.DrawableRuleset.Playfield switch
                    {
                        ManiaPlayfield mania => mania.Stages[0].ScreenSpaceDrawQuad.AABBFloat,
                        TaikoPlayfield lane => lane.HitObjectContainer.ScreenSpaceDrawQuad.AABBFloat,
                        _ => new RectangleF(mark.X - radius, mark.Y, radius * 2, 1),
                    };
                    bool besideThem = taiko ? at.Top >= notes.Bottom - 1 : at.Right <= notes.Left + 1 || at.Left >= notes.Right - 1;
                    float off = taiko ? at.Centre.X - mark.X : at.Centre.Y - mark.Y;
                    bool nextToTheEdge = taiko ? mark.X > screen.Right - at.Width : mark.Y < screen.Top + at.Height;
                    string seen = $"at {time:0}: mark {mark}, words {at}, notes {notes}, screen {screen}";

                    if (!screen.Contains(mark) || !besideThem || Math.Abs(off) > 1 && !nextToTheEdge)
                        wrong.Add(seen);
                    else if (!nextToTheEdge)
                        inPlay.Add(seen);
                }
                else if (!screen.Contains(mark))
                    waitedInSilence |= words == null;
            }

            var times = new[] { 1000d, 1300, 1600, 1900, 2200, 5000 };
            var toPress = catching ? new List<double>() : times[..5].Append(pressed).ToList();
            bool extraDone = false;

            void hit()
            {
                var key = taiko ? new TaikoRuleset().GetDefaultKeyBindings().First(b => b.GetAction<TaikoAction>() == TaikoAction.LeftCentre)
                    : new ManiaRuleset().GetDefaultKeyBindings(((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns).First(b => b.GetAction<ManiaAction>() == ManiaAction.Key2);
                InputManager.PressKey((Key)key.KeyCombination.Keys.First());
                InputManager.ReleaseKey((Key)key.KeyCombination.Keys.First());
            }

            var map = new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4, ApproachRate = 10 },
                // In catch one far from the catcher, which stays where it is.
                HitObjects = catching ? times.Append(pressed).Order().Select(t => (HitObject)new Fruit { StartTime = t, X = t == pressed ? 60 : 256 }).ToList()
                    : times.Select(t => taiko ? new Hit { StartTime = t } : (HitObject)new Note { StartTime = t, Column = 1 }).ToList(),
            };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 150 });

            play(taiko ? new TaikoRuleset() : catching ? new CatchRuleset() : new ManiaRuleset(), map, t =>
            {
                if (catching)
                    return;

                // The notes again after the rewind, but not the extra press.
                if (wentBack(t))
                    toPress = times[..5].Where(note => note >= t).Concat(extraDone ? Array.Empty<double>() : new[] { pressed }).ToList();

                slowBefore(t, toPress);

                while (toPress.Count > 0 && t >= toPress[0])
                {
                    extraDone |= toPress[0] == pressed;
                    toPress.RemoveAt(0);
                    hit();
                }
            }, new Mod[] { taiko ? new TaikoModRewindOnMiss() : catching ? new CatchModRewindOnMiss() : new ManiaModRewindOnMiss() }, "rewind");

            AddAssert("rewound for the mistake", () => (string?)rewindLine()["says"], () => Is.EqualTo(catching ? "too short" : "extra press"));
            AddUntilStep("nothing is said while its mark is outside", () => waitedInSilence);
            AddUntilStep("it's said once the mark is there", () => inPlay.Count, () => Is.GreaterThan(3));
            AddAssert("always with it, and beside the notes", () => wrong, () => Is.Empty);
            AddStep("stop watching", () =>
            {
                watcher?.Cancel();
                ((ManiaRulesetConfigManager)RulesetConfigs.GetConfigFor(new ManiaRuleset())!).SetValue(ManiaRulesetSetting.ScrollSpeed, 8d);
            });
        }

        /// <summary>
        /// On a fast map the notes before the missed one are still outside the screen while the rewind waits, and what's said about them was gone once it played (2026-12-25: "the early late things
        /// disapear but are outside of what i can see", "same problem for taiko"). It comes in with its note, and goes when that's played.
        /// </summary>
        [TestCase("mania")]
        [TestCase("taiko")]
        public void TestLateComesInWithItsNote(string mode)
        {
            bool taiko = mode == "taiko";
            const double last_hit = 2200, late = 70;
            var notes = new[] { 1000d, 1300, 1600, 1900, last_hit, 2500, 5000 };
            var toPress = new List<double>();
            var cameIn = new List<float>();
            bool wasOutside = false, stayed = false;
            ScheduledDelegate? watcher = null;

            AddStep("notes pass fast", () => ((ManiaRulesetConfigManager)RulesetConfigs.GetConfigFor(new ManiaRuleset())!).SetValue(ManiaRulesetSetting.ScrollSpeed, 40d));
            AddStep("watch what's said", () =>
            {
                toPress = notes[..5].ToList();
                var playerBefore = Player;
                watcher = Scheduler.AddDelayed(() => watch(playerBefore), 0, true);
            });

            void watch(TestPlayer? playerBefore)
            {
                if (Player == playerBefore || Player?.IsLoaded != true || Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds != 1)
                    return;

                var lanes = Player.DrawableRuleset.Playfield is ManiaPlayfield mania
                    ? mania.Stages[0].ScreenSpaceDrawQuad.AABBFloat
                    : ((TaikoPlayfield)Player.DrawableRuleset.Playfield).HitObjectContainer.ScreenSpaceDrawQuad.AABBFloat;
                var said = (((Vector2[] way, (Vector2 dot, string text)[] signs, string says)?)overlayValue("LeadUpShown"))?.signs.Where(s => s.text == "late").ToArray() ?? Array.Empty<(Vector2 dot, string text)>();
                double time = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                if (!Player.GameplayClockContainer.IsRunning)
                    wasOutside |= said.Length > 0 && said.Any(s => !lanes.Contains(s.dot));
                // Those before it have been played by then.
                else if (time < last_hit && time > last_hit - 220)
                    cameIn.AddRange(said.TakeLast(1).Where(s => lanes.Contains(s.dot)).Select(s => taiko ? s.dot.X : s.dot.Y));
                else if (time > last_hit + 200 && time < 2500)
                    stayed |= said.Length > 0;
            }

            var map = new Beatmap
            {
                Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = 4 },
                HitObjects = notes.Select(t => taiko ? new Hit { StartTime = t } : (HitObject)new Note { StartTime = t, Column = 1 }).ToList(),
            };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 150 });

            play(taiko ? new TaikoRuleset() : new ManiaRuleset(), map, t =>
            {
                if (wentBack(t))
                    toPress = notes[..5].Where(note => note >= t).ToList();

                // Slowly while it comes in as well.
                slowBefore(t, toPress.Select(note => note + late).Concat(new[] { last_hit - 100, last_hit }));

                while (toPress.Count > 0 && t >= toPress[0] + late)
                {
                    toPress.RemoveAt(0);
                    var key = taiko ? new TaikoRuleset().GetDefaultKeyBindings().First(b => b.GetAction<TaikoAction>() == TaikoAction.LeftCentre)
                        : new ManiaRuleset().GetDefaultKeyBindings(((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns).First(b => b.GetAction<ManiaAction>() == ManiaAction.Key2);
                    InputManager.PressKey((Key)key.KeyCombination.Keys.First());
                    InputManager.ReleaseKey((Key)key.KeyCombination.Keys.First());
                }
            }, new Mod[] { taiko ? new TaikoModRewindOnMiss() : new ManiaModRewindOnMiss() }, "rewind");

            AddUntilStep("it was outside while the rewind waited", () => wasOutside);
            AddUntilStep("it came in with its note", () => cameIn.Count, () => Is.GreaterThan(3));
            AddAssert("moving with it", () => cameIn.Max() - cameIn.Min(), () => Is.GreaterThan(20));
            AddUntilStep("missed again", () => Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds, () => Is.GreaterThan(1));
            AddAssert("it was gone once that was played", () => stayed, () => Is.False);
            AddStep("stop watching", () =>
            {
                watcher?.Cancel();
                ((ManiaRulesetConfigManager)RulesetConfigs.GetConfigFor(new ManiaRuleset())!).SetValue(ManiaRulesetSetting.ScrollSpeed, 8d);
            });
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
                if (wentBack(t))
                    pressedFor.RemoveWhere(note => note >= t);
                last = t;

                if (seenMark is { } seen && seen.dot.X >= seen.ring.X - 10)
                    seenMark = null;

                if (seenMark != null)
                {
                    slowBefore(t, Array.Empty<double>());
                    return;
                }

                // Past the Ok window, inside the miss window. A slow frame can make that a hit, so there are a few to try.
                slowBefore(t, early.Where(note => !pressedFor.Contains(note)).Select(note => note - ok));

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
            AddAssert("says so", () => seenLead?.says, () => Is.EqualTo("too short"));
            AddAssert("with the catcher's way, up to the fruit", () =>
            {
                var way = seenLead!.Value.way;
                return way.Length > 2 && Math.Abs(way[0].Y - way[^1].Y) > 20 && way.All(p => Math.Abs(p.X - seenMark!.Value.dot.X) < 5);
            });
            AddUntilStep("that's in the record too", () => leadLine()["way"]!.Count(), () => Is.GreaterThan(10));
        }

        /// <summary>
        /// Plays the song slowly just before presses that have to be exact to a few milliseconds: on a busy computer a frame can skip 60 of them.
        /// </summary>
        private void slowBefore(double t, IEnumerable<double> presses) =>
            ((MasterGameplayClockContainer)Player.GameplayClockContainer).UserPlaybackRate.Value = presses.Any(press => t > press - 150 && t < press) ? 0.1 : 1;

        private double lastSeen, backBy;

        /// <summary>
        /// Whether a rewind has gone back to a time, for a test's player to press again what comes after it. It goes back in many small steps.
        /// </summary>
        private bool wentBack(double t)
        {
            backBy = t < lastSeen ? backBy + lastSeen - t : t > lastSeen ? 0 : backBy;
            lastSeen = t;
            return backBy > 100;
        }

        /// <summary>
        /// The first rewind with a press to say how far off it was: a skipped press may have caused one before it.
        /// </summary>
        private JObject? timedLine() => linesOf(PracticeLog.FILENAME).FirstOrDefault(l => (string?)l["t"] == "rewind" && l["offBy"]?.Type is JTokenType.Float or JTokenType.Integer);

        private JObject rewindLine() => linesOf(PracticeLog.FILENAME).First(l => (string?)l["t"] == "rewind");

        private (Vector2 dot, Vector2 ring, float radius)? markShown() => ((Vector2 dot, Vector2 ring, float radius)?)overlayValue("MissMarkShown");

        private object? overlayValue(string name)
        {
            var overlay = Player.ChildrenOfType<CompositeDrawable>().FirstOrDefault(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal));
            return overlay?.GetType().GetProperty(name)!.GetValue(overlay);
        }

        private JObject leadLine() => linesOf(PracticeLog.LEAD_FILENAME).Last();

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

                    if (watchMark && Player.IsLoaded)
                        seenLead = ((Vector2[], (Vector2, string)[], string)?)overlayValue("LeadUpShown") ?? seenLead;

                    // Not a mark of a note that wasn't pressed, which a slow frame can cause.
                    if (watchMark && (seenMark is not { } seen || seen.dot == seen.ring) && Player.IsLoaded)
                        seenMark = markShown();

                    if (watchMark && firstSaid == null && seenMark is { } first && first.dot != first.ring && Player.IsLoaded && seenLead is { says: { Length: > 0 } said })
                        firstSaid = (said, (((double noteTime, Vector2 dot, Vector2 ring)[]?)overlayValue("MissMarksShown"))?.Select(m => m.noteTime).FirstOrDefault() ?? 0);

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
