// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Extensions;
using osu.Framework.Extensions.ObjectExtensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Logging;
using osu.Framework.Screens;
using osu.Framework.Testing;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterface;
using osu.Game.Overlays.Notifications;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play;
using osu.Game.Screens.Play.HUD;
using osu.Game.Screens.Ranking;
using osu.Game.Screens.Select;
using osu.Game.Screens.Select.Filter;
using osu.Game.Tests.Beatmaps.IO;
using osuTK;
using osuTK.Input;

namespace osu.Game.Tests.Visual.Navigation
{
    public partial class TestScenePracticeMap : OsuGameTestScene
    {
        private PracticeMapUpdater updater = null!;

        private BeatmapInfo practice => practiceIn("osu");

        private BeatmapInfo practiceIn(string ruleset) => Game.Realm.Run(r =>
        {
            r.Refresh();
            return r.Find<BeatmapInfo>(r.Find<BeatmapSetInfo>(PracticeMapUpdater.SET_ID)!.Beatmaps.Single(b => b.Ruleset.ShortName == ruleset).ID)!.Detach();
        });

        private void update()
        {
            Task update = null!;
            AddStep("update", () => update = Task.Run(() => updater.Update()));
            AddUntilStep("updated", () => update.IsCompleted);
            AddAssert("without an error", () => update.Exception, () => Is.Null);
        }

        /// <summary>
        /// The whole way: empty, then filled while it's selected in the song list, then played.
        /// </summary>
        [Test]
        public void TestFillsWhileSelectedAndCanBePlayed()
        {
            BeatmapSetInfo song = null!;
            SoloSongSelect songSelect = null!;

            AddUntilStep("the updater is there", () => (updater = Game.ChildrenOfType<PracticeMapUpdater>().FirstOrDefault()!)?.IsLoaded == true);
            AddStep("a map", () => song = BeatmapImportHelper.LoadOszIntoOsu(Game).GetResultSafely());
            update();

            PushAndConfirm(() => songSelect = new SoloSongSelect());
            AddUntilStep("songs are listed", () => !songSelect.IsFiltering);
            AddStep("select Practice", () => Game.Beatmap.Value = Game.BeatmapManager.GetWorkingBeatmap(practice));
            AddWaitStep("wait", 5);
            AddAssert("it's selected", () => Game.Beatmap.Value.BeatmapInfo.ID, () => Is.EqualTo(practice.ID));

            AddStep("start it", () => InputManager.Key(Key.Enter));
            AddUntilStep("it says why it can't be played", () => Game.Notifications.ChildrenOfType<SimpleNotification>().Any(n => n.Text.ToString().Contains("Nothing to learn yet")));
            AddUntilStep("back at the songs", () => songSelect.IsCurrentScreen());

            AddStep("get stuck twice", () => writePlay(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0)));
            update();
            AddUntilStep("the selected map has the parts", () => Game.Beatmap.Value.BeatmapInfo.ID == practice.ID && Game.Beatmap.Value.Beatmap.PracticeParts.Select(p => (p.Map, p.Start)).Distinct().Count() == 2);
            AddAssert("and its song", () => Game.Beatmap.Value.Track.Length, () => Is.GreaterThan(3000));

            AddStep("with Rewind Overload", () => Game.SelectedMods.Value = new Mod[] { new OsuModRewindOverloadOnMiss(), new OsuModMuted() });
            AddStep("start it", () => InputManager.Key(Key.Enter));

            AddUntilStep("playing", () => (Game.ScreenStack.CurrentScreen as Player)?.IsLoaded == true);
            AddAssert("with the parts", () => ((Player)Game.ScreenStack.CurrentScreen).GameplayState.Beatmap.PracticeParts.Select(p => (p.Map, p.Start)).Distinct().Count(), () => Is.EqualTo(2));
            AddUntilStep("the first note was tried", () => ((Player)Game.ScreenStack.CurrentScreen).GameplayState.Mods.OfType<ModRewind>().Single().Rewinds, () => Is.GreaterThan(0));
            AddAssert("recorded with the parts", () =>
            {
                using var stream = Game.Storage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open);
                using var reader = new StreamReader(stream.AsNonNull());
                return reader.ReadToEnd().Split('\n').Last(l => l.StartsWith("{\"t\":\"play\"", System.StringComparison.Ordinal));
            }, () => Does.Contain(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0).MD5Hash));
        }

        /// <summary>
        /// While the Practice map is made again before it starts ("Updating"), nothing plays: also not when they pause and go on. It played on into the next part,
        /// which said its keys (2026-12-19: "if i press pause it starts playing while its updating", "5K,7K , etc should not apear while its updating").
        /// </summary>
        /// <param name="everyMode">In the map of every mode with only taiko on: its first note comes after the osu! parts, so there's an intro to skip (2026-12-23: "why its showing skip while its updating").</param>
        [TestCase(false)]
        [TestCase(true)]
        public void TestNothingPlaysWhileItsUpdating(bool everyMode)
        {
            BeatmapSetInfo song = null!;
            SoloSongSelect songSelect = null!;
            Player player = null!;
            var made = new TaskCompletionSource();

            AddUntilStep("the updater is there", () => (updater = Game.ChildrenOfType<PracticeMapUpdater>().FirstOrDefault()!)?.IsLoaded == true);
            AddStep("a map", () => song = BeatmapImportHelper.LoadOszIntoOsu(Game).GetResultSafely());
            AddUntilStep("its notes are there", () => Game.BeatmapManager.GetWorkingBeatmap(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0)).Beatmap.HitObjects.Count, () => Is.GreaterThan(120));
            AddStep("stuck in it", () => writePlay(everyMode
                ? new[] { song.Beatmaps.First(b => b.Ruleset.OnlineID == 0), song.Beatmaps.First(b => b.Ruleset.OnlineID == 1) }
                : new[] { song.Beatmaps.First(b => b.Ruleset.OnlineID == 0) }));
            update();

            PushAndConfirm(() => songSelect = new SoloSongSelect());
            AddUntilStep("songs are listed", () => !songSelect.IsFiltering);
            AddStep("select Practice", () =>
            {
                var selected = practiceIn(everyMode ? AllModesRuleset.SHORT_NAME : "osu");
                Game.Ruleset.Value = selected.Ruleset;
                Game.Beatmap.Value = Game.BeatmapManager.GetWorkingBeatmap(selected);
            });
            AddWaitStep("wait", 5);
            AddUntilStep("songs of that mode are listed", () => !songSelect.IsFiltering);
            AddAssert("it's selected", () => Game.Beatmap.Value.BeatmapInfo.ID, () => Is.EqualTo(practiceIn(everyMode ? AllModesRuleset.SHORT_NAME : "osu").ID));

            if (everyMode)
                AddStep("only taiko", () => Game.SelectedMods.Value = new Mod[] { new AllModesModNoOsu() });
            else
                AddStep("with Rewind Overload", () => Game.SelectedMods.Value = new Mod[] { new OsuModRewindOverloadOnMiss(), new OsuModMuted() });

            AddStep("it's made from an older record, and takes a while", () =>
            {
                updater.BehindInTests = true;
                updater.RoundsWaitFor = made.Task;
            });
            AddStep("start it", () => InputManager.Key(Key.Enter));
            AddUntilStep("it says it's updating", () => (player = (Game.ScreenStack.CurrentScreen as Player)!)?.IsLoaded == true
                                                         && player.ChildrenOfType<OsuSpriteText>().Any(t => t.Text.ToString() == "Updating"));

            loadingCircleTurns(() => player);
            AddAssert("the player waits for it", () => updater.WaitedForInTests, () => Is.True);
            AddAssert("an intro to skip once it plays", () => player.ChildrenOfType<GameplayClockContainer>().First().GameplayStartTime > MasterGameplayClockContainer.MINIMUM_SKIP_TIME, () => Is.EqualTo(everyMode));
            AddAssert("nothing plays while it updates", () => player.ChildrenOfType<GameplayClockContainer>().First().IsRunning, () => Is.False);
            AddAssert("not paused either", () => player.ChildrenOfType<GameplayClockContainer>().First().IsPaused.Value, () => Is.True);

            AddStep("move the mouse", () => InputManager.MoveMouseTo(player.ScreenSpaceDrawQuad.Centre + new Vector2(50)));
            AddStep("and again", () => InputManager.MoveMouseTo(player.ScreenSpaceDrawQuad.Centre));
            AddAssert("nothing to skip", () => player.ChildrenOfType<SkipOverlay>().Any(s => s.IsPresent && s.IsButtonVisible), () => Is.False);
            AddStep("press skip", () => InputManager.Key(Key.Space));
            AddAssert("nothing skipped", () => player.ChildrenOfType<SkipOverlay>().Sum(s => s.SkipCount), () => Is.Zero);

            AddStep("pause", () => player.Pause());
            AddUntilStep("paused", () => player.ChildrenOfType<PauseOverlay>().Single().State.Value, () => Is.EqualTo(Visibility.Visible));
            AddAssert("\"Updating\" is under the pause menu", () =>
            {
                var pause = player.ChildrenOfType<PauseOverlay>().Single();
                var updating = player.ChildrenOfType<OsuSpriteText>().Single(t => t.Text.ToString() == "Updating");
                var layer = (Container)pause.Parent!;
                return layer.IndexOf(layer.Children.Single(c => c == updating || c.ChildrenOfType<OsuSpriteText>().Contains(updating))) < layer.IndexOf(pause);
            });
            loadingCircleTurns(() => player);
            AddStep("go on", () => player.Resume());
            AddUntilStep("the pause menu is gone", () => player.ChildrenOfType<PauseOverlay>().Single().State.Value, () => Is.EqualTo(Visibility.Hidden));
            AddWaitStep("a while", 10);
            AddAssert("still nothing plays", () => player.ChildrenOfType<GameplayClockContainer>().First().IsRunning, () => Is.False);

            AddStep("pause again", () => player.Pause());
            AddStep("it's made", () =>
            {
                updater.BehindInTests = false;
                made.SetResult();
            });
            AddUntilStep("it doesn't play under the pause menu", () =>
            {
                var current = Game.ScreenStack.CurrentScreen as Player;
                return current != null && current.IsLoaded && current.ChildrenOfType<OsuSpriteText>().All(t => t.Text.ToString() != "Updating") && !loadingCircles(current).Any()
                       && (current != player || !current.ChildrenOfType<GameplayClockContainer>().First().IsRunning);
            });
            // Made from the same record it's the same map, so the same player goes on.
            AddAssert("an intro can be skipped again", () => !everyMode || Game.ScreenStack.CurrentScreen != player || player.ChildrenOfType<SkipOverlay>().Any(s => s.IsPresent), () => Is.True);
            AddStep("go on", () => ((Player)Game.ScreenStack.CurrentScreen).Resume());
            AddUntilStep("now it plays", () => (Game.ScreenStack.CurrentScreen as Player)?.ChildrenOfType<GameplayClockContainer>().FirstOrDefault()?.IsRunning == true);
        }

        private static IEnumerable<LoadingSpinner> loadingCircles(Player player) => player.ChildrenOfType<LoadingSpinner>().Where(c => c.IsPresent);

        /// <summary>
        /// The game's loading circle is below "Updating" and turns, though the song and its clock stand still (2026-12-30: "add a loading circle below the upating to show that its working").
        /// </summary>
        private void loadingCircleTurns(Func<Player> player)
        {
            float before = 0;

            AddUntilStep("a loading circle below it", () =>
            {
                var updating = player().ChildrenOfType<OsuSpriteText>().Single(t => t.Text.ToString() == "Updating").ScreenSpaceDrawQuad;
                return loadingCircles(player()).SingleOrDefault(c => c.Alpha > 0.9f)?.ScreenSpaceDrawQuad is Quad circle
                       && circle.TopLeft.Y >= updating.BottomLeft.Y && Math.Abs(circle.Centre.X - updating.Centre.X) < 1;
            });

            for (int i = 0; i < 3; i++)
            {
                AddStep("look at it", () => before = turned());
                AddUntilStep("it turns", turned, () => Is.Not.EqualTo(before).Within(5));
            }

            float turned() => loadingCircles(player()).Single().ChildrenOfType<SpriteIcon>().Single().Rotation;
        }

        /// <summary>
        /// At the end of a part the map is made again if that's worth it, and goes on as the new one (2026-12-24: "make it so the practice map can do a update if it find it that it needs
        /// one after the end of a section"). Not while they're paused. If it can't be made, the one there is starts again.
        /// </summary>
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void TestIsMadeAgainAfterAPart(bool paused, bool fails)
        {
            BeatmapSetInfo song = null!;
            SoloSongSelect songSelect = null!;
            Player player = null!;
            ModRewind rewind = null!;
            bool worth = false;
            int asked = 0;
            var made = new TaskCompletionSource();

            AddUntilStep("the updater is there", () => (updater = Game.ChildrenOfType<PracticeMapUpdater>().FirstOrDefault()!)?.IsLoaded == true);
            AddStep("a map", () => song = BeatmapImportHelper.LoadOszIntoOsu(Game).GetResultSafely());
            AddUntilStep("its notes are there", () => Game.BeatmapManager.GetWorkingBeatmap(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0)).Beatmap.HitObjects.Count, () => Is.GreaterThan(120));
            AddStep("stuck in it", () => writePlay(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0)));
            update();

            PushAndConfirm(() => songSelect = new SoloSongSelect());
            AddUntilStep("songs are listed", () => !songSelect.IsFiltering);
            AddStep("select Practice", () => Game.Beatmap.Value = Game.BeatmapManager.GetWorkingBeatmap(practice));
            AddWaitStep("wait", 5);
            AddAssert("it's selected", () => Game.Beatmap.Value.BeatmapInfo.ID, () => Is.EqualTo(practice.ID));
            AddStep("with Rewind Overload", () => Game.SelectedMods.Value = new Mod[] { new OsuModRewindOverloadOnMiss(), new OsuModMuted() });
            AddStep("making it takes a while", () =>
            {
                updater.RoundsWaitFor = made.Task;
                updater.WorthMakingAgainInTests = (played, _) =>
                {
                    asked += played.Count;
                    return worth;
                };
            });

            AddStep("start it", () => InputManager.Key(Key.Enter));
            AddUntilStep("playing", () => (player = (Game.ScreenStack.CurrentScreen as Player)!)?.IsLoaded == true);
            AddUntilStep("the first note was tried", () => (rewind = player.GameplayState.Mods.OfType<ModRewind>().Single()).Rewinds, () => Is.GreaterThan(0));

            void partIsOver()
            {
                rewind.PartEnding!(2000);
                rewind.PartOver!();
            }

            AddStep("a part is over", partIsOver);
            AddUntilStep("it's asked with what was played", () => asked, () => Is.EqualTo(1));
            AddWaitStep("a while", 5);
            AddAssert("not worth it: it plays on", () => updating(player), () => Is.False);

            AddStep("another is, and it's worth it", () =>
            {
                worth = true;
                partIsOver();
            });
            AddUntilStep("it says it's updating", () => updating(player));
            loadingCircleTurns(() => player);
            AddAssert("the player waits for it", () => updater.WaitedForInTests, () => Is.True);
            AddAssert("nothing plays", () => clockOf(player).IsRunning, () => Is.False);
            AddAssert("the play's record is over", () => (string?)record()[^1]["t"] == "end" && (bool?)record()[^1]["update"] == true);
            AddStep("another part can't start a second one", partIsOver);
            AddWaitStep("a while", 5);
            AddAssert("one end in the record", () => record().Count(l => (string?)l["t"] == "end" && l["update"] != null), () => Is.EqualTo(1));

            if (paused)
            {
                AddStep("pause", () => player.Pause());
                AddUntilStep("paused", () => player.ChildrenOfType<PauseOverlay>().Single().State.Value, () => Is.EqualTo(Visibility.Visible));
            }

            AddStep("it's made", () =>
            {
                worth = false;

                if (fails)
                    made.SetException(new InvalidOperationException("no room left"));
                else
                    made.SetResult();
            });

            if (paused)
            {
                AddUntilStep("done updating", () => updating(player), () => Is.False);
                AddWaitStep("a while", 5);
                AddAssert("still paused", () => Game.ScreenStack.CurrentScreen == player && !clockOf(player).IsRunning);
                AddStep("go on", () => player.Resume());
            }

            AddUntilStep("the new one plays", () => Game.ScreenStack.CurrentScreen is Player next && next != player && next.IsLoaded && clockOf(next).IsRunning);
            AddAssert("without updating again", () => updating((Player)Game.ScreenStack.CurrentScreen), () => Is.False);
            AddAssert("it's the newest one", () => Game.Beatmap.Value.BeatmapInfo.Hash, () => Is.EqualTo(practice.Hash));
            AddUntilStep("its first note was tried", () => ((Player)Game.ScreenStack.CurrentScreen).GameplayState.Mods.OfType<ModRewind>().Single().Rewinds, () => Is.GreaterThan(0));

            // Something written after that would make the new map one from an older record, and it would be made once more before it starts.
            AddAssert("nothing was recorded in between", () =>
            {
                var lines = record();
                int end = lines.FindIndex(l => (bool?)l["update"] == true);
                return (string?)lines[end + 1]["t"];
            }, () => Is.EqualTo("play"));

            static bool updating(Player player) => player.ChildrenOfType<OsuSpriteText>().Any(t => t.Text.ToString() == "Updating");
            static GameplayClockContainer clockOf(Player player) => player.ChildrenOfType<GameplayClockContainer>().First();

            List<JObject> record()
            {
                using var stream = Game.Storage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open);
                using var reader = new StreamReader(stream.AsNonNull());
                return reader.ReadToEnd().Split('\n').Where(l => l.Trim().Length > 0).Select(JObject.Parse).ToList();
            }
        }

        /// <summary>
        /// With Continuous Play and the songs sorted by Practice, the next map of the list starts when one ends, also after the Practice map (2026-12-28: "it goes to the next map not the practice map
        /// again for the practice sort"). Leaving selects where they got to: the Practice map is in the list more than once.
        /// </summary>
        [TestCase(LeavesAt.TheUpdate)]
        [TestCase(LeavesAt.ThePracticeMap, PausedAtTheUpdate.UntilItsMade)]
        [TestCase(LeavesAt.ThePracticeMap, PausedAtTheUpdate.Shortly)]
        [TestCase(LeavesAt.ThePracticeMap, PausedAtTheUpdate.ToRetry)]
        [TestCase(LeavesAt.ThePracticeMap)]
        [TestCase(LeavesAt.TheOneAfterIt)]
        public void TestPlaysTheListOneAfterTheOther(LeavesAt leaves, PausedAtTheUpdate paused = PausedAtTheUpdate.Never)
        {
            BeatmapSetInfo song = null!;
            SoloSongSelect songSelect = null!;
            Player player = null!;
            GroupedBeatmap[] list = null!;
            int at = 0;
            var made = new TaskCompletionSource();

            AddUntilStep("the updater is there", () => (updater = Game.ChildrenOfType<PracticeMapUpdater>().FirstOrDefault()!)?.IsLoaded == true);
            AddStep("a map", () => song = BeatmapImportHelper.LoadOszIntoOsu(Game).GetResultSafely());
            AddUntilStep("its notes are there", () => Game.BeatmapManager.GetWorkingBeatmap(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0)).Beatmap.HitObjects.Count, () => Is.GreaterThan(120));
            AddStep("stuck in the first", () => writePlay(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0)));

            AddStep("sorted by Practice", () => Game.LocalConfig.SetValue(OsuSetting.SongSelectSortingMode, SortMode.Practice));
            PushAndConfirm(() => songSelect = new SoloSongSelect());
            AddStep("with Continuous Play", () => Game.SelectedMods.Value = new Mod[] { new OsuModNoFail(), new OsuModDoubleTime { SpeedChange = { Value = 2 } }, new OsuModMuted(), new ModContinuousPlay() });
            update();

            AddUntilStep("a map before the Practice map and one after it", () =>
            {
                list = songSelect.IsFiltering ? Array.Empty<GroupedBeatmap>() : carousel().GetCarouselItems()?.Select(i => i.Model).OfType<GroupedBeatmap>().ToArray() ?? Array.Empty<GroupedBeatmap>();
                at = list.SkipLast(1).ToList().FindLastIndex(m => m.Beatmap.ID == practice.ID);
                return at > 0;
            });
            AddStep("say it", () => Logger.Log(string.Join(", ", list.Select(m => $"{m.Beatmap.DifficultyName} ({m.Round})")) + $"; at {at}"));

            AddStep("select the one before", () => Game.Beatmap.Value = Game.BeatmapManager.GetWorkingBeatmap(list[at - 1].Beatmap));
            AddUntilStep("it's selected", () => !songSelect.IsFiltering && carousel().CurrentGroupedBeatmap?.Equals(list[at - 1]) == true);
            AddStep("start it", () => InputManager.Key(Key.Enter));

            plays("it plays", () => list[at - 1]);
            AddStep("the Practice map is made again first, and it takes a while", () =>
            {
                updater.BehindInTests = true;
                updater.RoundsWaitFor = made.Task;
            });
            playThrough();
            AddUntilStep("it says it's updating", () => player.ChildrenOfType<OsuSpriteText>().Any(t => t.Text.ToString() == "Updating"));
            nothingIsLeftOfIt();
            loadingCircleTurns(() => player);
            AddAssert("the player waits for it", () => updater.WaitedForInTests, () => Is.True);

            if (leaves == LeavesAt.TheUpdate)
            {
                // 2026-12-29: "if i press esc on the updating while its uses continious play on practice it goes to this screen", the results.
                pauseThere();
                AddStep("quit", () => menu().OnQuit!.Invoke());
                AddUntilStep("song select", () => Game.ScreenStack.CurrentScreen == songSelect);
                // 2026-12-29: "the map was updating and i left it and entered another map and i have lag".
                AddAssert("nobody waits for it any more", () => updater.WaitedForInTests, () => Is.False);
                itsMade();
                // It would go on without the game otherwise, and the next test fail by that.
                AddUntilStep("the Practice map is made", () => updater.MakesARoundInTests, () => Is.False);
                AddWaitStep("a while", 20);
                AddAssert("still song select", () => Game.ScreenStack.CurrentScreen == songSelect);
                AddUntilStep("at the map that ended", () => !songSelect.IsFiltering && carousel().CurrentGroupedBeatmap?.Beatmap.Equals(list[at - 1].Beatmap) == true);
                return;
            }

            if (paused != PausedAtTheUpdate.Never)
                pauseThere();

            switch (paused)
            {
                case PausedAtTheUpdate.UntilItsMade:
                    itsMade();
                    AddUntilStep("the Practice map is made", () => updater.MakesARoundInTests, () => Is.False);
                    AddUntilStep("it doesn't say it's updating any more", saysUpdating, () => Is.False);
                    AddWaitStep("a while", 20);
                    AddAssert("still paused", () => Game.ScreenStack.CurrentScreen == player && menu().State.Value == Visibility.Visible);
                    AddStep("go on", () => menu().OnResume!.Invoke());
                    break;

                case PausedAtTheUpdate.Shortly:
                    AddStep("go on", () => menu().OnResume!.Invoke());
                    AddUntilStep("the menu is gone", () => menu().State.Value, () => Is.EqualTo(Visibility.Hidden));
                    AddWaitStep("a while", 10);
                    AddAssert("still updating", saysUpdating, () => Is.True);
                    AddAssert("the song stays off", () => Game.Beatmap.Value.Track.IsRunning, () => Is.False);
                    break;

                case PausedAtTheUpdate.ToRetry:
                    AddStep("retry", () => menu().OnRetry!.Invoke());
                    plays("the one before again", () => list[at - 1]);
                    playThrough();
                    AddUntilStep("updating again", saysUpdating, () => Is.True);
                    break;
            }

            if (paused != PausedAtTheUpdate.UntilItsMade)
                itsMade();

            plays("then the Practice map", () => list[at]);
            AddAssert("with its parts", () => player.GameplayState.Beatmap.PracticeParts, () => Is.Not.Empty);

            if (leaves == LeavesAt.TheOneAfterIt)
            {
                playThrough();
                plays("then the one after it", () => list[at + 1]);
            }

            AddUntilStep("leave", () =>
            {
                if (Game.ScreenStack.CurrentScreen is Player { IsLoaded: true } playing)
                {
                    // Escape in the pause menu goes on.
                    var pause = playing.ChildrenOfType<PauseOverlay>().Single();

                    if (pause.State.Value == Visibility.Visible)
                        pause.OnQuit?.Invoke();
                    else
                        playing.Pause();
                }

                return Game.ScreenStack.CurrentScreen == songSelect;
            });
            AddAssert("it's where they got to", () => carousel().CurrentGroupedBeatmap, () => Is.EqualTo(list[leaves == LeavesAt.ThePracticeMap ? at : at + 1]));
            AddUntilStep("also once it's listed again", () => !songSelect.IsFiltering && carousel().CurrentGroupedBeatmap?.Equals(list[leaves == LeavesAt.ThePracticeMap ? at : at + 1]) == true);
            AddAssert("with the mods", () => Game.SelectedMods.Value.OfType<ModContinuousPlay>().Count(), () => Is.EqualTo(1));

            BeatmapCarousel carousel() => songSelect.ChildrenOfType<BeatmapCarousel>().Single();

            PauseOverlay menu() => player.ChildrenOfType<PauseOverlay>().Single();

            bool saysUpdating() => player.ChildrenOfType<OsuSpriteText>().Any(t => t.Text.ToString() == "Updating" && t.IsPresent);

            void pauseThere()
            {
                AddStep("escape", () => InputManager.PressKey(Key.Escape));
                AddUntilStep("the pause menu", () => menu().State.Value, () => Is.EqualTo(Visibility.Visible));
                AddStep("let go of it", () => InputManager.ReleaseKey(Key.Escape));
                AddAssert("not the results", () => Game.ScreenStack.CurrentScreen == player);
            }

            void plays(string what, Func<GroupedBeatmap> map)
            {
                AddUntilStep(what, () =>
                {
                    DismissAnyNotifications();
                    Assert.That(Game.ScreenStack.CurrentScreen, Is.Not.InstanceOf<ResultsScreen>());

                    if (Game.ScreenStack.CurrentScreen is not Player next || next == player || !next.IsLoaded)
                        return false;

                    player = next;
                    return true;
                });
                AddAssert("it's that one", () => Game.Beatmap.Value.BeatmapInfo.ID, () => Is.EqualTo(map().Beatmap.ID));
                AddAssert("the loader showed it", () => ((PlayerLoader)player.GetParentScreen()!).ChildrenOfType<BeatmapMetadataDisplay>().Single().ChildrenOfType<OsuSpriteText>().Select(s => s.Text.ToString()),
                    () => Does.Contain(Game.Beatmap.Value.BeatmapInfo.DifficultyName));
                AddUntilStep("its song plays", () => Game.Beatmap.Value.Track.IsRunning);
            }

            void playThrough()
            {
                AddStep("nearly over", () => player.ChildrenOfType<GameplayClockContainer>().First().Seek(Game.Beatmap.Value.Beatmap.HitObjects[^1].StartTime - 1000));
                AddUntilStep("over", () => player.GameplayState.HasPassed);
            }

            void itsMade() => AddStep("it's made", () =>
            {
                updater.BehindInTests = false;
                made.SetResult();
            });

            // 2026-12-29: "it got to the practice map and its all red and i can hear the music from the previous map".
            void nothingIsLeftOfIt()
            {
                AddUntilStep("its song stops", () => Game.Beatmap.Value.Track.IsRunning, () => Is.False);
                AddAssert("before its end", () => Game.Beatmap.Value.Track.CurrentTime, () => Is.LessThan(Game.Beatmap.Value.Track.Length - 1000));
                AddAssert("no slider goes on being heard", () => ((ISamplePlaybackDisabler)player).SamplePlaybackDisabled.Value, () => Is.True);

                AddStep("no health left", () => player.GameplayState.HealthProcessor.Health.Value = 0);
                AddUntilStep("so it would be red", () => player.ChildrenOfType<FailingLayer>().Single().ChildrenOfType<Container>().First().Alpha, () => Is.GreaterThan(0.3f));
                AddUntilStep("but it isn't", () => player.ChildrenOfType<FailingLayer>().Single().Parent!.Alpha, () => Is.Zero);
                AddUntilStep("no score, combo or health bar", () => player.ChildrenOfType<HUDOverlay>().Single().ShowHud.Value, () => Is.False);
                AddUntilStep("no playfield", () => player.ChildrenOfType<DrawableRuleset>().Single().Alpha, () => Is.Zero);

                AddWaitStep("a while", 10);
                AddAssert("the song stays off", () => Game.Beatmap.Value.Track.IsRunning, () => Is.False);
                AddAssert("still updating", saysUpdating, () => Is.True);
                AddAssert("quitting is still there", () => player.ChildrenOfType<HoldForMenuButton>().Single().IsPresent, () => Is.True);
            }
        }

        public enum PausedAtTheUpdate
        {
            Never,

            /// <summary>
            /// Nothing starts behind the menu.
            /// </summary>
            UntilItsMade,

            Shortly,

            /// <summary>
            /// The map that ended is played again, and the Practice map still comes after it.
            /// </summary>
            ToRetry,
        }

        public enum LeavesAt
        {
            TheUpdate,
            ThePracticeMap,
            TheOneAfterIt,
        }

        /// <summary>
        /// The Practice map is over after its parts, with its results as any map (2026-12-28: "just remove endless from the end of the practice map").
        /// </summary>
        [TestCase("osu")]
        [TestCase(AllModesRuleset.SHORT_NAME)]
        public void TestShowsTheResultsAtTheEnd(string mode)
        {
            BeatmapSetInfo song = null!;
            SoloSongSelect songSelect = null!;
            Player player = null!;

            AddUntilStep("the updater is there", () => (updater = Game.ChildrenOfType<PracticeMapUpdater>().FirstOrDefault()!)?.IsLoaded == true);
            AddStep("a map", () => song = BeatmapImportHelper.LoadOszIntoOsu(Game).GetResultSafely());
            AddUntilStep("its notes are there", () => Game.BeatmapManager.GetWorkingBeatmap(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0)).Beatmap.HitObjects.Count, () => Is.GreaterThan(120));
            AddStep("stuck in it", () => writePlay(song.Beatmaps.First(b => b.Ruleset.OnlineID == 0), song.Beatmaps.First(b => b.Ruleset.OnlineID == 1)));
            update();

            PushAndConfirm(() => songSelect = new SoloSongSelect());
            AddUntilStep("songs are listed", () => !songSelect.IsFiltering);
            AddStep("select Practice", () =>
            {
                Game.Ruleset.Value = practiceIn(mode).Ruleset;
                Game.Beatmap.Value = Game.BeatmapManager.GetWorkingBeatmap(practiceIn(mode));
            });
            AddWaitStep("wait", 5);
            AddUntilStep("songs of that mode are listed", () => !songSelect.IsFiltering);
            AddAssert("it's selected", () => Game.Beatmap.Value.BeatmapInfo.ID, () => Is.EqualTo(practiceIn(mode).ID));
            AddStep("nobody can fail", () => Game.SelectedMods.Value = Game.Ruleset.Value.CreateInstance().CreateAllMods().Where(m => m.Acronym == "NF").Take(1).ToArray());

            AddStep("start it", () => InputManager.Key(Key.Enter));
            AddUntilStep("it plays", () =>
            {
                DismissAnyNotifications();
                return (player = (Game.ScreenStack.CurrentScreen as Player)!)?.IsLoaded == true && Game.Beatmap.Value.Track.IsRunning;
            });
            // Not by jumping there: in the map of every mode what's jumped over is never judged, and nobody can do that.
            AddUntilStep("half of it played", () => player.ChildrenOfType<GameplayClockContainer>().First().CurrentTime, () => Is.GreaterThan(Game.Beatmap.Value.Beatmap.HitObjects[^1].StartTime / 2));
            AddUntilStep("all of it", () => player.ChildrenOfType<GameplayClockContainer>().First().CurrentTime, () => Is.GreaterThan(Game.Beatmap.Value.Beatmap.HitObjects[^1].StartTime));
            AddUntilStep("the results show", () => $"{Game.ScreenStack.CurrentScreen.GetType().Name}: {player.GameplayState.ScoreProcessor.JudgedHits} judged, all: {player.GameplayState.ScoreProcessor.HasCompleted.Value}, passed: {player.GameplayState.HasPassed}, failed: {player.GameplayState.HasFailed}, at {player.ChildrenOfType<GameplayClockContainer>().First().CurrentTime:N0}",
                () => Does.Contain(nameof(ResultsScreen)));
        }

        private void writePlay(params BeatmapInfo[] maps)
        {
            var text = new StringBuilder();

            foreach (var map in maps)
                addPlay(text, map);

            using (var stream = Game.Storage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                stream!.Write(Encoding.UTF8.GetBytes(text.ToString()));
        }

        private void addPlay(StringBuilder text, BeatmapInfo map)
        {
            double[] notes = Game.BeatmapManager.GetWorkingBeatmap(map).Beatmap.HitObjects.Select(o => o.StartTime).ToArray();
            string id = "earlier " + map.Ruleset.ShortName;

            void add(object line) => text.AppendLine(JsonConvert.SerializeObject(line));

            add(new { t = "play", v = 15, id, ruleset = map.Ruleset.ShortName, mod = "RO", mods = new[] { new { acronym = "RO" } }, map = map.MD5Hash, stars = map.StarRating, start = notes[0], end = notes[^1], speedsUp = true });

            foreach (int note in new[] { 40, 100 })
            {
                add(new { t = "rewind", id, missed = notes[note + 4], speed = 1, hit = 4 });
                add(new { t = "section", id, start = notes[note], end = notes[note + 8] + 1 });
                add(new { t = "clean", id, from = notes[note], speed = 1, next = (double?)null });
            }

            add(new { t = "end", id, reached = notes[^1], finished = true });
        }
    }
}
