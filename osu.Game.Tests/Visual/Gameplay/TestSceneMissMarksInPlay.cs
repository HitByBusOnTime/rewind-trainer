// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Input.Bindings;
using osu.Framework.Logging;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Catch.UI;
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
using osu.Game.Rulesets.Taiko;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Screens.Play;
using osuTK;
using osuTK.Input;

namespace osu.Game.Tests.Visual.Gameplay
{
    /// <summary>
    /// Whole plays by someone who makes every kind of mistake: each rewind has to show one mark, of that mistake, where its note is, with its words on the screen
    /// (2026-12-29: "see if the visual miss indicators work corectly every time").
    /// </summary>
    public partial class TestSceneMissMarksInPlay : PlayerTestScene
    {
        private const int rewinds_wanted = 24;

        private Ruleset playing = new OsuRuleset();
        private IBeatmap? map;
        private ScheduledDelegate? everyFrame;

        protected override Ruleset CreatePlayerRuleset() => playing;

        protected override bool HasCustomSteps => true;

        protected override IBeatmap CreateBeatmap(RulesetInfo ruleset) => map ?? base.CreateBeatmap(ruleset);

        /// <summary>
        /// What was on the screen for one rewind.
        /// </summary>
        private class Seen
        {
            /// <summary>
            /// As the pause ended.
            /// </summary>
            public (double noteTime, Vector2 dot, Vector2 ring)[] Marks = Array.Empty<(double, Vector2, Vector2)>();

            public string? Words;
            public bool InTheScreen;
            public float Hidden;
            public Vector2? Note;

            /// <summary>
            /// After the pause, as notes that scroll come in only then.
            /// </summary>
            public readonly HashSet<string> WordsInPlay = new HashSet<string>();

            public bool CameIn;
            public int Most;
            public double ShownUntil = double.NegativeInfinity;
            public RectangleF? CutOff;
            public double LastAt = double.NegativeInfinity;
            public float LastAlpha;
        }

        private readonly List<Seen> seen = new List<Seen>();

        private Random random = new Random(1);
        private readonly Dictionary<double, (string how, bool done)> plans = new Dictionary<double, (string, bool)>();
        private readonly HashSet<double> triedBefore = new HashSet<double>();
        private readonly HashSet<Key> down = new HashSet<Key>();
        private double lastTime;
        private bool wasRunning;

        [TearDownSteps]
        public void StopPlaying() => AddStep("stop playing", () =>
        {
            everyFrame?.Cancel();
            letGo();
        });

        [TestCase("osu", false, TestName = "MarksInOsu")]
        [TestCase("osu", true, TestName = "MarksMovedInOsu")]
        [TestCase("osu strict", false, TestName = "MarksInOsuStrict")]
        [TestCase("mania", false, TestName = "MarksInMania")]
        [TestCase("mania", true, TestName = "MarksMovedInMania")]
        [TestCase("taiko", false, TestName = "MarksInTaiko")]
        [TestCase("taiko", true, TestName = "MarksMovedInTaiko")]
        [TestCase("catch", false, TestName = "MarksInCatch")]
        [TestCase("catch", true, TestName = "MarksMovedInCatch")]
        public void TestEveryRewindShowsItsMistake(string mode, bool moves)
        {
            AddUntilStep("nothing recorded", () =>
            {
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
            AddStep($"play {mode}", () =>
            {
                seen.Clear();
                plans.Clear();
                triedBefore.Clear();
                random = new Random(2);
                lastTime = 0;
                wasRunning = false;

                playing = mode switch { "mania" => new ManiaRuleset(), "taiko" => new TaikoRuleset(), "catch" => new CatchRuleset(), _ => new OsuRuleset() };
                map = mapOf(mode);
                Mod rewind = mode switch
                {
                    "mania" => moves ? new ManiaModRewindRandom() : new ManiaModRewindOnMiss(),
                    "taiko" => moves ? new TaikoModRewindRandom() : new TaikoModRewindOnMiss(),
                    "catch" => moves ? new CatchModRewindRandom() : new CatchModRewindOnMiss(),
                    _ => moves ? new OsuModRewindRandom() : new OsuModRewindOnMiss(),
                };
                var mods = new List<Mod> { rewind };
                // It only moves the notes, and needs another one to rewind.
                if (moves)
                    mods.Insert(0, mode switch { "mania" => new ManiaModRewindOnMiss(), "taiko" => new TaikoModRewindOnMiss(), "catch" => new CatchModRewindOnMiss(), _ => new OsuModRewindOnMiss() });
                if (mode == "osu strict")
                    mods.Add(new OsuModStrictTracking());
                LoadPlayer(mods.ToArray());
            });
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddStep("play badly", () =>
            {
                var player = Player;
                ((MasterGameplayClockContainer)player.GameplayClockContainer).UserPlaybackRate.Value = 0.5;
                everyFrame?.Cancel();
                everyFrame = Scheduler.AddDelayed(() =>
                {
                    if (Player == player && player.IsLoaded)
                        frame(mode);
                }, 0, true);
            });

            for (int i = 1; i <= 8; i++)
            {
                int wanted = rewinds_wanted * i / 8;
                AddUntilStep($"{wanted} rewinds or the end", () => seen.Count > wanted || Player.GameplayState.HasCompleted);
            }

            AddStep("stop", () => everyFrame?.Cancel());
            AddAssert("enough of them", () => rewindLines().Count, () => Is.GreaterThanOrEqualTo(8));
            AddAssert("each one shown as it should be", () => string.Join("\n", wrong(mode, moves)), () => Is.Empty);
        }

        private static IBeatmap mapOf(string mode)
        {
            var beatmap = new Beatmap { Difficulty = new BeatmapDifficulty { OverallDifficulty = 5, CircleSize = 4, ApproachRate = 8, SliderMultiplier = 1, SliderTickRate = 1 } };
            beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 400 });
            var places = new Random(5);
            double time = 1500;

            for (int i = 0; i < 60; i++)
            {
                bool isLong = i % 4 == 3;

                HitObject note = mode switch
                {
                    "mania" => isLong ? new HoldNote { Column = places.Next(4), Duration = 500 } : new Note { Column = places.Next(4) },
                    "taiko" => new Hit { Type = places.Next(2) == 0 ? HitType.Centre : HitType.Rim },
                    "catch" => new Fruit { X = places.Next(60, 450) },
                    // Not over each other: those hide the mark, which has a test of its own.
                    _ => isLong ? new Slider { Position = new Vector2(60 + i % 3 * 140, 60 + i % 2 * 230), Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(150, 0) }) }
                        : new HitCircle { Position = new Vector2(60 + i % 5 * 95, 60 + places.Next(3) * 115) },
                };
                note.StartTime = time;
                beatmap.HitObjects.Add(note);
                time += isLong ? 1200 : 450;
            }

            return beatmap;
        }

        private void frame(string mode)
        {
            double t = Player.DrawableRuleset.FrameStableClock.CurrentTime;
            bool runs = Player.GameplayClockContainer.IsRunning;
            watch(t, runs);

            if (!runs)
            {
                letGo();
                return;
            }

            if (t < lastTime - 1)
            {
                foreach (double note in plans.Keys.Where(n => n >= t - 1).ToArray())
                {
                    if (plans[note].done)
                        triedBefore.Add(note);
                    plans.Remove(note);
                }
            }

            lastTime = t;

            switch (mode)
            {
                case "mania":
                    playMania(t);
                    break;

                case "taiko":
                    playTaiko(t);
                    break;

                case "catch":
                    playCatch(t);
                    break;

                default:
                    playOsu(t);
                    break;
            }
        }

        private void watch(double t, bool runs)
        {
            var marks = ((double noteTime, Vector2 dot, Vector2 ring)[]?)value("MissMarksShown") ?? Array.Empty<(double, Vector2, Vector2)>();
            var words = ((RectangleF at, string words)?)value("MissWordsShown");
            var screen = Player.DrawableRuleset.ScreenSpaceDrawQuad.AABBFloat;

            if (!runs && wasRunning && !Player.GameplayState.HasCompleted)
                seen.Add(new Seen());

            wasRunning = runs;

            if (seen.LastOrDefault() is not { } now)
                return;

            now.Most = Math.Max(now.Most, marks.Length);

            if (words is { } said && !screen.Inflate(1).Contains(said.at))
                now.CutOff = said.at;

            if (!runs)
            {
                now.Marks = marks;
                now.Words = words?.words;
                now.InTheScreen = marks.Length > 0 && screen.Contains(marks[0].ring);
                now.Hidden = (float?)value("MissMarkHidden") ?? 0;
                now.Note = marks.Length > 0 && Player.GameplayState.Beatmap.HitObjects.FirstOrDefault(o => Math.Abs(o.StartTime - marks[0].noteTime) < 1) is HitCircle circle
                    ? Player.DrawableRuleset.Playfield.GamefieldToScreenSpace(circle.StackedPosition)
                    : null;
                return;
            }

            if (words is { } later)
                now.WordsInPlay.Add(later.words);

            if (marks.Length > 0)
            {
                now.CameIn |= screen.Contains(marks[0].ring);

                // The next mistake's is there a frame before that rewind starts. On its way out is as good as gone: that takes real time, and the song goes much faster here.
                float alpha = Player.ChildrenOfType<MissMarkDisplay>().Single().Alpha;

                if (now.Marks.Length == 1 && marks[0].noteTime == now.Marks[0].noteTime && t > now.LastAt)
                {
                    if (alpha >= now.LastAlpha)
                        now.ShownUntil = t;

                    now.LastAt = t;
                    now.LastAlpha = alpha;
                }
            }
        }

        private List<string> wrong(string mode, bool moves)
        {
            var lines = rewindLines(true);
            var problems = new List<string>();

            for (int i = 0; i < Math.Min(lines.Count, seen.Count - 1); i++)
            {
                var shown = seen[i];

                // Gone back without a mistake, for the map's own way into the note.
                if ((string?)lines[i]["t"] == "mapsWay")
                {
                    if (shown.Marks.Length > 0)
                        problems.Add($"{i + 1}. at {lines[i]["from"]}: a mark without a mistake");
                    continue;
                }

                string? says = (string?)lines[i]["says"];
                int times = (int?)lines[i]["times"] ?? 1;
                string? words = times > 1 ? $"{says} ×{times}" : says;
                double about = (double?)lines[i]["marked"] ?? (double)lines[i]["missed"]!;
                bool nothingThere = says?.StartsWith("extra", StringComparison.Ordinal) == true;
                string which = $"{i + 1}. at {lines[i]["from"]} for {about}, \"{words}\": ";

                if (says == null)
                    problems.Add(which + "no words in the record");
                else if (shown.Words != words && !(shown.Words == null && (shown.WordsInPlay.Contains(words!) || !shown.InTheScreen && !shown.CameIn)))
                    problems.Add(which + $"said \"{shown.Words}\", then \"{string.Join("\", \"", shown.WordsInPlay)}\"{(shown.InTheScreen ? string.Empty : ", not in the screen")}, hidden {shown.Hidden}");

                if (shown.Marks.Length != 1 && shown.Hidden == 0)
                    problems.Add(which + $"{shown.Marks.Length} marks as it goes on");
                if (shown.Most > 1)
                    problems.Add(which + $"{shown.Most} marks at once");
                if (shown.CutOff is { } cut)
                    problems.Add(which + $"words outside the screen, {cut}");
                if (shown.Marks.Length == 1 && !nothingThere && Math.Abs(shown.Marks[0].noteTime - about) > 1 && lines[i]["aimSlider"] == null && says != "let go too early" && says != "left the slider")
                    problems.Add(which + $"marks the note at {shown.Marks[0].noteTime}");
                // In the others it's a mark of a time and a lane, wherever that is now.
                if (mode.StartsWith("osu", StringComparison.Ordinal) && !nothingThere && shown.Note is Vector2 note && shown.Marks.Length == 1 && says is not ("let go too early" or "left the slider")
                    && Vector2.Distance(note, shown.Marks[0].ring) > 3)
                    problems.Add(which + $"the ring is at {shown.Marks[0].ring}, its note at {note}");
                if (shown.ShownUntil > about + 1000)
                    problems.Add(which + $"still there at {shown.ShownUntil:0}");
            }

            Logger.Log($"[marks] {mode}{(moves ? ", moved" : string.Empty)}: {lines.Count} rewinds, {string.Join(", ", lines.GroupBy(l => (string?)l["says"]).Select(g => $"{g.Count()} {g.Key ?? "without a mistake"}"))}");
            return problems;
        }

        /// <summary>
        /// What the player does at a note this time: something wrong nearly half of the times it's new, and seldom after that, to get on.
        /// </summary>
        private string planFor(double note, params string[] mistakes)
        {
            if (!plans.TryGetValue(note, out var plan))
                plans[note] = plan = (random.NextDouble() < (triedBefore.Contains(note) ? 0.15 : 0.45) ? mistakes[random.Next(mistakes.Length)] : "right", false);

            return plan.how;
        }

        private bool isDone(double note) => plans.TryGetValue(note, out var plan) && plan.done;

        private void setDone(double note) => plans[note] = (plans[note].how, true);

        private void playOsu(double t)
        {
            var playfield = Player.DrawableRuleset.Playfield;

            // One that's held goes on until its end.
            if (Player.GameplayState.Beatmap.HitObjects.OfType<Slider>().FirstOrDefault(s => isDone(s.StartTime) && t < s.EndTime + 20) is Slider held && down.Contains(Key.Z))
            {
                string how = plans[held.StartTime].how;
                double share = Math.Clamp((t - held.StartTime) / held.Duration, 0, 1);

                if (t >= held.EndTime || how == "let go" && share > 0.4)
                    letGo();
                else if (how != "leave" || share < 0.3)
                    move(held.StackedPositionAt(share));
                else
                    // Behind it, just enough, as a hand is.
                    move(held.StackedPositionAt(Math.Max(0, share - (share - 0.3) * 2)) + new Vector2(0, 1));

                return;
            }

            letGo();

            if (Player.GameplayState.Beatmap.HitObjects.OfType<OsuHitObject>().FirstOrDefault(o => !isDone(o.StartTime)) is not { } next)
                return;

            string plan = next is Slider ? planFor(next.StartTime, "let go", "leave", "none", "early") : planFor(next.StartTime, "none", "early", "late", "short", "past", "away");
            Vector2 aim = next.StackedPosition + plan switch
            {
                "short" => new Vector2(-55, 0),
                "past" => new Vector2(60, 0),
                "none" => new Vector2(-10, 5),
                _ => new Vector2(3, 2),
            };

            if (t > next.StartTime - 200)
                move(aim);

            if (t < next.StartTime + plan switch { "early" => -170, "late" => 125, "away" => -250, _ => 0 })
                return;

            setDone(next.StartTime);

            if (plan == "none")
                return;

            if (plan == "away")
                move(new Vector2(250, 380));

            press(Key.Z);

            void move(Vector2 to) => InputManager.MoveMouseTo(playfield.ToScreenSpace(to));
        }

        private void playMania(double t)
        {
            int columns = ((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns;

            Key keyOf(int column) => (Key)new ManiaRuleset().GetDefaultKeyBindings(columns).First(b => (int)b.GetAction<ManiaAction>() == column).KeyCombination.Keys.First();

            if (Player.GameplayState.Beatmap.HitObjects.OfType<HoldNote>().FirstOrDefault(s => isDone(s.StartTime) && t < s.EndTime + 20) is HoldNote held && down.Count > 0)
            {
                if (t >= held.EndTime || plans[held.StartTime].how == "let go" && t > held.StartTime + 200)
                    letGo();

                return;
            }

            letGo();

            if (Player.GameplayState.Beatmap.HitObjects.OfType<ManiaHitObject>().FirstOrDefault(o => !isDone(o.StartTime)) is not { } next)
                return;

            string plan = next is HoldNote ? planFor(next.StartTime, "let go", "none", "other") : planFor(next.StartTime, "none", "early", "late", "other", "extra");

            if (t < next.StartTime + plan switch { "early" => -130, "late" => 120, "extra" => -220, _ => 0 })
                return;

            setDone(next.StartTime);

            if (plan != "none")
                press(keyOf(plan is "other" ? (next.Column + 1) % columns : next.Column));
        }

        private void playTaiko(double t)
        {
            letGo();

            if (Player.GameplayState.Beatmap.HitObjects.OfType<Hit>().FirstOrDefault(o => !isDone(o.StartTime)) is not { } next)
                return;

            string plan = planFor(next.StartTime, "none", "early", "late", "other", "extra");

            if (t < next.StartTime + plan switch { "early" => -90, "late" => 85, "extra" => -200, _ => 0 })
                return;

            setDone(next.StartTime);

            if (plan == "none")
                return;

            bool centre = next.Type == HitType.Centre != (plan == "other");
            press((Key)new TaikoRuleset().GetDefaultKeyBindings().First(b => b.GetAction<TaikoAction>() == (centre ? TaikoAction.LeftCentre : TaikoAction.LeftRim)).KeyCombination.Keys.First());
        }

        private void playCatch(double t)
        {
            // Until a little after it, as a slow frame can be late for it.
            if (Player.GameplayState.Beatmap.HitObjects.OfType<Fruit>().FirstOrDefault(o => o.StartTime + 30 > t) is not { } next)
                return;

            string plan = planFor(next.StartTime, "short", "past");
            setDone(next.StartTime);
            var catcher = Player.ChildrenOfType<CatcherArea>().Single();
            catcher.SetCatcherPosition(Math.Clamp(next.EffectiveX + (plan == "right" ? 0 : plan == "short" ? -110 : 110) * (next.EffectiveX > 256 ? 1 : -1), 0, CatchPlayfield.WIDTH));
        }

        private void press(Key key)
        {
            down.Add(key);
            InputManager.PressKey(key);
        }

        private void letGo()
        {
            foreach (var key in down)
                InputManager.ReleaseKey(key);
            down.Clear();
        }

        private object? value(string name)
        {
            var overlay = Player.ChildrenOfType<CompositeDrawable>().FirstOrDefault(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal));
            return overlay?.GetType().GetProperty(name)!.GetValue(overlay);
        }

        private List<JObject> rewindLines(bool mapsWay = false)
        {
            if (!LocalStorage.Exists(PracticeLog.FILENAME))
                return new List<JObject>();

            using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd().Split('\n').Where(l => l.Length > 0).Select(JObject.Parse).Where(l => (string?)l["t"] == "rewind" || mapsWay && (string?)l["t"] == "mapsWay").ToList();
        }
    }
}
