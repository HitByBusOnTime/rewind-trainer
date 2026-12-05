// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Osu;
using osu.Game.Screens.Menu;
using osu.Game.Screens.Select;
using osu.Game.Tests.Resources;

namespace osu.Game.Tests.Visual.Navigation
{
    /// <summary>
    /// Each mode keeps its own selected map: the osu! map stays osu!'s, mania's comes back on switching to mania, and both are still there after a restart.
    /// </summary>
    public partial class TestSceneMapsPerMode : OsuGameTestScene
    {
        private BeatmapSetInfo osuSet = null!;
        private BeatmapSetInfo maniaSet = null!;

        [Test]
        public void TestEachModeKeepsItsOwnMap()
        {
            AddStep("add maps", () => Game.Realm.Write(r =>
            {
                var osu = TestResources.CreateTestBeatmapSetInfo(1, [r.Find<RulesetInfo>("osu")!]);
                var otherOsu = TestResources.CreateTestBeatmapSetInfo(1, [r.Find<RulesetInfo>("osu")!]);
                var mania = TestResources.CreateTestBeatmapSetInfo(1, [r.Find<RulesetInfo>("mania")!]);

                r.Add(osu);
                r.Add(otherOsu);
                r.Add(mania);

                osuSet = osu.Detach();
                maniaSet = mania.Detach();
            }));

            enterSongSelect();

            AddStep("switch to osu!", () => Game.Ruleset.Value = new OsuRuleset().RulesetInfo);
            select(() => osuSet);

            AddStep("switch to mania", () => Game.Ruleset.Value = new ManiaRuleset().RulesetInfo);
            select(() => maniaSet);

            AddStep("switch to osu!", () => Game.Ruleset.Value = new OsuRuleset().RulesetInfo);
            checkMapFits();

            AddStep("switch to mania", () => Game.Ruleset.Value = new ManiaRuleset().RulesetInfo);
            checkMapFits();

            AddStep("exit the game", () => Game.Exit());
            AddUntilStep("wait for the game to close", () => Game.Parent == null);
            AddStep("dispose it", () => Game.Dispose());
            AddStep("start it again", CreateGame);
            AddUntilStep("wait for load", () => Game.IsLoaded);
            AddUntilStep("wait for intro", () => Game.ScreenStack.CurrentScreen is IntroScreen);
            ConfirmAtMainMenu();

            enterSongSelect();
            checkMapFits();

            AddStep("switch to osu!", () => Game.Ruleset.Value = new OsuRuleset().RulesetInfo);
            checkMapFits();

            AddStep("switch to mania", () => Game.Ruleset.Value = new ManiaRuleset().RulesetInfo);
            checkMapFits();
        }

        private void enterSongSelect()
        {
            PushAndConfirm(() => new SoloSongSelect());
            AddUntilStep("wait for the song list", () => Game.ScreenStack.CurrentScreen is SoloSongSelect songSelect && songSelect.CarouselItemsPresented);
        }

        private void select(System.Func<BeatmapSetInfo> set)
        {
            AddStep("select a map", () => Game.Beatmap.Value = Game.BeatmapManager.GetWorkingBeatmap(set().Beatmaps.First()));
            AddUntilStep("it is selected", () => Game.Beatmap.Value.BeatmapSetInfo.Equals(set()));
        }

        /// <summary>
        /// The map selected is the one last picked in the mode the game is in.
        /// </summary>
        private void checkMapFits() => AddUntilStep("the mode's own map is back", () => Game.Ruleset.Value.ShortName switch
        {
            "osu" => Game.Beatmap.Value.BeatmapSetInfo.Equals(osuSet),
            "mania" => Game.Beatmap.Value.BeatmapSetInfo.Equals(maniaSet),
            _ => false,
        });
    }
}
