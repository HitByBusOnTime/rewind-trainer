// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Game.Localisation;
using osu.Game.Screens.Menu;

namespace osu.Game.Tests.Visual.Menus
{
    public partial class TestSceneMenuTipDisplay : OsuTestScene
    {
        [Test]
        public void TestNoTipsAboutMissingOnlineFeatures()
        {
            MenuTipDisplay display = null!;
            string[] tips = null!;

            AddStep("show a tip", () => Child = display = new MenuTipDisplay { Anchor = Anchor.Centre, Origin = Anchor.Centre });
            AddUntilStep("loaded", () => display.IsLoaded);
            AddStep("get all tips", () => tips = Enumerable.Range(0, MenuTipDisplay.AVAILABLE_TIPS).Select(i => display.GetTip(i).ToString()).ToArray());
            AddAssert("no empty ones", () => tips.All(tip => tip.Length > 0));
            AddAssert("all different", () => tips.Distinct().Count() == tips.Length);
            AddAssert("no more than counted", () => display.GetTip(MenuTipDisplay.AVAILABLE_TIPS).ToString().Length == 0);

            AddAssert("nothing about missing features", () => !tips.Any(tip =>
                tip.Contains("osu!direct")
                || tip == MenuTipStrings.EmbeddedWebContent.ToString()
                || tip == MenuTipStrings.DiscoverPlaylists.ToString()
                || tip == MenuTipStrings.ShiftClickInBeatmapOverlay.ToString()));
        }
    }
}
