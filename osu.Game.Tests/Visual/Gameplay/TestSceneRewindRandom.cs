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
using osu.Game.Input.Bindings;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Catch.UI;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Taiko;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osuTK;
using osuTK.Input;

namespace osu.Game.Tests.Visual.Gameplay
{
    /// <summary>
    /// Rewind Random in play: "make a mod that its just for thouse 2 that it rewinds but its like random so it shift its positions after every rewind" (2026-12-24).
    /// </summary>
    public partial class TestSceneRewindRandom : PlayerTestScene
    {
        private const int count = 12;

        /// <summary>
        /// The note the test's player gets wrong.
        /// </summary>
        private const int missed = 7;

        private Ruleset playing = new OsuRuleset();
        private IBeatmap? map;
        private ScheduledDelegate? presses;

        private readonly HashSet<HitObject> done = new HashSet<HitObject>();
        private readonly List<object[]> layouts = new List<object[]>();

        /// <summary>
        /// The rewinds that showed a mark on their way back.
        /// </summary>
        private readonly HashSet<int> marked = new HashSet<int>();

        private bool markedInPlay;
        private double last, furthest;
        private bool back;

        protected override Ruleset CreatePlayerRuleset() => playing;

        protected override bool HasCustomSteps => true;

        protected override IBeatmap CreateBeatmap(RulesetInfo ruleset) => map ?? base.CreateBeatmap(ruleset);

        [TearDownSteps]
        public void StopPressing() => AddStep("stop pressing", () => presses?.Cancel());

        [TestCase("osu")]
        [TestCase("mania")]
        [TestCase("taiko")]
        [TestCase("catch")]
        public void TestNotesMoveAfterEveryRewind(string mode)
        {
            Mod rewind = mode switch
            {
                "osu" => new OsuModRewindOnMiss(),
                "mania" => new ManiaModRewindOnMiss(),
                "taiko" => new TaikoModRewindOnMiss(),
                _ => new CatchModRewindOnMiss(),
            };

            play(mode, new[] { rewind, randomFor(mode) }, 3);

            AddUntilStep("played to the end, hitting everything where it is", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("rewound three times", () => layouts.Count, () => Is.EqualTo(4));

            AddAssert("somewhere else each time", () => Enumerable.Range(1, layouts.Count - 1).Select(i => layouts[i].Zip(layouts[i - 1]).Count(p => !same(p.First, p.Second))), () => Is.All.GreaterThanOrEqualTo(2));
            AddAssert("the missed one too", () => layouts.Select(l => l[missed]).Distinct().Count(), () => Is.GreaterThanOrEqualTo(2));
            AddAssert("notes not reached yet stay", () => layouts.SelectMany(l => l.Skip(missed + 1).Zip(layouts[0].Skip(missed + 1))).All(p => same(p.First, p.Second)));
            AddAssert("and those before the rewind", () => layouts.SelectMany(l => l.Take(2).Zip(layouts[0].Take(2))).All(p => same(p.First, p.Second)));

            // "make it so it dosent show the visual indicators for misses while im playing just when its rewinding cause the thing its not in that place anymore" (2026-12-24).
            AddAssert("every mistake is shown while it goes back", () => marked.Count, () => Is.EqualTo(3));

            // "make it so it gets data from random rewind mod" (2026-12-24).
            AddUntilStep("the record says where notes moved", () => movedLines().Length, () => Is.EqualTo(3));
            AddAssert("the missed one was among them", () => movedLines().All(l => (double)l["from"]! <= 1000 + 500 * missed && (double)l["to"]! >= 1000 + 500 * missed && (int)l["notes"]! > 1));
            AddAssert("but not where it's played again", () => markedInPlay, () => Is.False);
        }

        /// <summary>
        /// At a stuck spot a clean pass is a rewind too, and they move after that as well.
        /// </summary>
        [Test]
        public void TestNotesMoveAfterACleanPass()
        {
            play("osu", new[] { new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 } }, randomFor("osu") }, 2);

            AddUntilStep("repeated after clean passes", () => layouts.Count, () => Is.GreaterThanOrEqualTo(5));
            AddAssert("somewhere else each time", () => Enumerable.Range(1, layouts.Count - 1).Select(i => layouts[i].Zip(layouts[i - 1]).Count(p => !same(p.First, p.Second))), () => Is.All.GreaterThanOrEqualTo(2));
            AddAssert("notes not reached yet stay", () => layouts.SelectMany(l => l.Skip(missed + 1).Zip(layouts[0].Skip(missed + 1))).All(p => same(p.First, p.Second)));
        }

        /// <summary>
        /// "sometimes after a rewind it shows visual indicators of a rewind before the rewind" (2026-12-24): going back after a clean pass showed the mistake from before it.
        /// </summary>
        [Test]
        public void TestNoOldMistakeAfterACleanPass()
        {
            play("osu", new Mod[] { new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 } } }, 2);

            AddUntilStep("repeated after clean passes", () => layouts.Count, () => Is.GreaterThanOrEqualTo(5));
            AddAssert("only the mistakes were shown", () => marked.Order(), () => Is.EqualTo(new[] { 1, 2 }));
        }

        /// <summary>
        /// Without it nothing moves.
        /// </summary>
        [Test]
        public void TestNothingMovesWithoutIt()
        {
            play("osu", new Mod[] { new OsuModRewindOnMiss() }, 2);

            AddUntilStep("rewound twice", () => layouts.Count, () => Is.EqualTo(3));
            AddAssert("all the same", () => layouts.All(l => l.SequenceEqual(layouts[0])));
        }

        private static Mod randomFor(string mode) => mode switch
        {
            "osu" => new OsuModRewindRandom(),
            "mania" => new ManiaModRewindRandom(),
            "taiko" => new TaikoModRewindRandom(),
            _ => new CatchModRewindRandom(),
        };

        private static object placeOf(HitObject note) => note switch
        {
            Slider slider => (slider.Position, slider.EndPosition),
            OsuHitObject circle => circle.Position,
            ManiaHitObject inColumn => inColumn.Column,
            Hit hit => hit.Type,
            CatchHitObject fruit => fruit.EffectiveX,
            _ => throw new ArgumentOutOfRangeException(nameof(note)),
        };

        private HitObject[] notes => Player.GameplayState.Beatmap.HitObjects.OrderBy(o => o.StartTime).ToArray();

        /// <summary>
        /// Plays a map, hitting every note where it is, but one of them wrong the first few times.
        /// </summary>
        private void play(string mode, Mod[] mods, int misses)
        {
            AddStep($"play {mode}", () =>
            {
                done.Clear();
                layouts.Clear();
                marked.Clear();
                markedInPlay = false;
                last = furthest = double.NegativeInfinity;
                back = false;

                playing = mode switch
                {
                    "osu" => new OsuRuleset(),
                    "mania" => new ManiaRuleset(),
                    "taiko" => new TaikoRuleset(),
                    _ => new CatchRuleset(),
                };

                var objects = Enumerable.Range(0, count).Select(i => noteFor(mode, i, 1000 + 500 * i)).ToList();

                map = mode == "mania"
                    ? new ManiaBeatmap(new StageDefinition(7)) { HitObjects = objects.Cast<ManiaHitObject>().ToList() }
                    : new Beatmap { HitObjects = objects };

                map.Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = mode == "mania" ? 7 : 4, ApproachRate = 5, SliderMultiplier = 1 };
                map.BeatmapInfo.Ruleset = playing.RulesetInfo;

                LoadPlayer(mods);
            });

            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);

            AddStep("press as scripted", () =>
            {
                presses?.Cancel();
                var player = Player;
                layouts.Add(notes.Select(placeOf).ToArray());

                presses = Scheduler.AddDelayed(() =>
                {
                    if (Player != player)
                        return;

                    double now = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                    if (Player.GameplayClockContainer?.IsRunning == true)
                        frame(mode, now, misses);
                    // It goes back without the song running.
                    else if (now < last - 100 && markShown())
                        marked.Add(layouts.Count);
                }, 0, true);
            });
        }

        private static HitObject noteFor(string mode, int index, double time)
        {
            switch (mode)
            {
                case "osu":
                    Vector2 at = new Vector2(index % 2 == 0 ? 120 : 300, 60 + 70 * (index / 2 % 4));

                    return index == 6
                        ? new Slider { StartTime = time, Position = at, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(20, 0) }) }
                        : new HitCircle { StartTime = time, Position = at };

                case "mania":
                    return index == 6 ? new HoldNote { StartTime = time, Duration = 200, Column = 3 } : new Note { StartTime = time, Column = index * 3 % 7 };

                case "taiko":
                    return new Hit { StartTime = time, Type = index % 3 == 0 ? HitType.Rim : HitType.Centre };

                default:
                    return new Fruit { StartTime = time, X = 100 + 80 * (index * 2 % 5) };
            }
        }

        private void frame(string mode, double t, int misses)
        {
            // It goes back in many small steps, and by more than any single frame could.
            if (t < last - 0.001)
            {
                if (!back && furthest - t > 100)
                {
                    back = true;
                    release();
                }
            }
            else if (t > last && back)
            {
                // On its way again, with everything where it's going to be.
                back = false;
                furthest = t;
                done.RemoveWhere(o => o.StartTime > t);
                layouts.Add(notes.Select(placeOf).ToArray());
            }

            markedInPlay |= !back && markShown();
            last = t;
            furthest = Math.Max(furthest, t);

            if (back)
                return;

            int tried = layouts.Count - 1;
            var next = notes.FirstOrDefault(o => o.GetEndTime() >= t - 150 && !(done.Contains(o) && o.GetEndTime() <= t));

            if (next == null)
            {
                if (t >= heldUntil)
                    release();

                return;
            }

            bool wrong = Array.IndexOf(notes, next) == missed && tried < misses;

            switch (next)
            {
                case OsuHitObject note:
                    Vector2 at = note.StackedPosition + (note is Slider slider && t > slider.StartTime ? slider.CurvePositionAt(Math.Min(1, (t - slider.StartTime) / slider.Duration)) : Vector2.Zero);

                    // Next to it, on the side it comes from.
                    if (wrong)
                        at += new Vector2(0, (float)note.Radius * 1.5f) * (at.Y > 192 ? -1 : 1);

                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(at));
                    press(next, t, Key.Z);
                    break;

                case ManiaHitObject note:
                    int column = wrong ? (note.Column + 1) % 7 : note.Column;
                    press(next, t, keyOf(new ManiaRuleset().GetDefaultKeyBindings(((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns), ManiaAction.Key1 + column));
                    break;

                case Hit note:
                    press(next, t, keyOf(new TaikoRuleset().GetDefaultKeyBindings(), note.Type == HitType.Rim != wrong ? TaikoAction.LeftRim : TaikoAction.LeftCentre));
                    break;

                case CatchHitObject note:
                    Player.ChildrenOfType<CatcherArea>().Single().SetCatcherPosition(wrong ? note.EffectiveX > 256 ? 0 : 512 : note.EffectiveX);

                    if (t >= note.StartTime + 20)
                        done.Add(note);

                    break;
            }
        }

        private Key? held;
        private double heldUntil;

        private void press(HitObject note, double t, Key key)
        {
            if (t >= heldUntil)
                release();

            if (t < note.StartTime || !done.Add(note))
                return;

            release();
            InputManager.PressKey(key);
            held = key;
            heldUntil = note.GetEndTime() + 30;
        }

        private void release()
        {
            if (held is Key down)
                InputManager.ReleaseKey(down);

            held = null;
        }

        private static Key keyOf<T>(IEnumerable<KeyBinding> bindings, T action) where T : struct
            => (Key)bindings.First(b => EqualityComparer<T>.Default.Equals(b.GetAction<T>(), action)).KeyCombination.Keys.First();

        private static bool same(object a, object b) => EqualityComparer<object>.Default.Equals(a, b);

        private JObject[] movedLines()
        {
            try
            {
                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToList();
                    string? id = (string?)lines.LastOrDefault(l => (string?)l["t"] == "play")?["id"];
                    return lines.Where(l => (string?)l["id"] == id && (string?)l["t"] == "moved").ToArray();
                }
            }
            catch (IOException)
            {
                // Being written to right now.
                return Array.Empty<JObject>();
            }
        }

        private bool markShown()
        {
            var overlay = Player.ChildrenOfType<CompositeDrawable>().First(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal));

            return overlay.GetType().GetProperty("MissMarksShown")!.GetValue(overlay) is (double noteTime, Vector2 dot, Vector2 ring)[] { Length: > 0 };
        }
    }
}
