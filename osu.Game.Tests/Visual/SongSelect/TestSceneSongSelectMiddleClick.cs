// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Framework.Screens;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Screens.Select;
using osu.Game.Screens.Select.Filter;
using osuTK.Input;

namespace osu.Game.Tests.Visual.SongSelect
{
    public partial class TestSceneSongSelectMiddleClick : SongSelectTestScene
    {
        private string searchText => SongSelect.ChildrenOfType<FilterControl.SongSelectSearchTextBox>().Single().Current.Value;

        private void middleClick(System.Func<Drawable> panel) => AddStep("middle-click it", () =>
        {
            InputManager.MoveMouseTo(panel());
            InputManager.Click(MouseButton.Middle);
        });

        [Test]
        public void TestSongSelectReopensOnTheMapLeft()
        {
            ImportBeatmapForRuleset(0);
            ImportBeatmapForRuleset(0);
            ImportBeatmapForRuleset(0);

            LoadSongSelect();

            BeatmapInfo chosen = null!;

            AddStep("pick the last map", () =>
            {
                chosen = Beatmaps.GetAllUsableBeatmapSets().OrderBy(s => s.OnlineID).Last().Beatmaps.First();
                Beatmap.Value = Beatmaps.GetWorkingBeatmap(chosen);
            });
            AddUntilStep("it's selected", () => Beatmap.Value.BeatmapInfo.ID, () => Is.EqualTo(chosen.ID));

            AddStep("leave song select", () => SongSelect.Exit());
            AddStep("as if the game were opened again", () =>
            {
                Screens.Select.SongSelect.ForgetLastBeatmapRestored();
                Beatmap.SetDefault();
            });

            LoadSongSelect();
            AddUntilStep("song select is on the map left", () => Beatmap.Value.BeatmapInfo.ID, () => Is.EqualTo(chosen.ID));
        }

        [Test]
        public void TestMiddleClickingAMapSearchesForIt()
        {
            ImportBeatmapForRuleset(0);
            ImportBeatmapForRuleset(0);

            LoadSongSelect();
            WaitForFiltering();

            PanelBeatmapSet set = null!;
            AddUntilStep("a map is shown", () => (set = Carousel.ChildrenOfType<PanelBeatmapSet>().FirstOrDefault(p => p.Item != null && p.Alpha > 0)!) != null);
            AddStep("type something in the search first", () => SongSelect.ChildrenOfType<FilterControl.SongSelectSearchTextBox>().Single().Current.Value = "something else");

            middleClick(() => set);
            AddAssert("the search is that map's name, not added to the old search", () => searchText,
                () => Is.EqualTo(((GroupedBeatmapSet)set.Item!.Model).BeatmapSet.Metadata.Title));
        }

        [Test]
        public void TestMiddleClickingAMapGroupedByDifficultySearchesForIt()
        {
            ImportBeatmapForRuleset(0);

            LoadSongSelect();
            SortAndGroupBy(SortMode.Difficulty, GroupMode.Difficulty);
            WaitForFiltering();

            PanelBeatmapStandalone panel = null!;
            AddUntilStep("a difficulty is shown", () => (panel = Carousel.ChildrenOfType<PanelBeatmapStandalone>().FirstOrDefault(p => p.Item != null && p.Alpha > 0)!) != null);

            middleClick(() => panel);
            AddAssert("the search is its map's name", () => searchText,
                () => Is.EqualTo(((GroupedBeatmap)panel.Item!.Model).Beatmap.BeatmapSet!.Metadata.Title));
        }
    }
}
