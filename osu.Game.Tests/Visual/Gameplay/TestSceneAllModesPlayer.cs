// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Testing;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Database;
using osu.Game.Graphics.Sprites;
using osu.Game.IO;
using osu.Game.Rulesets;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Objects.Legacy;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Scoring;
using osu.Game.Screens.Play;
using osu.Game.Screens.Ranking;
using osu.Game.Tests.NonVisual;
using osu.Game.Tests.Resources;
using osu.Game.Tests.Visual;
using osu.Game.Rulesets.UI;
using osu.Game.Overlays.Mods;
using osu.Game.Skinning;
using osu.Game.Utils;
using osu.Framework.Input.StateChanges;
using osuTK;

namespace osu.Game.Tests.Visual.Gameplay
{
    /// <summary>
    /// One map that switches between osu!, taiko, catch and mania: each part plays in its own mode, and only that mode can be seen.
    /// </summary>
    public partial class TestSceneAllModesPlayer : PlayerTestScene
    {
        // osu!, taiko, mania, catch, taiko: as in the test of the map itself.
        private static readonly int[] modes_in_order = { 0, 1, 3, 2, 1 };

        protected override Ruleset CreatePlayerRuleset() => new AllModesRuleset();

        protected override bool AllowBackwardsSeeks => true;

        // Set by a test that plays a map of its own.
        private Func<RulesetInfo, IBeatmap>? ownMap;

        protected override IBeatmap CreateBeatmap(RulesetInfo ruleset)
        {
            if (ownMap != null)
                return ownMap(ruleset);

            using var reader = new LineBufferedReader(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            var map = osu.Game.Beatmaps.Formats.Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();

            var sources = modes_in_order.Select((mode, i) =>
            {
                var modeRuleset = PracticeMapBuilderTest.RulesetFor(mode);
                var spot = new PracticeSpots.Spot("a", starts[40 + i * 60], starts[40 + i * 60 + 8], default);
                return (new PracticeMapBuilder.Source(spot, new FlatWorkingBeatmap(map).GetPlayableBeatmap(modeRuleset.RulesetInfo)), modeRuleset.RulesetInfo);
            }).ToList();

            return PracticeMapBuilder.BuildAllModes(sources, ruleset).beatmap;
        }

        private readonly List<int> seen = new List<int>();

        [Resolved]
        private SkinManager skins { get; set; } = null!;

        private DrawableAllModesRuleset drawable => (DrawableAllModesRuleset)Player.DrawableRuleset;

        // Set by a test that goes from part to part itself.
        private bool startPaused;

        private bool showResults;

        protected override TestPlayer CreatePlayer(Ruleset ruleset) => new WatchingPlayer(this);

        // The test's song plays much faster than real time: what plays when is noted from the start.
        private static readonly string[] namespaces = { "Osu", "Taiko", "Catch", "Mania" };

        [Test]
        public void TestEachPartPlaysInItsMode()
        {
            AddStep("start paused", () =>
            {
                startPaused = true;
                ownMap = null;
                SelectedMods.Value = Array.Empty<Mod>();
            });
            CreateTest();
            AddAssert("a playfield for each mode", () => drawable.Modes.Select(m => m.Ruleset.RulesetInfo.OnlineID), () => Is.EqualTo(new[] { 0, 1, 2, 3 }));

            for (int i = 0; i < modes_in_order.Length; i++)
            {
                int part = i, mode = modes_in_order[i];

                AddStep($"go to part {part + 1}", () =>
                {
                    var p = Player.GameplayState.Beatmap.PracticeParts[part];
                    Player.GameplayClockContainer.Seek((p.At + p.End + p.Shift) / 2);
                });
                AddUntilStep($"{PracticeMapBuilderTest.RulesetFor(mode).ShortName} plays", () => $"{drawable.Playing.Value} at {Player.GameplayClockContainer.CurrentTime:0} (part {Player.GameplayState.Beatmap.PracticeParts[part].At:0}), turns {string.Join(" ", drawable.TurnList)}", () => Does.StartWith($"{mode} "));
                AddAssert("only it can be seen", () => drawable.Modes.Select(m => m.Parent!.Alpha), () => Is.EqualTo(Enumerable.Range(0, 4).Select(m => m == mode ? 1f : 0f)));
            }
        }

        [Test]
        public void TestEveryModeIsJudged()
        {
            AddStep("start playing", () =>
            {
                startPaused = false;
                ownMap = null;
                SelectedMods.Value = Array.Empty<Mod>();
            });
            CreateTest();
            AddUntilStep("every mode was judged", () => string.Join(" ", judged.Select(r => r.result.HitObject.GetType().Namespace!.Split('.')[3]).Distinct().Order()) + $" | objects {string.Join(",", drawable.Modes.Select(m => m.Objects.Count()))} | judged {judged.Count}", () => Does.StartWith("Catch Mania Osu Taiko "));
            AddUntilStep("all of it counted", () => Player.ScoreProcessor.HasCompleted.Value);
        }

        /// <summary>
        /// A part of bananas, which can't be missed, then a taiko part nobody plays: taiko has to rewind, and it has to stay in its own part, in its own mode.
        /// </summary>
        [Test]
        public void TestARewindStaysInItsPartAndMode()
        {
            AddStep("bananas, then taiko, with Rewind Overload", () =>
            {
                startPaused = false;
                ownMap = bananasThenTaiko;
                LocalStorage.Delete(PracticeLog.FILENAME);
            });
            AddStep("load the player with it", () => LoadPlayer(new Mod[] { new AllModesModRewindOverloadOnMiss() }));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddUntilStep("taiko rewinds", () => $"{modeRewinds.Where(m => m.GetType().Namespace!.Contains("Taiko")).Sum(m => m.Rewinds)} | at {Player.GameplayClockContainer.CurrentTime:0}, playing {drawable.Playing.Value}, judged {judged.Count} ({judged.Count(j => !j.result.IsHit)} missed), mods {string.Join(",", Player.GameplayState.Mods.Select(m => m.Acronym))}, inner {string.Join(",", modeRewinds.Select(m => m.GetType().Name))}, parts {string.Join(" ", Player.GameplayState.Beatmap.PracticeParts.Select(p => $"{p.At:0}-{p.End + p.Shift:0}"))}, failed {Player.GameplayState.HasFailed}, completed {Player.GameplayState.HasCompleted}",
                () => Does.Match("^[3-9]"));
            AddAssert("catch, then only taiko", () => seen.Select(m => drawable.Modes[m].Ruleset.ShortName), () => Is.EqualTo(new[] { "fruits", "taiko" }));
            AddAssert("its music never started again before taiko's turn", () => earliestAfterRewind, () => Is.GreaterThanOrEqualTo(drawable.TurnList[^1].from));
            AddAssert("the first part was over before the next mode's turn", () => partsOver.Select(p => (p.mode, rightAtIt: Math.Abs(p.time - drawable.TurnList[^1].from) < 100)),
                () => Is.EqualTo(new[] { ("Catch", true) }));
            AddAssert("no spot is left for after the map", () => modeRewinds.Select(m => m.ComesBack.Value), () => Is.All.EqualTo(ModRewind.ComingBack.Nothing));
            AddAssert("each mode has a record of its own", () =>
            {
                using var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open);
                using var lines = new StreamReader(stream);
                return lines.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).Where(l => (string?)l["t"] == "play")
                            .Select(l => $"{l["ruleset"]} {((string)l["map"]!).Split('-').Last()} {l["mod"]}").Order();
            }, () => Is.EqualTo(new[] { "fruits fruits RO", "taiko taiko RO" }));
        }

        /// <summary>
        /// What was reported (2026-12-25): "it goes to another gamemode and then rewinds ... when it rewinds at the end i see the 4K mania or taiko or whathever", and "a sound from another song then the
        /// one im curently in it plays a bit then the curents paterns song apears". The next mode took over halfway between the notes: before a repeated spot at the end of a part was over, and
        /// after the next song had started.
        /// </summary>
        [Test]
        public void TestTheNextModeWaitsForAStuckSpotAtTheEnd()
        {
            osu.Framework.Threading.ScheduledDelegate? play = null;
            double takenOverAt = 0;

            AddStep("catch, then taiko, then catch", () =>
            {
                startPaused = false;
                LocalStorage.Delete(PracticeLog.FILENAME);
                takenOverAt = 0;
                ownMap = ruleset =>
                {
                    RulesetInfo catchRuleset = PracticeMapBuilderTest.RulesetFor(2).RulesetInfo, taikoRuleset = PracticeMapBuilderTest.RulesetFor(1).RulesetInfo;

                    return PracticeMapBuilder.BuildAllModes(new[]
                    {
                        (source(catchRuleset, 600, 2000, t => new Fruit { StartTime = t, X = t == 3800 ? 60 : 256 }), catchRuleset),
                        (source(taikoRuleset, 300, 2100, t => new osu.Game.Rulesets.Taiko.Objects.Hit { StartTime = t }), taikoRuleset),
                        (source(catchRuleset, 600, 20000, t => new Fruit { StartTime = t, X = 256 }), catchRuleset),
                    }, ruleset).beatmap;
                };

                // Four notes, a beat apart.
                PracticeMapBuilder.Source source(RulesetInfo of, double beat, double from, Func<double, HitObject> note)
                {
                    var map = new Beatmap { BeatmapInfo = { Ruleset = of, MD5Hash = $"{of.ShortName} {from}" } };
                    map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = beat });
                    map.HitObjects.AddRange(Enumerable.Range(0, 4).Select(i => note(from + i * beat)));
                    return new PracticeMapBuilder.Source(new PracticeSpots.Spot($"{of.ShortName} {from}", from, from + 3 * beat, default), new FlatWorkingBeatmap(map).GetPlayableBeatmap(of), CountIn: 1);
                }
            });
            AddStep("load the player with Rewind Overload", () => LoadPlayer(new Mod[] { new AllModesModRewindOverloadOnMiss() }));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddStep("miss the last fruit until it's repeated", () =>
            {
                var player = Player;
                play = Scheduler.AddDelayed(() =>
                {
                    if (Player != player)
                        return;

                    var area = modeOf("fruits").ChildrenOfType<osu.Game.Rulesets.Catch.UI.CatcherArea>().Single();
                    bool last = Player.GameplayClockContainer.CurrentTime > lastFruit() - 300;
                    area.SetCatcherPosition(last && catches.Rewinds >= 5 ? 60 : 256);

                    if (takenOverAt == 0 && catches.Rewinds > 0 && drawable.Modes[drawable.Playing.Value].Ruleset.ShortName == "taiko")
                        takenOverAt = Player.GameplayClockContainer.CurrentTime;
                }, 0, true);
            });
            AddUntilStep("missed three times", () => catches.Rewinds, () => Is.GreaterThanOrEqualTo(3));
            AddUntilStep("missed five times", () => catches.Rewinds, () => Is.GreaterThanOrEqualTo(5));
            AddUntilStep("repeated", () => takenOverAt > 0 || repeatedFrom().Length > 0);
            AddUntilStep("taiko's turn", () => takenOverAt, () => Is.GreaterThan(0));
            AddUntilStep("which nobody plays", () => modeRewinds.Sum(m => m.Rewinds), () => Is.GreaterThan(6));
            AddStep("stop", () => play?.Cancel());

            AddAssert("the last fruit was repeated", () => repeatedFrom().Length, () => Is.GreaterThan(0));
            AddAssert("which went on until after half way to taiko's first note", () => repeatedFrom().Max(),
                () => Is.GreaterThan((lastFruit() + modeOf("taiko").Objects.First().StartTime) / 2));
            AddAssert("catch, then only taiko", () => seen.Select(m => drawable.Modes[m].Ruleset.ShortName), () => Is.EqualTo(new[] { "fruits", "taiko" }));
            AddAssert("right where the music of the first part is over", () => takenOverAt, () => Is.InRange(musicEnd() - 1, musicEnd() + 150));

            DrawableRuleset modeOf(string mode) => drawable.Modes.Single(m => m.Ruleset.ShortName == mode);
            double lastFruit() => modeOf("fruits").Objects.ElementAt(3).StartTime;
            double musicEnd() => PracticeMapBuilder.EndOfMusic(modeOf("fruits").PlayedBeatmap!, modeOf("fruits").PlayedBeatmap!.PracticeParts[0]);

            double[] repeatedFrom()
            {
                using var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open);
                using var lines = new StreamReader(stream);
                return lines.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).Where(l => (string?)l["t"] == "clean" && l["to"]?.Type == JTokenType.Float).Select(l => (double)l["from"]!).ToArray();
            }
        }

        /// <summary>
        /// "make it go back to hard spots in all gamemodes too" (2026-12-30): once the whole map is over, not after a mode's own last part, and the latest first whichever mode it's in. The results wait for all.
        /// </summary>
        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        public void TestGoesBackToHardSpotsOfEveryMode(bool hard, bool quits)
        {
            osu.Framework.Threading.ScheduledDelegate? play = null;
            var said = new List<string>();
            var backIn = new List<string>();
            double lastPress = 0, furthest = 0, leftUntil = 0;
            bool backBeforeTheEnd = false, skipped = false, leftBehind = false;
            int rewindsAtTheEnd = 0;
            long score = 0;

            AddStep("taiko, then catch, then taiko, with a hard spot in the first two", () =>
            {
                startPaused = false;
                showResults = true;
                FrameStabilityContainer.StrictClockJumpsInTests = true;
                said.Clear();
                backIn.Clear();
                lastPress = double.NegativeInfinity;
                furthest = leftUntil = 0;
                backBeforeTheEnd = skipped = leftBehind = false;

                RulesetInfo catchRuleset = PracticeMapBuilderTest.RulesetFor(2).RulesetInfo, taikoRuleset = PracticeMapBuilderTest.RulesetFor(1).RulesetInfo;

                ownMap = ruleset => PracticeMapBuilder.BuildAllModes(new[]
                {
                    (source(taikoRuleset, 400, 2000, t => new osu.Game.Rulesets.Taiko.Objects.Hit { StartTime = t }), taikoRuleset),
                    (source(catchRuleset, 600, 2000, t => new Fruit { StartTime = t, X = 256 }, true), catchRuleset),
                    (source(taikoRuleset, 400, 20000, t => new osu.Game.Rulesets.Taiko.Objects.Hit { StartTime = t }, countIn: 4), taikoRuleset),
                }, ruleset).beatmap;

                // Eight notes, a beat apart.
                PracticeMapBuilder.Source source(RulesetInfo of, double beat, double from, Func<double, HitObject> note, bool? hidden = null, int countIn = 1)
                {
                    var map = new Beatmap { BeatmapInfo = { Ruleset = of, MD5Hash = $"{of.ShortName} {from}" } };
                    map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = beat });
                    map.HitObjects.AddRange(Enumerable.Range(0, 8).Select(i => note(from + i * beat)));
                    return new PracticeMapBuilder.Source(new PracticeSpots.Spot($"{of.ShortName} {from}", from, from + 7 * beat, default, Accuracy: hidden == true ? 0.3 : null, Hidden: hidden, AccurateAfterMiss: hidden), new FlatWorkingBeatmap(map).GetPlayableBeatmap(of), CountIn: countIn);
                }

                // Both were left for the end in an earlier play and still not learnt, so they're repeated from the first miss, and left again.
                LocalStorage.Delete(PracticeLog.FILENAME);

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                using (var writer = new StreamWriter(stream))
                {
                    foreach (var (mode, start, end) in new[] { ("taiko", 2900, 3500), ("fruits", 3500, 4100) })
                    {
                        writer.Write($"{{\"t\":\"play\",\"v\":9,\"id\":\"earlier {mode}\",\"ruleset\":\"{mode}\",\"mod\":\"RO\",\"mods\":[{{\"acronym\":\"RO\"}}],\"map\":\"{mode} 2000\",\"start\":2000,\"end\":6200}}\n"
                                     + $"{{\"t\":\"section\",\"id\":\"earlier {mode}\",\"start\":{start},\"end\":{end},\"later\":true}}\n"
                                     + $"{{\"t\":\"left\",\"id\":\"earlier {mode}\",\"start\":{start},\"end\":{end}}}\n"
                                     + $"{{\"t\":\"end\",\"id\":\"earlier {mode}\",\"reached\":6200,\"finished\":true,\"mapSpeed\":1,\"usualSpeed\":1,\"topSpeed\":1}}\n"
                                     + $"{{\"t\":\"backDone\",\"id\":\"earlier {mode}\",\"start\":{start},\"end\":{end},\"learnt\":false}}\n");
                    }
                }
            });
            AddStep("load the player with Rewind Overload", () => LoadPlayer(new Mod[] { new AllModesModRewindOverloadOnMiss() }));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddStep(hard ? "miss the fourth note of the first two parts nine times, then hit everything" : "hit everything", () =>
            {
                var player = Player;
                play = Scheduler.AddDelayed(() =>
                {
                    if (Player != player || Player.GameplayClockContainer == null)
                        return;

                    double t = Player.GameplayClockContainer.CurrentTime;
                    string playing = drawable.Modes[drawable.Playing.Value].Ruleset.ShortName;

                    furthest = Math.Max(furthest, t);

                    if (modeRewinds.Any(m => m.ComesBack.Value == ModRewind.ComingBack.Now))
                    {
                        if (score == 0)
                        {
                            score = Player.ScoreProcessor.TotalScore.Value;
                            rewindsAtTheEnd = modeRewinds.Sum(m => m.Rewinds);
                        }

                        backBeforeTheEnd |= furthest < drawable.Objects.Max(o => o.StartTime);

                        // Once both lines are fully there.
                        string[] words = drawable.Modes[drawable.Playing.Value].Overlays.ChildrenOfType<CompositeDrawable>().Where(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal))
                                                 .SelectMany(d => d.ChildrenOfType<SpriteText>()).Where(text => text.Alpha > 0.7f && text.Text.ToString().Length > 0).Select(text => text.Text.ToString()).ToArray();

                        if (words.Length == 2 && !said.Contains(string.Join(" | ", words)))
                            said.Add(string.Join(" | ", words));

                        if (Player.GameplayClockContainer.IsRunning && t < leftUntil && backIn.LastOrDefault() != playing)
                            backIn.Add(playing);

                        leftUntil = furthest - 1000;
                    }

                    var area = modeOf("fruits").ChildrenOfType<osu.Game.Rulesets.Catch.UI.CatcherArea>().Single();
                    area.SetCatcherPosition(hard && rewindsOf("Catch").Rewinds < 9 && Math.Abs(t - modeOf("fruits").Objects.ElementAt(3).StartTime) < 250 ? 60 : 256);

                    if (t < lastPress - 100)
                        lastPress = double.NegativeInfinity;

                    if (playing != "taiko" || !Player.GameplayClockContainer.IsRunning)
                        return;

                    // In the music before the last part. Catch stands still from there on, as its time only goes on a little at a time.
                    if (!skipped && t > drawable.TurnList[^1].from + 100 && t < drawable.TurnList[^1].from + 400)
                    {
                        skipped = true;
                        modeOf("taiko").FrameStablePlayback = false;
                        Player.GameplayClockContainer.Seek(t + 700);
                        Scheduler.Add(() => modeOf("taiko").FrameStablePlayback = true, false);
                        return;
                    }

                    leftBehind |= skipped && score == 0 && t > drawable.TurnList[^1].from + 1200 && modeOf("fruits").FrameStableClock.CurrentTime < drawable.TurnList[^1].from + 500;

                    // What it plays by.
                    t = modeOf("taiko").FrameStableClock.CurrentTime;

                    int index = 0;

                    foreach (var hit in modeOf("taiko").Objects)
                    {
                        if (t < hit.StartTime - 30 || t > hit.StartTime + 60 || lastPress >= hit.StartTime - 30 || (hard && index == 3 && rewindsOf("Taiko").Rewinds < 9))
                        {
                            index++;
                            continue;
                        }

                        lastPress = t;
                        InputManager.Key(osuTK.Input.Key.J);
                        break;
                    }
                }, 0, true);
            });

            if (!hard)
            {
                AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
                AddUntilStep("the results", () => ((WatchingPlayer)Player).ScoreOnResults, () => Is.Not.Null);
                AddStep("stop", () => play?.Cancel());
                AddAssert("nothing came back", () => said.Concat(backIn), () => Is.Empty);
                return;
            }

            // A step may only take ten seconds.
            foreach (int times in new[] { 2, 4, 6, 8, 9 })
                AddUntilStep($"missed {times} times in taiko", () => rewindsOf("Taiko").Rewinds, () => Is.GreaterThanOrEqualTo(times));

            AddUntilStep("taiko's was left", () => rewindsOf("Taiko").ComesBack.Value, () => Is.EqualTo(ModRewind.ComingBack.AfterTheMap));

            foreach (int times in new[] { 2, 4, 6, 8, 9 })
                AddUntilStep($"missed {times} times in catch", () => rewindsOf("Catch").Rewinds, () => Is.GreaterThanOrEqualTo(times));

            AddUntilStep("catch's was left", () => rewindsOf("Catch").ComesBack.Value, () => Is.EqualTo(ModRewind.ComingBack.AfterTheMap));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("with catch left behind", () => leftBehind);
            AddUntilStep("goes back to catch", () => backIn, () => Is.EqualTo(new[] { "fruits" }));

            if (quits)
            {
                PauseOverlay menu() => Player.ChildrenOfType<PauseOverlay>().Single();

                AddUntilStep("escape pauses", () =>
                {
                    if (!Player.GameplayClockContainer.IsPaused.Value)
                        InputManager.Key(osuTK.Input.Key.Escape);

                    return menu().State.Value == Visibility.Visible;
                });
                AddAssert("no results", () => ((WatchingPlayer)Player).ScoreOnResults, () => Is.Null);
                AddStep("quit", () => menu().OnQuit!());
                AddUntilStep("the results", () => ((WatchingPlayer)Player).ScoreOnResults, () => Is.Not.Null);
                AddStep("stop", () => play?.Cancel());
                AddAssert("with the score from the end of the map", () => ((WatchingPlayer)Player).ScoreOnResults!.TotalScore, () => Is.EqualTo(score));
                AddAssert("nothing is come back to any more", () => modeRewinds.Select(m => m.ComesBack.Value), () => Is.All.EqualTo(ModRewind.ComingBack.Nothing));
                return;
            }

            foreach (string mode in new[] { "fruits", "taiko" })
            {
                foreach (int times in new[] { 1, 2 })
                    AddUntilStep($"played in {mode} {times} times", () => lines(mode, "backDone").Any() || lines(mode, "backClean").Count() >= times);

                AddUntilStep($"done in {mode}", () => lines(mode, "backDone").Count(), () => Is.EqualTo(1));

                if (mode == "fruits")
                    AddAssert("no results yet", () => ((WatchingPlayer)Player).ScoreOnResults, () => Is.Null);
            }

            AddUntilStep("the results", () => ((WatchingPlayer)Player).ScoreOnResults, () => Is.Not.Null);
            AddStep("stop", () => play?.Cancel());
            AddAssert("only once all of it was over", () => backBeforeTheEnd, () => Is.False);
            AddAssert("the latest first, each in its mode", () => backIn, () => Is.EqualTo(new[] { "fruits", "taiko" }));
            AddAssert("says where it is", () => said, () => Is.EqualTo(new[] { "Back to a hard spot, 1 of 2 | osu!catch Accuracy 30% Hidden", "Back to a hard spot, 2 of 2 | osu!taiko" }));
            AddAssert("nothing else went back", () => modeRewinds.Sum(m => m.Rewinds), () => Is.EqualTo(rewindsAtTheEnd));
            AddAssert("with the score from the end of the map", () => ((WatchingPlayer)Player).ScoreOnResults!.TotalScore, () => Is.EqualTo(score));
            AddAssert("without a miss", () => ((WatchingPlayer)Player).ScoreOnResults!.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);

            DrawableRuleset modeOf(string mode) => drawable.Modes.Single(m => m.Ruleset.ShortName == mode);
            ModRewind rewindsOf(string mode) => modeRewinds.Single(m => m.GetType().Namespace!.Contains(mode));

            IEnumerable<JObject> lines(string mode, string type)
            {
                using var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open);
                using var reader = new StreamReader(stream);
                var all = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToList();
                var ids = all.Where(l => (string?)l["t"] == "play" && (string?)l["ruleset"] == mode).Select(l => (string?)l["id"]).ToHashSet();
                return all.Where(l => (string?)l["t"] == type && ids.Contains((string?)l["id"])).ToList();
            }
        }

        private ModRewind catches => modeRewinds.Single(m => m.GetType().Namespace!.Contains("Catch"));

        private IEnumerable<ModRewind> modeRewinds => rewindsIn(Player.GameplayState);

        private static IEnumerable<ModRewind> rewindsIn(GameplayState state) => state.Mods.OfType<IHasModeMods>().SelectMany(m => m.ModeMods).OfType<ModRewind>();

        private double earliestAfterRewind = double.PositiveInfinity;

        /// <summary>
        /// When the parts were over (<see cref="ModRewind.PartOver"/>), and whose they were.
        /// </summary>
        private readonly List<(string mode, double time)> partsOver = new List<(string, double)>();

        private IBeatmap bananasThenTaiko(RulesetInfo ruleset)
        {
            var catchRuleset = PracticeMapBuilderTest.RulesetFor(2).RulesetInfo;
            var bananas = new Beatmap { BeatmapInfo = { Ruleset = catchRuleset } };
            bananas.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 500 });
            bananas.HitObjects.Add(new BananaShower { StartTime = 2000, Duration = 3000 });

            using var reader = new LineBufferedReader(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            var renatus = osu.Game.Beatmaps.Formats.Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
            double[] starts = renatus.HitObjects.Select(o => o.StartTime).ToArray();
            var taiko = PracticeMapBuilderTest.RulesetFor(1).RulesetInfo;

            return PracticeMapBuilder.BuildAllModes(new[]
            {
                (new PracticeMapBuilder.Source(new PracticeSpots.Spot("bananas", 2000, 5000, default), new FlatWorkingBeatmap(bananas).GetPlayableBeatmap(catchRuleset)), catchRuleset),
                (new PracticeMapBuilder.Source(new PracticeSpots.Spot("renatus", starts[40], starts[48], default), new FlatWorkingBeatmap(renatus).GetPlayableBeatmap(taiko)), taiko),
            }, ruleset).beatmap;
        }

        private readonly List<(JudgementResult result, int mode)> judged = new List<(JudgementResult, int)>();

        private partial class WatchingPlayer : TestPlayer
        {
            private readonly TestSceneAllModesPlayer test;

            public ScoreInfo? ScoreOnResults { get; private set; }

            public WatchingPlayer(TestSceneAllModesPlayer test)
                : base(test.showResults, test.showResults, !test.showResults)
            {
                this.test = test;
            }

            protected override ResultsScreen CreateResults(ScoreInfo score)
            {
                ScoreOnResults = score;
                return base.CreateResults(score);
            }

            protected override void StartGameplay()
            {
                test.partsOver.Clear();

                foreach (var rewind in rewindsIn(GameplayState))
                    rewind.PartOver = () => test.partsOver.Add((rewind.GetType().Namespace!.Split('.')[3], GameplayClockContainer.CurrentTime));

                if (!test.startPaused)
                    base.StartGameplay();
            }

            protected override void Update()
            {
                base.Update();

                if (rewindsIn(GameplayState).Any(m => m.Rewinds > 0))
                    test.earliestAfterRewind = Math.Min(test.earliestAfterRewind, GameplayClockContainer.CurrentTime);
            }

            [BackgroundDependencyLoader]
            private void watch()
            {
                var modes = (DrawableAllModesRuleset)DrawableRuleset;
                test.seen.Clear();
                test.judged.Clear();
                test.earliestAfterRewind = double.PositiveInfinity;
                modes.Playing.BindValueChanged(p =>
                {
                    if (test.seen.Count == 0 || test.seen[^1] != p.NewValue)
                        test.seen.Add(p.NewValue);
                }, true);
                modes.NewResult += r => test.judged.Add((r, modes.Playing.Value));
            }
        }

        [Test]
        public void TestEachModeHasItsParts()
        {
            ownMap = null;
            var built = CreateBeatmap(new AllModesRuleset().RulesetInfo);

            foreach (var map in built.ModeBeatmaps)
            {
                var playable = new FlatWorkingBeatmap(map).GetPlayableBeatmap(map.BeatmapInfo.Ruleset);
                int parts = modes_in_order.Count(m => m == map.BeatmapInfo.Ruleset.OnlineID);

                Assert.That(map.HitObjects, Is.Not.Empty, map.BeatmapInfo.Ruleset.ShortName);
                Assert.That(playable.HitObjects, Has.Count.EqualTo(map.HitObjects.Count), $"{map.BeatmapInfo.Ruleset.ShortName}: {map.HitObjects.Count} in the map");
                Assert.That(playable.PracticeParts, Has.Count.EqualTo(parts), map.BeatmapInfo.Ruleset.ShortName);
            }
        }

        /// <summary>
        /// A tablet moves the cursor as a pen, not as a mouse: it has to move the cursor of the osu! parts too.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TestTheCursorFollows(bool pen)
        {
            Vector2 target = default;

            AddStep("start playing", () =>
            {
                startPaused = false;
                ownMap = null;
                SelectedMods.Value = Array.Empty<Mod>();
            });
            CreateTest();
            AddAssert("osu! plays first", () => drawable.Playing.Value, () => Is.EqualTo(0));

            foreach (var place in new[] { new Vector2(-100, -50), new Vector2(120, 80) })
            {
                AddStep($"move the {(pen ? "pen" : "mouse")} to {place}", () =>
                {
                    target = drawable.Modes[0].Playfield.ScreenSpaceDrawQuad.Centre + place;

                    if (pen)
                        InputManager.Input(new MousePositionAbsoluteInputFromPen { Position = target, DeviceType = TabletPenDeviceType.Indirect });
                    else
                        InputManager.MoveMouseTo(target);
                });
                AddUntilStep("the cursor is there", () => Vector2.Distance(drawable.Modes[0].Cursor!.ActiveCursor.ScreenSpaceDrawQuad.Centre, target), () => Is.LessThan(5));
            }
        }

        /// <summary>
        /// The song list showed every osu! map in this mode, as if it could be converted, and playing one went straight back.
        /// </summary>
        [Test]
        public void TestEveryMapPlaysInIt()
        {
            var allModes = new AllModesRuleset().RulesetInfo;
            var osuMap = new BeatmapInfo(PracticeMapBuilderTest.RulesetFor(0).RulesetInfo);

            Assert.That(osuMap.AllowGameplayWithRuleset(allModes, false), Is.True, "an osu! map");
            Assert.That(new BeatmapInfo(PracticeMapBuilderTest.RulesetFor(3).RulesetInfo).AllowGameplayWithRuleset(allModes, false), Is.True, "a mania map");
            Assert.That(new BeatmapInfo(allModes).AllowGameplayWithRuleset(allModes, true), Is.True, "a map of every mode");
            Assert.That(new BeatmapInfo(allModes).AllowGameplayWithRuleset(PracticeMapBuilderTest.RulesetFor(0).RulesetInfo, true), Is.False, "not the other way round");
            Assert.That(osuMap.AllowGameplayWithRuleset(PracticeMapBuilderTest.RulesetFor(3).RulesetInfo, true), Is.True, "still converted to the other modes");
        }

        /// <summary>
        /// Mania showed two Practice maps: its own, and the osu! one converted, which is made of the player's osu! mistakes.
        /// </summary>
        [Test]
        public void TestThePracticeMapOfOsuIsNotConverted()
        {
            var practice = new BeatmapSetInfo { ID = PracticeMapUpdater.SET_ID };
            var osuPractice = new BeatmapInfo(PracticeMapBuilderTest.RulesetFor(0).RulesetInfo) { BeatmapSet = practice };
            var maniaPractice = new BeatmapInfo(PracticeMapBuilderTest.RulesetFor(3).RulesetInfo) { BeatmapSet = practice };

            foreach (int other in new[] { 1, 2, 3 })
                Assert.That(osuPractice.AllowGameplayWithRuleset(PracticeMapBuilderTest.RulesetFor(other).RulesetInfo, true), Is.False, $"not in mode {other}");

            Assert.That(osuPractice.AllowGameplayWithRuleset(PracticeMapBuilderTest.RulesetFor(0).RulesetInfo, true), Is.True, "in osu!");
            Assert.That(maniaPractice.AllowGameplayWithRuleset(PracticeMapBuilderTest.RulesetFor(3).RulesetInfo, true), Is.True, "mania's own in mania");
            Assert.That(new BeatmapInfo(PracticeMapBuilderTest.RulesetFor(0).RulesetInfo).AllowGameplayWithRuleset(PracticeMapBuilderTest.RulesetFor(3).RulesetInfo, true),
                Is.True, "other osu! maps still are");
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void TestEveryMapGoesThroughEveryModeInTheSameOrder(int own)
        {
            var map = legacyMap(own);
            var modes = AllModesRuleset.SplitIntoModes(map);

            Assert.That(modes.Select(m => m.PlaysIn!.OnlineID), Is.EqualTo(new[] { 0, 1, 2, 3 }), "osu!, taiko, catch, mania, whatever mode it was made for");
            Assert.That(modes.Select(m => m.HitObjects.Count), Has.All.EqualTo(map.HitObjects.Count), "each the whole map");

            if (own == 3)
            {
                Assert.That(modes.Where(m => m.PlaysIn!.OnlineID != 3).SelectMany(m => m.HitObjects), Has.None.InstanceOf<IHasDuration>(), "long notes are taps in the other modes");
                Assert.That(modes.Single(m => m.PlaysIn!.OnlineID == 3).HitObjects.OfType<IHasDuration>(), Is.Not.Empty, "and long notes in mania");
                Assert.That(modes.Select(m => m.Difficulty.CircleSize), Is.EqualTo(new[] { 5f, 7f, 5f, 7f }), "keys aren't a circle size");
            }

            var playable = new FlatWorkingBeatmap(map).GetPlayableBeatmap(new AllModesRuleset().RulesetInfo);
            Assert.That(AllModesRuleset.PlayableModes(playable, null).Select(m => m.playable.HitObjects.Count), Has.All.GreaterThan(0), "each mode plays its parts");
        }

        [Test]
        public void TestRandomModes()
        {
            var map = legacyMap(0);
            var orders = Enumerable.Range(1, 20).Select(seed => AllModesRuleset.SplitIntoModes(map, new Random(seed)).Select(m => m.PlaysIn!.OnlineID).ToArray()).ToList();

            Assert.That(orders, Has.All.EquivalentTo(new[] { 0, 1, 2, 3 }), "every mode once");
            Assert.That(orders.Select(o => o[0]).Distinct().Count(), Is.EqualTo(4), "any of them can come first");

            var ruleset = new AllModesRuleset();
            var randomModes = ruleset.CreateModFromAcronym("RM");
            Assert.That(randomModes, Is.InstanceOf<AllModesModRandomModes>(), "in the mod select");

            var played = new FlatWorkingBeatmap(map).GetPlayableBeatmap(ruleset.RulesetInfo, new[] { randomModes! });
            Assert.That(played.ModeBeatmaps.Select(m => m.PlaysIn!.OnlineID), Is.EquivalentTo(new[] { 0, 1, 2, 3 }), "with the mod in play too");
        }

        /// <summary>
        /// A map made for a mode, saved the usual way: a note every 250 ms for 99 s, every 8th a long one (a hold in mania).
        /// </summary>
        /// <summary>
        /// Every mode's hit sounds come from the player's skin, as they do in that mode alone (2026-12-18: "hitsounds that are not from my skin", in every mode).
        /// </summary>
        [Test]
        public void TestHitSoundsAreTheSkins()
        {
            AddStep("classic skin", () => skins.CurrentSkinInfo.Value = skins.DefaultClassicSkin.SkinInfo);
            AddStep("map hit sounds on", () => LocalConfig.SetValue(osu.Game.Configuration.OsuSetting.BeatmapHitsounds, true));
            AddStep("start", () =>
            {
                startPaused = true;
                ownMap = null;
                SelectedMods.Value = Array.Empty<Mod>();
            });
            CreateTest();
            AddAssert("only the player's, in every mode", () => string.Join(" | ", Player.ChildrenOfType<ModeSkinProvidingContainer>().Select(c =>
            {
                var provider = c.FindProvider(s => s.GetSample(new HitSampleInfo(HitSampleInfo.HIT_NORMAL)) != null);
                return $"{c.BeatmapHitsounds.Value} {c.BeatmapSkins.Value} {(provider as SkinTransformer)?.Skin.GetType().Name}";
            })), () => Is.EqualTo(string.Join(" | ", Enumerable.Repeat("False False DefaultLegacySkin", 4))));
        }

        [Test]
        public void TestALoneLongNoteStaysLong()
        {
            // The first, long for a beat and a half with nothing else until it ends; every 8th after it is as long, with notes during it.
            var map = legacyMap(3, new[] { 1000 }.Concat(Enumerable.Range(0, 39).Select(i => 3000 + i * 250)), 750);

            foreach (var mode in AllModesRuleset.SplitIntoModes(map).Where(m => m.PlaysIn!.OnlineID != 3))
            {
                var playable = new FlatWorkingBeatmap(mode).GetPlayableBeatmap(mode.PlaysIn!);

                if (mode.PlaysIn!.OnlineID == 1)
                {
                    // Taiko makes the slider drum hits or a drum roll by its own rule, as it does with any osu! map's.
                    Assert.That(playable.HitObjects.Count(h => h.StartTime >= 1000 && h.StartTime < 1750), Is.GreaterThan(1), "taiko");
                    continue;
                }

                Assert.That(string.Join(", ", playable.HitObjects.Where(h => h is IHasDuration).Select(h => $"{h.GetType().Name} at {h.StartTime}")), Is.EqualTo(mode.PlaysIn!.OnlineID switch
                {
                    0 => "Slider at 1000",
                    1 => "DrumRoll at 1000",
                    _ => "JuiceStream at 1000",
                }), mode.PlaysIn.ShortName);

                if (mode.PlaysIn.OnlineID == 0)
                    Assert.That(((IHasRepeats)playable.HitObjects.First(h => h is IHasDuration)).RepeatCount, Is.EqualTo(1), "too long for one pass: it goes back once");
            }
        }

        [Test]
        public void TestManiaChordsAreOneNoteInOsuAndCatch()
        {
            var map = legacyMap(3);
            // A chord of three every second.
            var chords = map.HitObjects.Where(h => h.StartTime % 1000 == 0).ToList();
            map.HitObjects.AddRange(chords.SelectMany(h => new[] { 1, 2 }.Select(c => (HitObject)new ConvertHitCircle { StartTime = h.StartTime, Position = new Vector2(36 + (((int)h.StartTime / 250 + c) % 7) * 73, 192) })));

            var modes = AllModesRuleset.SplitIntoModes(map);
            int times = map.HitObjects.Select(h => h.StartTime).Distinct().Count();

            foreach (var mode in modes)
            {
                var playable = new FlatWorkingBeatmap(mode).GetPlayableBeatmap(mode.PlaysIn!);
                var starts = playable.HitObjects.GroupBy(h => h.StartTime).ToList();

                if (mode.PlaysIn!.OnlineID == 3)
                    Assert.That(starts.Max(g => g.Count()), Is.EqualTo(3), "mania keeps its chords");
                else
                {
                    Assert.That(starts.Select(g => g.Count()), Has.All.EqualTo(1), $"{mode.PlaysIn.ShortName}: one note at a time");
                    Assert.That(starts, Has.Count.EqualTo(times), $"{mode.PlaysIn.ShortName}: no time without a note");
                }
            }
        }

        /// <summary>
        /// The screen turned red, as when about to fail, in a play of every mode without a miss (2026-12-18): each mode plays the whole song, so the drain has to be one mode's.
        /// </summary>
        [Test]
        public void TestDrainIsOneModes()
        {
            AddStep("start playing", () =>
            {
                startPaused = true;
                ownMap = null;
                SelectedMods.Value = Array.Empty<Mod>();
            });
            CreateTest();
            AddAssert("drains no faster than any mode alone", () => ((DrainingHealthProcessor)Player.HealthProcessor).DrainRate, () => Is.LessThanOrEqualTo(
                AllModesRuleset.PlayableModes(Player.GameplayState.Beatmap, null).Min(m =>
                {
                    var alone = new Beatmap<HitObject> { BeatmapInfo = Player.GameplayState.Beatmap.BeatmapInfo, ControlPointInfo = Player.GameplayState.Beatmap.ControlPointInfo,
                                                         Difficulty = Player.GameplayState.Beatmap.Difficulty, Breaks = Player.GameplayState.Beatmap.Breaks };
                    alone.HitObjects.AddRange(m.playable.HitObjects);
                    var one = new DrainingHealthProcessor(Player.GameplayState.Beatmap.HitObjects.First().StartTime);
                    one.ApplyBeatmap(alone);
                    return one.DrainRate;
                }) * 1.0001));
            AddAssert("still drains", () => ((DrainingHealthProcessor)Player.HealthProcessor).DrainRate, () => Is.GreaterThan(0));
        }

        [Test]
        public void TestGoingBackGivesBackTheDrain()
        {
            double before = 0;

            AddStep("a map with a long wait between notes", () =>
            {
                startPaused = false;
                ownMap = _ => legacyMap(1, new[] { 1000, 1250, 40000, 40250 });
            });
            AddStep("load the player", () => LoadPlayer(Array.Empty<Mod>()));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddUntilStep("well into the wait", () => Player.GameplayClockContainer.CurrentTime > 15000);
            AddAssert("health goes by the song's time", () => Player.HealthProcessor.Time.Current, () => Is.EqualTo(Player.GameplayClockContainer.CurrentTime).Within(100));
            AddStep("go back, as a rewind does", () =>
            {
                before = Player.HealthProcessor.Health.Value;
                Player.GameplayClockContainer.Seek(8000);
            });
            AddUntilStep("what was drained since is given back", () => Player.HealthProcessor.Health.Value, () => Is.GreaterThan(before + 0.01));
            AddAssert("before the next notes", () => Player.GameplayClockContainer.CurrentTime, () => Is.LessThan(40000));
        }

        /// <summary>
        /// A map made for a mode without numbers gets them the way osu! maps have them, not one count through the whole song (2026-12-23: "circles that are 100, 37").
        /// </summary>
        /// <param name="own">The mode it was made for.</param>
        /// <param name="gap">The time between its notes. A measure is 2000 ms.</param>
        /// <param name="inCombo">How many each combo should have.</param>
        [TestCase(1, 250, 8)]
        [TestCase(3, 250, 8)]
        [TestCase(3, 125, 8, Description = "16 in a measure: split in halves")]
        [TestCase(3, 500, 4)]
        [TestCase(3, 1000, 4, Description = "two in a measure: over two measures")]
        [TestCase(3, 2000, 3, Description = "one in a measure")]
        public void TestNumbersStartAgainInOsuAndCatch(int own, int gap, int inCombo)
        {
            // Every 8th is a long one, for the length of a normal note. In taiko that's a spinner, and osu! starts again after each of those by itself.
            var map = legacyMap(own, Enumerable.Range(0, 96).Select(i => 2000 + i * gap), 100);

            if (own == 1)
                map.HitObjects = map.HitObjects.Select(h => (HitObject)new ConvertHitCircle { StartTime = h.StartTime, Position = ((IHasPosition)h).Position, Samples = h.Samples }).ToList();

            bool[] before = map.HitObjects.Select(h => ((IHasCombo)h).NewCombo).ToArray();

            foreach (var mode in AllModesRuleset.SplitIntoModes(map).Where(m => m.PlaysIn!.OnlineID is 0 or 2))
            {
                var playable = new FlatWorkingBeatmap(mode).GetPlayableBeatmap(mode.PlaysIn!);
                var notes = playable.HitObjects.OfType<IHasComboInformation>().ToList();
                var combos = notes.GroupBy(n => n.ComboIndex).Select(c => c.ToList()).ToList();

                Assert.That(notes, Has.Count.EqualTo(96), mode.PlaysIn!.ShortName);
                Assert.That(combos.Select(c => c.Count), Has.All.EqualTo(inCombo), mode.PlaysIn.ShortName);
                Assert.That(combos.Select(c => ((HitObject)c[0]).StartTime % Math.Min(2000, gap * inCombo)), Has.All.EqualTo(0), $"{mode.PlaysIn.ShortName}: on the first beat of a measure, or half way");
            }

            Assert.That(map.HitObjects.Select(h => ((IHasCombo)h).NewCombo), Is.EqualTo(before), "the map itself stays as it is");
        }

        [Test]
        public void TestManiaMapsGoRoundTheMiddleInOsu()
        {
            var map = legacyMap(3);
            var osuMap = AllModesRuleset.SplitIntoModes(map).Single(m => m.PlaysIn!.OnlineID == 0);
            var places = osuMap.HitObjects.Cast<IHasPosition>().Select(h => h.Position).ToList();
            // Each column's direction from the middle.
            var directions = map.HitObjects.Zip(places, (note, place) => (column: ((IHasPosition)note).X, angle: Math.Round(Math.Atan2(place.Y - 192, place.X - 256), 3))).ToList();

            Assert.That(places.Select(p => Math.Round(p.Y)).Distinct().Count(), Is.GreaterThan(3), "not in a row");
            Assert.That(places, Has.All.Matches<Vector2>(p => p.X > 0 && p.X < 512 && p.Y > 0 && p.Y < 384), "on the playfield");
            Assert.That(directions.GroupBy(d => d.column).Select(g => g.Select(d => d.angle).Distinct().Count()), Has.All.EqualTo(1), "a column keeps its direction");
            Assert.That(directions.Select(d => d.angle).Distinct().Count(), Is.EqualTo(7), "each of the 7 its own");
        }

        [Test]
        public void TestTaikoMapsHaveDonsLeftAndKatsRightInOsu()
        {
            var map = legacyMap(1, Enumerable.Range(1, 40).Select(i => 1000 + i * 250));

            foreach (var (note, i) in map.HitObjects.Select((h, i) => (h, i)))
                note.Samples = i % 3 == 0 ? new List<HitSampleInfo> { new HitSampleInfo(HitSampleInfo.HIT_WHISTLE) } : new List<HitSampleInfo> { new HitSampleInfo(HitSampleInfo.HIT_NORMAL) };

            var osuMap = AllModesRuleset.SplitIntoModes(map).Single(m => m.PlaysIn!.OnlineID == 0);
            var circles = map.HitObjects.Zip(osuMap.HitObjects).Where(p => p.First is not IHasDuration).ToList();

            Assert.That(circles.Select(p => ((IHasPosition)p.Second).Position).Distinct().Count(), Is.GreaterThan(8), "not all on one spot: a place for each colour and each half beat of the measure");
            Assert.That(circles.Where(p => p.First.Samples.Any(s => s.Name == HitSampleInfo.HIT_WHISTLE)).Select(p => ((IHasPosition)p.Second).X), Has.All.GreaterThan(256), "kats on the right");
            Assert.That(circles.Where(p => p.First.Samples.All(s => s.Name == HitSampleInfo.HIT_NORMAL)).Select(p => ((IHasPosition)p.Second).X), Has.All.LessThan(256), "dons on the left");
        }

        [Test]
        public void TestOnlyThePracticeMapsAllModesDifficultyShows()
        {
            var allModes = new AllModesRuleset().RulesetInfo;
            var set = new BeatmapSetInfo { ID = PracticeMapUpdater.SET_ID };
            BeatmapInfo difficulty(RulesetInfo ruleset) => new BeatmapInfo(ruleset) { BeatmapSet = set };

            Assert.That(difficulty(allModes).AllowGameplayWithRuleset(allModes, true), "its all-modes difficulty");
            Assert.That(difficulty(PracticeMapBuilderTest.RulesetFor(0).RulesetInfo).AllowGameplayWithRuleset(allModes, true), Is.False, "not its osu! one");
            Assert.That(difficulty(PracticeMapBuilderTest.RulesetFor(3).RulesetInfo).AllowGameplayWithRuleset(allModes, true), Is.False, "nor its mania one");
            Assert.That(new BeatmapInfo(PracticeMapBuilderTest.RulesetFor(3).RulesetInfo).AllowGameplayWithRuleset(allModes, true), "other maps do");
        }

        [Test]
        public void TestPracticeMapStopsBetweenModes()
        {
            AddStep("the Practice map, playing", () =>
            {
                startPaused = false;
                ownMap = null;
            });
            AddStep("load the player", () => LoadPlayer(Array.Empty<Mod>()));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            var shown = new List<int>();
            osu.Framework.Threading.ScheduledDelegate? watch = null;

            AddStep("just before the second mode takes over", () =>
            {
                Player.GameplayClockContainer.Seek(drawable.TurnList[1].from - 300);
                // Every frame: which mode shows, so a flicker back to the one before is seen.
                watch = Scheduler.AddDelayed(() =>
                {
                    if (shown.Count == 0 || shown[^1] != drawable.Playing.Value)
                        shown.Add(drawable.Playing.Value);
                }, 0, true);
            });
            AddUntilStep("the second mode plays", () => drawable.Playing.Value, () => Is.EqualTo(drawable.TurnList[1].mode));
            AddAssert("with the song stopped", () => Player.GameplayClockContainer.IsRunning, () => Is.False);
            AddUntilStep("then it plays on", () => Player.GameplayClockContainer.IsRunning);
            AddUntilStep("a second on", () => Player.GameplayClockContainer.CurrentTime > drawable.TurnList[1].from + 1000);
            AddStep("stop watching", () => watch?.Cancel());
            AddAssert("the mode changed once, with no flicker back", () => shown, () => Is.EqualTo(new[] { drawable.TurnList[0].mode, drawable.TurnList[1].mode }));
        }

        /// <summary>
        /// Where a part has to be done perfectly, the mode's name says so, also if the mode plays already (2026-12-24: "when it switches to a SS part in the practice map to show like
        /// mania SS part for all the mods for exemple 6 K SS or some shit").
        /// </summary>
        [Test]
        public void TestTheNameSaysWhereAnSSIsNeeded()
        {
            string? shown() => Player.ChildrenOfType<OsuSpriteText>().FirstOrDefault(t => t.Alpha > 0 && t.Font.Size == 64)?.Text.ToString();
            var said = new List<string?>();

            AddStep("osu! twice, then mania, of which the second and third need an SS, the third with Hidden", () =>
            {
                startPaused = false;
                ownMap = ruleset =>
                {
                    using var reader = new LineBufferedReader(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
                    var map = osu.Game.Beatmaps.Formats.Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
                    double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();

                    var sources = new[] { (mode: 0, ss: false), (mode: 0, ss: true), (mode: 3, ss: true), (mode: 3, ss: false) }.Select((p, i) =>
                    {
                        var modeRuleset = PracticeMapBuilderTest.RulesetFor(p.mode);
                        var spot = new PracticeSpots.Spot("a", starts[40 + i * 60], starts[40 + i * 60 + 8], default, Foundation: p.ss, Hidden: i == 2 ? true : null);
                        return (new PracticeMapBuilder.Source(spot, new FlatWorkingBeatmap(map).GetPlayableBeatmap(modeRuleset.RulesetInfo)), modeRuleset.RulesetInfo);
                    }).ToList();

                    return PracticeMapBuilder.BuildAllModes(sources, ruleset).beatmap;
                };
                said.Clear();
            });
            AddStep("load the player", () => LoadPlayer(new Mod[] { new AllModesModRewindOverloadOnMiss() }));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            // Nobody plays, and it would go back for every note.
            AddStep("no rewinds", () => drawable.HasReplayLoaded.Value = true);
            AddAssert("four turns", () => drawable.TurnList.Select(t => t.mode), () => Is.EqualTo(new[] { 0, 0, 1, 1 }));

            for (int i = 1; i < 4; i++)
            {
                int turn = i;
                AddStep($"just before turn {turn + 1}", () => Player.GameplayClockContainer.Seek(drawable.TurnList[turn].from - 200));
                AddUntilStep("the song stops", () => !Player.GameplayClockContainer.IsRunning && shown() != null);
                AddStep("what it says", () => said.Add(shown()));
                AddUntilStep("and plays on", () => Player.GameplayClockContainer.IsRunning && shown() == null);
            }

            string[] names = null!;
            AddStep("the modes' names", () => names = DrawableAllModesRuleset.NamesOf(Player.GameplayState.Beatmap).ToArray());
            AddAssert("the name with SS where it's needed", () => said, () => Is.EqualTo(new[] { $"{names[0]} SS", $"{names[1]} SS Hidden", names[1] }));
        }

        [Test]
        public void TestASkipIntoAPartTakesItsModeAlong()
        {
            var behind = new List<string>();
            osu.Framework.Threading.ScheduledDelegate? watch = null;

            // As auto-skip: frame-stable play off for the frame of the jump.
            void skipTo(double time)
            {
                bool was = Player.DrawableRuleset.FrameStablePlayback;
                Player.DrawableRuleset.FrameStablePlayback = false;
                Player.GameplayClockContainer.Seek(time);
                Scheduler.Add(() => Player.DrawableRuleset.FrameStablePlayback = was, false);
            }

            // As the released game: a far jump only goes through with frame-stable play off.
            AddStep("strict clock jumps", () => FrameStabilityContainer.StrictClockJumpsInTests = true);
            AddStep("the Practice map", () =>
            {
                startPaused = false;
                ownMap = null;
            });
            AddStep("load the player", () => LoadPlayer(Array.Empty<Mod>()));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddStep("skip to before mania's part", () => skipTo(drawable.TurnList.First(t => t.mode == 3).from - 2000));
            AddUntilStep("plays a bit", () => Player.GameplayClockContainer.CurrentTime > drawable.TurnList.First(t => t.mode == 3).from - 1500);
            AddStep("skip into mania's part", () =>
            {
                skipTo(drawable.TurnList.First(t => t.mode == 3).from + 700);
                watch = Scheduler.AddDelayed(() =>
                {
                    var mode = drawable.Modes[drawable.Playing.Value];
                    double song = Player.GameplayClockContainer.CurrentTime;

                    if (drawable.Playing.Value == 3 && Math.Abs(mode.FrameStableClock.CurrentTime - song) > 100)
                        behind.Add($"{mode.FrameStableClock.CurrentTime:0} at {song:0}");
                }, 0, true);
            });
            AddUntilStep("the song stops for the mode's name", () => !Player.GameplayClockContainer.IsRunning);
            AddUntilStep("and plays on", () => Player.GameplayClockContainer.IsRunning);
            AddUntilStep("two seconds on", () => Player.GameplayClockContainer.CurrentTime > drawable.TurnList.First(t => t.mode == 3).from + 2700);
            AddStep("stop watching", () => watch?.Cancel());
            AddAssert("mania was with the song, after the first frame", () => behind.Skip(1), () => Is.Empty);
        }

        [Test]
        public void TestModesCanBeLeftOut()
        {
            var map = legacyMap(0);
            var ruleset = new AllModesRuleset();

            Assert.That(AllModesRuleset.SplitIntoModes(map, null, new[] { 1, 3 }).Select(m => m.PlaysIn!.OnlineID), Is.EqualTo(new[] { 0, 2 }), "taiko and mania left out");

            var played = new FlatWorkingBeatmap(map).GetPlayableBeatmap(ruleset.RulesetInfo, new[] { ruleset.CreateModFromAcronym("XT")!, ruleset.CreateModFromAcronym("XM")! });
            Assert.That(played.ModeBeatmaps.Select(m => m.PlaysIn!.OnlineID), Is.EqualTo(new[] { 0, 2 }), "by the mods");
            Assert.That(played.ModeBeatmaps.Select(m => m.HitObjects.Count), Has.All.EqualTo(map.HitObjects.Count), "each still the whole map");

            played = new FlatWorkingBeatmap(map).GetPlayableBeatmap(ruleset.RulesetInfo, new[] { ruleset.CreateModFromAcronym("XO")!, ruleset.CreateModFromAcronym("RM")! });
            Assert.That(played.ModeBeatmaps.Select(m => m.PlaysIn!.OnlineID), Is.EquivalentTo(new[] { 1, 2, 3 }), "with Random Modes too");
        }

        [Test]
        public void TestAtMostTwoModesLeftOut()
        {
            var ruleset = new AllModesRuleset();
            Mod mod(string acronym) => ruleset.CreateModFromAcronym(acronym)!;
            var two = new[] { mod("XT"), mod("XM") };

            Assert.That(ModUtils.CheckCompatibleSet(two), "two can be");
            Assert.That(ModUtils.CheckCompatibleSet(two.Append(mod("XO")), out var invalid), Is.False, "three can't");
            Assert.That(invalid!.Select(m => m.Acronym), Is.EqualTo(new[] { "XO" }), "the one past two goes");
            Assert.That(ModUtils.CheckCompatibleSet(two.Append(mod("RM")).Append(mod("HD"))), "the others go with them");

            var overlay = new PickingOverlay();
            Assert.That(overlay.Pick(new[] { two[0] }, two).Select(m => m.Acronym), Is.EqualTo(new[] { "XT", "XM" }), "a second pick");
            Assert.That(overlay.Pick(two, two.Append(mod("XO")).ToArray()).Select(m => m.Acronym), Is.EqualTo(new[] { "XT", "XM" }), "a third pick is refused");
            Assert.That(overlay.Pick(new[] { two[0] }, new[] { mod("XO") }).Select(m => m.Acronym), Is.EqualTo(new[] { "XO" }), "one taken off and another picked");
        }

        [Test]
        public void TestPracticeMapLeavesOutModes()
        {
            ownMap = null;
            var ruleset = new AllModesRuleset();
            var built = CreateBeatmap(ruleset.RulesetInfo);
            var played = new FlatWorkingBeatmap(built).GetPlayableBeatmap(ruleset.RulesetInfo, new[] { ruleset.CreateModFromAcronym("XT")! });
            var kept = played.ModeBeatmaps.SelectMany(m => m.HitObjects).Select(h => h.StartTime).ToList();
            var taikoBetween = built.ModeBeatmaps.Single(m => m.BeatmapInfo.Ruleset.OnlineID == 1).HitObjects.Select(h => h.StartTime).Where(t => t > kept.Min() && t < kept.Max()).ToList();

            Assert.That(played.ModeBeatmaps.Select(AllModesRuleset.ModeOf).Select(r => r.OnlineID), Is.EqualTo(new[] { 0, 2, 3 }), "no taiko");
            Assert.That(played.HitObjects.Select(h => h.StartTime), Is.EquivalentTo(kept.Distinct()), "nothing to hit where taiko was");
            Assert.That(taikoBetween, Is.Not.Empty, "a taiko part between the others");
            Assert.That(taikoBetween.Count(t => played.Breaks.Any(b => b.Contains(t))), Is.EqualTo(taikoBetween.Count), "where it was is a break, which can be skipped");
            Assert.That(kept.Count(t => played.Breaks.Any(b => b.Contains(t))), Is.Zero, "and only there");
        }

        private partial class PickingOverlay : UserModSelectOverlay
        {
            public IReadOnlyList<Mod> Pick(IReadOnlyList<Mod> before, IReadOnlyList<Mod> after) => ComputeNewModsFromSelection(before, after);
        }

        private static Beatmap legacyMap(int own, IEnumerable<int>? times = null, int holdLength = 200)
        {
            var lines = new List<string> { "osu file format v14", "", "[General]", $"Mode: {own}", "", "[Difficulty]", "CircleSize:7", "OverallDifficulty:8", "", "[TimingPoints]", "0,500,4,2,0,100,1,0", "", "[HitObjects]" };
            int n = 0;

            foreach (int t in times ?? Enumerable.Range(0, 396).Select(i => 1000 + i * 250))
            {
                int x = 36 + n % 7 * 73;
                lines.Add(n % 8 == 0 ? $"{x},192,{t},128,0,{t + holdLength}:0:0:0:0:" : $"{x},192,{t},1,0,0:0:0:0:");
                n++;
            }

            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", lines)));
            using var reader = new LineBufferedReader(stream);
            var map = osu.Game.Beatmaps.Formats.Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
            map.BeatmapInfo.Ruleset = PracticeMapBuilderTest.RulesetFor(own).RulesetInfo;
            map.BeatmapInfo.MD5Hash = "x";
            return map;
        }

        [Test]
        public void TestEveryModOfTheModes()
        {
            var ruleset = new AllModesRuleset();
            var mods = ruleset.CreateAllMods().ToList();
            string[] acronyms = mods.Select(m => m.Acronym).ToArray();
            Mod mod(string acronym) => mods.Single(m => m.Acronym == acronym);

            Assert.That(acronyms, Is.Unique);
            Assert.That(acronyms, Is.SupersetOf(new[] { "NF", "EZ", "HR", "HD", "DT", "HT", "FL", "SD", "RD", "4K", "7K", "RW", "RS", "RO", "OS" }));
            Assert.That(acronyms, Has.None.EqualTo("AT").And.None.EqualTo("CN"), "no replays of each mode");

            Assert.That(ModUtils.CheckCompatibleSet(new[] { mod("HD"), mod("HR"), mod("RO") }), Is.True);
            Assert.That(ModUtils.CheckCompatibleSet(new[] { mod("EZ"), mod("HR") }), Is.False);
            Assert.That(ModUtils.CheckCompatibleSet(new[] { mod("RO"), mod("SD") }), Is.False);
            Assert.That(ModUtils.CheckCompatibleSet(new[] { mod("RO"), mod("RW") }), Is.False);
            Assert.That(ModUtils.CheckCompatibleSet(new[] { mod("NF"), mod("SD") }), Is.False);

            Assert.That(ruleset.CreateModFromAcronym("HD"), Is.EqualTo(mod("HD")), "made again by its name");
            Assert.That(mod("HD").DeepClone(), Is.EqualTo(mod("HD")));

            var hidden = (IHasModeMods)mod("HD").DeepClone();
            Assert.That(Enumerable.Range(0, 4).Select(i => hidden.ModsFor(PracticeMapBuilderTest.RulesetFor(i), PracticeMapBuilderTest.RulesetFor(i).ShortName).Single().GetType().Namespace),
                Is.EqualTo(namespaces.Select(n => $"osu.Game.Rulesets.{n}.Mods")), "each mode plays its own");
            Assert.That(((IHasModeMods)mod("4K").DeepClone()).ModsFor(PracticeMapBuilderTest.RulesetFor(0), "osu"), Is.Empty, "only modes that have it");
        }

        [Test]
        public void TestAnyMapPlaysThroughInEachModeWithEveryMod()
        {
            double firstNote = 0;

            AddStep("classic skin", () => skins.CurrentSkinInfo.Value = skins.DefaultClassicSkin.SkinInfo);
            // As the released game: a far jump of the song's time only goes through with frame-stable play off for it.
            AddStep("strict clock jumps", () => FrameStabilityContainer.StrictClockJumpsInTests = true);
            AddStep("an osu! map, with HD and DT", () =>
            {
                startPaused = false;
                ownMap = _ =>
                {
                    using var reader = new LineBufferedReader(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
                    var map = osu.Game.Beatmaps.Formats.Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
                    map.BeatmapInfo.Ruleset = PracticeMapBuilderTest.RulesetFor(0).RulesetInfo;
                    // Short, so four laps fit in a test.
                    double end = map.HitObjects[40].StartTime;
                    map.HitObjects.RemoveAll(h => h.StartTime > end);
                    firstNote = map.HitObjects[0].StartTime;
                    return map;
                };
            });
            AddStep("load the player with it", () =>
            {
                var ruleset = new AllModesRuleset();
                // The test's player adds No Fail itself.
                LoadPlayer(new[] { ruleset.CreateModFromAcronym("HD")!, ruleset.CreateModFromAcronym("DT")! });
            });
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddAssert("a playfield for each mode, in order", () => drawable.Modes.Select(m => m.Ruleset.RulesetInfo.OnlineID), () => Is.EqualTo(new[] { 0, 1, 2, 3 }));
            AddAssert("each with its own Hidden", () => drawable.Modes.Select(m => m.Mods.Single(x => x.Acronym == "HD").GetType().Namespace!.Split('.')[3]), () => Is.EqualTo(namespaces));
            AddAssert("music at DT's speed from the start", () => Player.GameplayClockContainer.AdjustmentsFromMods.AggregateTempo.Value * Player.GameplayClockContainer.AdjustmentsFromMods.AggregateFrequency.Value, () => Is.EqualTo(1.5).Within(0.01));
            AddAssert("osu! plays first", () => drawable.Playing.Value, () => Is.Zero);
            AddUntilStep("in the classic skin", () => legacyDrawablesIn(0), () => Is.GreaterThan(0));
            AddAssert("the others wait at the start", () => drawable.Modes.Skip(1).Select(m => m.FrameStableClock.CurrentTime), () => Has.All.LessThan(firstNote));

            for (int i = 1; i < 4; i++)
            {
                int lap = i;

                AddUntilStep($"{PracticeMapBuilderTest.RulesetFor(lap).ShortName} plays after the whole map", () => drawable.Playing.Value, () => Is.EqualTo(lap));
                AddAssert("from the start of the song", () => Player.GameplayClockContainer.CurrentTime, () => Is.LessThan(firstNote));
                AddAssert("after a pause", () => Player.GameplayClockContainer.IsRunning, () => Is.False);
                AddAssert("the mode before stays where it ended", () => drawable.Modes[lap - 1].FrameStableClock.CurrentTime, () => Is.GreaterThan(firstNote));
                AddUntilStep("then plays on", () => Player.GameplayClockContainer.IsRunning);
                AddUntilStep("its notes follow the song", () => drawable.Modes[lap].FrameStableClock.CurrentTime, () => Is.EqualTo(Player.GameplayClockContainer.CurrentTime).Within(50).And.GreaterThan(firstNote - 3000));
                AddUntilStep("in the classic skin", () => legacyDrawablesIn(lap), () => Is.GreaterThan(0));
            }

            AddUntilStep("done after the last mode", () => Player.GameplayState.HasCompleted);
            AddAssert("every note of every mode judged", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("default skin again", () => skins.CurrentSkinInfo.SetDefault());
        }

        [TearDown]
        public void LooseClockJumpsAgain()
        {
            FrameStabilityContainer.StrictClockJumpsInTests = false;
            showResults = false;
        }

        private int legacyDrawablesIn(int mode) => drawable.Modes[mode].ChildrenOfType<Drawable>().Count(d => d.GetType().Namespace?.EndsWith(".Skinning.Legacy", StringComparison.Ordinal) == true);

        [Test]
        public void TestTurns()
        {
            var turns = DrawableAllModesRuleset.Turns(new[] { (1000.0, 2000.0, 0), (5000.0, 6000.0, 1), (7000.0, 7500.0, 1), (9000.0, 9500.0, 0) });

            Assert.That(turns, Is.EqualTo(new[] { (double.NegativeInfinity, 0), (2000.0, 1), (7500.0, 0) }));
            Assert.That(new[] { 0.0, 1900, 2000, 7400, 7600 }.Select(t => DrawableAllModesRuleset.ModeAt(turns, t)), Is.EqualTo(new[] { 0, 0, 1, 1, 0 }));
            Assert.That(new[] { 0.0, 2000, 5000, 9000 }.Select(t => DrawableAllModesRuleset.TurnStart(turns, t)), Is.EqualTo(new[] { double.NegativeInfinity, 2000, 2000, 7500 }));

            // Never later than the first note, whatever the music before it.
            Assert.That(DrawableAllModesRuleset.Turns(new[] { (1000.0, 5600.0, 0), (5000.0, 6000.0, 1) })[1].from, Is.EqualTo(5000));
        }
    }
}
