// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Graphics.UserInterface;
using osu.Game.Rulesets;
using osu.Game.Screens.Select;
using osuTK.Input;

namespace osu.Game.Tests.Visual.SongSelect
{
    /// <summary>
    /// Rewind Trainer: song select keeps a search for each mode, also when the game is closed and opened again.
    /// </summary>
    public partial class TestSceneSearchMemory : SongSelectComponentsTestScene
    {
        private FilterControl filterControl = null!;

        [Resolved]
        private OsuConfigManager config { get; set; } = null!;

        [Resolved]
        private RulesetStore rulesets { get; set; } = null!;

        protected override Anchor ComponentAnchor => Anchor.TopRight;
        protected override float InitialRelativeWidth => 0.7f;

        [SetUpSteps]
        public void SetUpSearchMemory()
        {
            AddStep("searches are kept", () => config.SetValue(OsuSetting.RememberSearchPerMode, true));
            AddStep("nothing searched before", () => config.SetValue(OsuSetting.SongSelectSearches, string.Empty));
            AddStep("in osu!", () => Ruleset.Value = rulesets.GetRuleset("osu")!);
            openSongSelect();
        }

        [TearDownSteps]
        public void TearDownSearchMemory() => AddStep("forget the searches", () =>
        {
            config.SetValue(OsuSetting.SongSelectSearches, string.Empty);
            config.SetValue(OsuSetting.RememberSearchPerMode, false);
        });

        [Test]
        public void TestTurnedOffKeepsOneSearch()
        {
            AddStep("turn it off", () => config.SetValue(OsuSetting.RememberSearchPerMode, false));
            openSongSelect();
            AddStep("search galaxy", () => filterControl.Search("galaxy"));
            AddStep("switch to mania", () => Ruleset.Value = rulesets.GetRuleset("mania")!);
            AddAssert("same search as before", () => searched() == "galaxy");
            AddAssert("nothing saved", () => config.Get<string>(OsuSetting.SongSelectSearches) == string.Empty);
        }

        [Test]
        public void TestEachModeKeepsItsSearch()
        {
            AddStep("search galaxy", () => filterControl.Search("galaxy"));
            AddStep("switch to mania", () => Ruleset.Value = rulesets.GetRuleset("mania")!);
            AddAssert("mania has no search yet", () => searched() == string.Empty);

            AddStep("search ever green", () => filterControl.Search("ever green"));
            AddStep("switch to osu!", () => Ruleset.Value = rulesets.GetRuleset("osu")!);
            AddAssert("osu! still has galaxy", () => searched() == "galaxy");
            AddStep("switch to mania", () => Ruleset.Value = rulesets.GetRuleset("mania")!);
            AddAssert("mania still has ever green", () => searched() == "ever green");
        }

        [Test]
        public void TestSearchStaysAfterReopening()
        {
            AddStep("search galaxy", () => filterControl.Search("galaxy"));
            AddStep("switch to mania", () => Ruleset.Value = rulesets.GetRuleset("mania")!);
            AddStep("search ever green", () => filterControl.Search("ever green"));

            openSongSelect();
            AddAssert("mania's search is back", () => searched() == "ever green");
            AddStep("switch to osu!", () => Ruleset.Value = rulesets.GetRuleset("osu")!);
            AddAssert("osu!'s search is back", () => searched() == "galaxy");
        }

        [Test]
        public void TestClearedSearchIsForgotten()
        {
            AddStep("search galaxy", () => filterControl.Search("galaxy"));
            AddStep("clear it", () => filterControl.Search(string.Empty));

            openSongSelect();
            AddAssert("nothing is searched", () => searched() == string.Empty);
            AddAssert("nothing is saved", () => config.Get<string>(OsuSetting.SongSelectSearches) == string.Empty);
        }

        [Test]
        public void TestBrokenSavedSearchesAreIgnored()
        {
            AddStep("save something broken", () => config.SetValue(OsuSetting.SongSelectSearches, "{not json"));

            openSongSelect();
            AddAssert("nothing is searched", () => searched() == string.Empty);
            AddStep("search galaxy", () => filterControl.Search("galaxy"));
            AddAssert("saved again", () => FilterControl.SavedSearchFor(config.Get<string>(OsuSetting.SongSelectSearches), Ruleset.Value) == "galaxy");
        }

        [Test]
        public void TestEscapeKeepsTheSearch()
        {
            AddStep("search galaxy", () => filterControl.Search("galaxy"));
            AddUntilStep("search box has focus", () => filterControl.ChildrenOfType<FocusedTextBox>().Single().HasFocus);
            AddStep("press Esc", () => InputManager.Key(Key.Escape));
            AddAssert("still galaxy", () => searched() == "galaxy");
        }

        [Test]
        public void TestEscapeClearsTheSearchWhenTurnedOff()
        {
            AddStep("turn it off", () => config.SetValue(OsuSetting.RememberSearchPerMode, false));
            openSongSelect();
            AddStep("search galaxy", () => filterControl.Search("galaxy"));
            AddUntilStep("search box has focus", () => filterControl.ChildrenOfType<FocusedTextBox>().Single().HasFocus);
            AddStep("press Esc", () => InputManager.Key(Key.Escape));
            AddAssert("cleared, as in the original game", () => searched() == string.Empty);
        }

        private string searched() => filterControl.CreateCriteria().SearchText;

        private void openSongSelect()
        {
            AddStep("open song select", () =>
            {
                Child = new Container
                {
                    RelativeSizeAxes = Axes.X,
                    AutoSizeAxes = Axes.Y,
                    Child = filterControl = new FilterControl
                    {
                        State = { Value = Visibility.Visible },
                        RelativeSizeAxes = Axes.X,
                    },
                };
            });
            AddUntilStep("opened", () => filterControl.IsLoaded);
        }
    }
}
