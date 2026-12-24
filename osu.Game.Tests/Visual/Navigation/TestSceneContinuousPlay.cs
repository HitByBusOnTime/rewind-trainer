// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Extensions.ObjectExtensions;
using osu.Framework.Testing;
using osu.Game.Database;
using osu.Game.Rulesets;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Scoring;
using osu.Game.Screens.Play;
using osu.Game.Screens.Ranking;
using osu.Game.Tests.Beatmaps.IO;
using osuTK.Input;

namespace osu.Game.Tests.Visual.Navigation
{
    /// <summary>
    /// "that its named continious play or something that what it dose its when a map ends it plays it again" (2026-12-24).
    /// </summary>
    public partial class TestSceneContinuousPlay : OsuGameTestScene
    {
        private Player player = null!;
        private Player before = null!;

        [Test]
        public void TestPlaysTheMapAgain()
        {
            playToCompletion(new ModContinuousPlay());

            waitForAnother();
            AddUntilStep("the score is saved", scores, () => Is.EqualTo(1));

            playThrough();
            waitForAnother();
            AddUntilStep("so is the next one", scores, () => Is.EqualTo(2));

            AddUntilStep("playing", () => Game.Beatmap.Value.Track.IsRunning);
            AddUntilStep("leaves it", () =>
            {
                if (Game.ScreenStack.CurrentScreen is Player)
                    InputManager.Key(Key.Escape);

                return Game.ScreenStack.CurrentScreen is Screens.Select.SongSelect or ResultsScreen;
            });
        }

        [Test]
        public void TestResultsWithoutIt()
        {
            playToCompletion();
            AddUntilStep("shows the results", () => Game.ScreenStack.CurrentScreen is ResultsScreen);
        }

        [Test]
        public void TestInEveryMode()
        {
            AddAssert("every ruleset has it", () => Game.Dependencies.Get<RulesetStore>().AvailableRulesets.Select(r => r.CreateInstance())
                                                        .Where(r => !r.CreateAllMods().Any(m => m.Acronym == ModContinuousPlay.ACRONYM)).Select(r => r.ShortName), () => Is.Empty);
            AddAssert("also for every mode at once", () => AllModesMods.All.Count(m => m.Acronym == ModContinuousPlay.ACRONYM), () => Is.EqualTo(1));
        }

        private int scores() => Game.Dependencies.Get<RealmAccess>().Run(r => r.All<ScoreInfo>().Count(s => !s.DeletePending));

        private void playToCompletion(params Mod[] mods)
        {
            Screens.Select.SongSelect songSelect = null!;
            PushAndConfirm(() => songSelect = new Screens.Select.SoloSongSelect());
            AddUntilStep("wait for song select", () => songSelect.CarouselItemsPresented);

            AddStep("import beatmap", () => BeatmapImportHelper.LoadQuickOszIntoOsu(Game).WaitSafely());
            AddUntilStep("wait for selected", () => !Game.Beatmap.IsDefault);
            AddStep("set mods", () => Game.SelectedMods.Value = new Mod[] { new OsuModNoFail(), new OsuModDoubleTime { SpeedChange = { Value = 2 } } }.Concat(mods).ToArray());
            AddStep("press enter", () => InputManager.Key(Key.Enter));

            AddUntilStep("wait for player", () =>
            {
                DismissAnyNotifications();
                return (player = (Game.ScreenStack.CurrentScreen as Player)!).IsNotNull();
            });

            playThrough();
        }

        private void playThrough()
        {
            AddUntilStep("wait for track playing", () => Game.Beatmap.Value.Track.IsRunning && player.IsLoaded);
            AddStep("seek to near the end", () => player.ChildrenOfType<GameplayClockContainer>().First().Seek(Game.Beatmap.Value.Beatmap.HitObjects[^1].StartTime - 1000));
            AddUntilStep("wait for complete", () => player.GameplayState.HasPassed);
            AddStep("remember it", () => before = player);
        }

        private void waitForAnother() => AddUntilStep("it's played again, without the results", () =>
        {
            Assert.That(Game.ScreenStack.CurrentScreen, Is.Not.InstanceOf<ResultsScreen>());

            if (Game.ScreenStack.CurrentScreen is not Player another || another == before)
                return false;

            player = another;
            return true;
        });
    }
}
