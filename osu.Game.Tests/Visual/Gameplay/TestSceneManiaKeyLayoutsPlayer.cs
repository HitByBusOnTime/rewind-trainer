// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Graphics.Sprites;
using osu.Game.IO;
using osu.Game.Rulesets;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Mods;
using osu.Game.Screens.Play;
using osu.Game.Tests.Resources;

namespace osu.Game.Tests.Visual.Gameplay
{
    /// <summary>
    /// The mania Practice map: one map of every key layout, which switches to each part's own (2026-12-19: "i want just 1 map that switches when a section its finished
    /// to the key layout of the section", "bro i have like 5 practice maps for mania", "i sayed 1").
    /// </summary>
    public partial class TestSceneManiaKeyLayoutsPlayer : PlayerTestScene
    {
        // 4 keys, 7 keys, then 4 again.
        private static readonly int[] keys_in_order = { 4, 7, 4 };

        protected override Ruleset CreatePlayerRuleset() => new ManiaRuleset();

        protected override bool AllowBackwardsSeeks => true;

        protected override IBeatmap CreateBeatmap(RulesetInfo ruleset) => LayoutsMap(ruleset, keys_in_order);

        /// <summary>
        /// Parts of a map played in mania with these numbers of keys, as the Practice map has them: one part of the map after another.
        /// </summary>
        public static Beatmap LayoutsMap(RulesetInfo mania, IReadOnlyList<int> keys)
        {
            using var reader = new LineBufferedReader(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            var map = osu.Game.Beatmaps.Formats.Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();

            var sources = keys.Select((k, i) =>
            {
                var spot = new PracticeSpots.Spot($"map{k}", starts[40 + i * 60], starts[40 + i * 60 + 8], default);
                Mod key = k == 4 ? new ManiaModKey4() : new ManiaModKey7();
                return (new PracticeMapBuilder.Source(spot, new FlatWorkingBeatmap(map).GetPlayableBeatmap(mania, new[] { key })), mania);
            }).ToList();

            return PracticeMapBuilder.BuildAllModes(sources, mania).beatmap;
        }

        private DrawableAllModesRuleset layouts => (DrawableAllModesRuleset)Player.DrawableRuleset;

        private bool startPaused;

        private readonly List<int> seen = new List<int>();
        private double earliestAfterRewind = double.PositiveInfinity;

        protected override TestPlayer CreatePlayer(Ruleset ruleset) => new WatchingPlayer(this);

        [Test]
        public void TestEachPartPlaysInItsKeys()
        {
            AddStep("start paused", () =>
            {
                startPaused = true;
                SelectedMods.Value = Array.Empty<Mod>();
            });
            CreateTest();

            AddAssert("listed under mania", () => Player.GameplayState.Ruleset.ShortName, () => Is.EqualTo("mania"));
            AddAssert("a playfield for each key layout", () => layouts.Modes.Select(m => ((ManiaPlayfield)m.Playfield).TotalColumns), () => Is.EqualTo(new[] { 4, 7 }));
            AddAssert("each says its keys when it takes over", () => DrawableAllModesRuleset.NamesOf(Player.GameplayState.Beatmap), () => Is.EqualTo(new[] { "4K", "7K" }));

            for (int i = 0; i < keys_in_order.Length; i++)
            {
                int part = i, layout = keys_in_order[i] == 4 ? 0 : 1;

                AddStep($"go to part {part + 1}", () =>
                {
                    var p = Player.GameplayState.Beatmap.PracticeParts[part];
                    Player.GameplayClockContainer.Seek((p.At + p.End + p.Shift) / 2);
                });
                AddUntilStep($"{keys_in_order[part]} keys play", () => layouts.Playing.Value, () => Is.EqualTo(layout));
                AddAssert("only they can be seen", () => layouts.Modes.Select(m => m.Parent!.Alpha), () => Is.EqualTo(new[] { layout == 0 ? 1f : 0f, layout == 1 ? 1f : 0f }));
            }
        }

        [Test]
        public void TestEachLayoutPlaysWithItsOwnCopyOfTheMods()
        {
            AddStep("start paused", () => startPaused = true);
            AddStep("load with Rewind Overload of a 1 s pause and No Release", () =>
            {
                var overload = new ManiaModRewindOverloadOnMiss();
                overload.HoldSeconds.Value = 1;
                LoadPlayer(new Mod[] { overload, new ManiaModNoRelease() });
            });
            AddUntilStep("player loaded", () => Player.IsLoaded);

            AddAssert("the player's mods, for each layout", () => Player.GameplayState.Mods.Select(m => m.GetType().Name), () => Is.All.EqualTo(nameof(LayoutMod)));
            AddAssert("a rewind mod of its own in each", () => layouts.Modes.Select(m => m.Mods.OfType<ManiaModRewindOverloadOnMiss>().Single()).Distinct().Count(), () => Is.EqualTo(2));
            AddAssert("with the player's settings", () => ModRewind.In(Player.GameplayState.Mods).Select(m => m.HoldSeconds.Value), () => Is.EqualTo(new[] { 1.0, 1.0 }));
            AddAssert("No Release in each", () => layouts.Modes.Select(m => m.Mods.OfType<ManiaModNoRelease>().Count()), () => Is.EqualTo(new[] { 1, 1 }));
        }

        /// <summary>
        /// Going on into the 7 keys part, the song stops for a measure and says "7K", as the map of every mode says the mode.
        /// </summary>
        [Test]
        public void TestItSaysTheKeysWhenTheyChange()
        {
            bool said = false;

            AddStep("playing, without mods", () => startPaused = false);
            AddStep("load the player", () => LoadPlayer(Array.Empty<Mod>()));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddStep("just before 7 keys", () => Player.GameplayClockContainer.Seek(layouts.TurnList[1].from - 300));
            AddUntilStep("7 keys play", () => layouts.Playing.Value, () => Is.EqualTo(1));
            AddUntilStep("it says so", () => said |= Player.ChildrenOfType<OsuSpriteText>().Any(t => t.Text.ToString() == "7K" && t.Alpha > 0));
            AddUntilStep("then it plays on", () => Player.GameplayClockContainer.IsRunning);
            AddUntilStep("how smoothly it plays is measured", () => Player.ChildrenOfType<PlayWatch>().Single().Frames, () => Is.GreaterThan(10));
            AddAssert("for the log", () => Player.ChildrenOfType<PlayWatch>().Single().Report(), () => Does.StartWith("[lag] ").And.Contain("frames a second").And.Contain("memory clean-up"));
        }

        /// <summary>
        /// Once 7 keys took over, a little before where they did still plays in them: stopping the song to say "7K" puts its time back where the music is, and 4 keys came back
        /// for the whole measure (2026-12-19: "its still spases when it changes K, i can see bouth 4K and 7K"). Far back, where the 4 keys part still is, it's 4 keys again.
        /// </summary>
        [Test]
        public void TestTheNewKeysStayWhenTheSongStopsForTheirName()
        {
            var changes = new List<int>();

            AddStep("playing, without mods", () => startPaused = false);
            AddStep("load the player", () => LoadPlayer(Array.Empty<Mod>()));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddStep("just before 7 keys", () => Player.GameplayClockContainer.Seek(layouts.TurnList[1].from - 300));
            AddUntilStep("7 keys play", () => layouts.Playing.Value, () => Is.EqualTo(1));
            AddStep("watch", () => layouts.Playing.BindValueChanged(p => changes.Add(p.NewValue)));
            AddStep("the song's time goes back a little", () => Player.GameplayClockContainer.Seek(layouts.TurnList[1].from - 20));
            AddWaitStep("a few frames", 5);
            AddAssert("still 7 keys, never 4 in between", () => changes, () => Is.Empty);

            AddStep("back into the 4 keys part", () => Player.GameplayClockContainer.Seek(Player.GameplayState.Beatmap.PracticeParts[0].At + 100));
            AddUntilStep("4 keys again", () => layouts.Playing.Value, () => Is.EqualTo(0));
        }

        /// <summary>
        /// A rewind never goes back into another key layout's part: each layout's rewind starts no earlier than its own turn. Each layout has its own record.
        /// </summary>
        [Test]
        public void TestARewindStaysInItsLayout()
        {
            AddStep("playing, no record yet", () =>
            {
                startPaused = false;
                LocalStorage.Delete(PracticeLog.FILENAME);
            });
            AddStep("load with Rewind Overload", () => LoadPlayer(new Mod[] { new ManiaModRewindOverloadOnMiss() }));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddUntilStep("4 keys rewind", () => ModRewind.In(Player.GameplayState.Mods).Sum(m => m.Rewinds), () => Is.GreaterThanOrEqualTo(2));
            AddAssert("never before the start of its turn", () => earliestAfterRewind, () => Is.GreaterThanOrEqualTo(Player.GameplayClockContainer.StartTime));

            for (int i = 1; i < keys_in_order.Length; i++)
            {
                int turn = i;
                AddAssert($"in part {turn + 1}, back no further than its start", () =>
                {
                    var (from, layout) = layouts.TurnList[turn];
                    var rewind = layouts.Modes[layout].Mods.OfType<ModRewind>().Single();
                    return rewind.EarliestStart!(from + 1000) - from;
                }, () => Is.EqualTo(0));
            }

            AddAssert("each layout has a record of its own", () =>
            {
                using var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open);
                using var lines = new StreamReader(stream);
                return lines.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).Where(l => (string?)l["t"] == "play")
                            .Select(l => $"{l["ruleset"]} {((string)l["map"]!).Split('-').Last()} {l["mod"]}").Distinct().ToList();
            }, () => Does.Contain("mania mania4K RO").And.All.Match("^mania mania[47]K RO$"));
        }

        private partial class WatchingPlayer : TestPlayer
        {
            private readonly TestSceneManiaKeyLayoutsPlayer test;

            public WatchingPlayer(TestSceneManiaKeyLayoutsPlayer test)
                : base(false, false, true)
            {
                this.test = test;
            }

            protected override void StartGameplay()
            {
                if (!test.startPaused)
                    base.StartGameplay();
            }

            protected override void Update()
            {
                base.Update();

                if (ModRewind.In(GameplayState.Mods).Any(m => m.Rewinds > 0))
                    test.earliestAfterRewind = Math.Min(test.earliestAfterRewind, GameplayClockContainer.CurrentTime);
            }

            [BackgroundDependencyLoader]
            private void watch()
            {
                var layouts = (DrawableAllModesRuleset)DrawableRuleset;
                test.seen.Clear();
                test.earliestAfterRewind = double.PositiveInfinity;
                layouts.Playing.BindValueChanged(p =>
                {
                    if (test.seen.Count == 0 || test.seen[^1] != p.NewValue)
                        test.seen.Add(p.NewValue);
                }, true);
            }
        }
    }
}
