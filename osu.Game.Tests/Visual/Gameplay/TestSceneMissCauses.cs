// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Input.Bindings;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Taiko;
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

        protected override Ruleset CreatePlayerRuleset() => playing;

        protected override bool HasCustomSteps => true;

        protected override IBeatmap CreateBeatmap(RulesetInfo ruleset) => map ?? base.CreateBeatmap(ruleset);

        [TearDownSteps]
        public void StopPressing() => AddStep("stop pressing", () => presses?.Cancel());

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
            AddStep("nothing recorded", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(PracticeLog.NOTES_FILENAME);
            });
            AddStep($"play {ruleset.Description}", () =>
            {
                playing = ruleset;
                map = beatmap;
                LoadPlayer(mods ?? Array.Empty<Mod>());
            });
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddStep("press as scripted", () => presses = Scheduler.AddDelayed(() =>
            {
                if (Player?.GameplayClockContainer?.IsRunning == true)
                    everyFrame(Player.DrawableRuleset.FrameStableClock.CurrentTime);
            }, 0, true));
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
