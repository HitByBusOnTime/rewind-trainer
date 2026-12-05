// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Extensions;
using osu.Framework.Input;
using osu.Framework.Testing;
using osu.Game.Screens.Edit;
using osu.Game.Screens.Play;
using osu.Game.Screens.Select;
using osu.Game.Tests.Beatmaps.IO;
using osuTK.Input;

namespace osu.Game.Tests.Visual.Navigation
{
    public partial class TestSceneFastEdit : OsuGameTestScene
    {
        [Test]
        public void TestFastEditOpensTheEditorOnACopyWherePlayWas()
        {
            Player? player = null;
            Screens.Select.SongSelect songSelect = null!;
            string playedName = string.Empty;
            double songTime = 0;

            PushAndConfirm(() => songSelect = new SoloSongSelect());
            AddUntilStep("wait for song select", () => songSelect.CarouselItemsPresented);

            AddStep("import beatmap", () => BeatmapImportHelper.LoadQuickOszIntoOsu(Game).WaitSafely());
            AddUntilStep("wait for selected", () => !Game.Beatmap.IsDefault);

            AddStep("press enter", () => InputManager.Key(Key.Enter));
            AddUntilStep("wait for player", () =>
            {
                DismissAnyNotifications();
                player = Game.ScreenStack.CurrentScreen as Player;
                return player?.IsLoaded == true;
            });

            AddUntilStep("play a couple of seconds", () => player!.SongTime > 2000);

            AddStep("press fast edit", () =>
            {
                playedName = Game.Beatmap.Value.BeatmapInfo.DifficultyName;
                songTime = player!.SongTime;
                // Left Alt by default.
                InputManager.Key(Key.AltLeft);
            });

            AddUntilStep("the editor is open", () => Game.ScreenStack.CurrentScreen is Editor editor && editor.IsLoaded);
            AddAssert("on a fast edit copy of the map played", () => Game.Beatmap.Value.BeatmapInfo.DifficultyName, () => Is.EqualTo($"{playedName} (fast edit)"));
            AddUntilStep("at the point play was", () =>
                Math.Abs(((Editor)Game.ScreenStack.CurrentScreen).ChildrenOfType<EditorClock>().First().CurrentTime - songTime), () => Is.LessThan(100));
            AddAssert("the map played is still there", () => Game.BeatmapManager.QueryBeatmap(b => b.DifficultyName == playedName), () => Is.Not.Null);

            AddStep("save", () => InputManager.Keys(PlatformAction.Save));
            AddStep("leave the editor", () => InputManager.Key(Key.Escape));
            AddUntilStep("back in song select, not the main menu", () => Game.ScreenStack.CurrentScreen, () => Is.InstanceOf<SoloSongSelect>());
            AddUntilStep("with the edited difficulty selected", () => Game.Beatmap.Value.BeatmapInfo.DifficultyName, () => Is.EqualTo($"{playedName} (fast edit)"));
            AddUntilStep("the song list shows it selected", () => songSelect.ChildrenOfType<BeatmapCarousel>().Single().CurrentBeatmap?.DifficultyName,
                () => Is.EqualTo($"{playedName} (fast edit)"));
        }
    }
}
