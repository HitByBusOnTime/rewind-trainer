// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Framework.Extensions;
using osu.Framework.Extensions.ObjectExtensions;
using osu.Framework.Graphics.Containers;
using osu.Framework.Screens;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Graphics.Sprites;
using osu.Game.Overlays.Notifications;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Screens.Play;
using osu.Game.Screens.Select;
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

            AddWaitStep("a while", 5);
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
                return current != null && current.IsLoaded && current.ChildrenOfType<OsuSpriteText>().All(t => t.Text.ToString() != "Updating")
                       && (current != player || !current.ChildrenOfType<GameplayClockContainer>().First().IsRunning);
            });
            AddAssert("the intro can be skipped again", () => Game.ScreenStack.CurrentScreen != player || player.ChildrenOfType<SkipOverlay>().Any(s => s.IsPresent), () => Is.True);
            AddStep("go on", () => ((Player)Game.ScreenStack.CurrentScreen).Resume());
            AddUntilStep("now it plays", () => (Game.ScreenStack.CurrentScreen as Player)?.ChildrenOfType<GameplayClockContainer>().FirstOrDefault()?.IsRunning == true);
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
