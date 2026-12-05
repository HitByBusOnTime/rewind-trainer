// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Screens.Menu;
using osu.Game.Screens.Select;

namespace osu.Game.Tests.Visual.Navigation
{
    /// <summary>
    /// Each mode keeps its own mods: osu! mods stay osu!'s, mania's come back on switching to mania, and both are still there after a restart.
    /// </summary>
    public partial class TestSceneModsPerMode : OsuGameTestScene
    {
        [Test]
        public void TestEachModeKeepsItsOwnMods()
        {
            PushAndConfirm(() => new SoloSongSelect());

            AddStep("switch to osu!", () => Game.Ruleset.Value = new OsuRuleset().RulesetInfo);
            AddStep("pick osu! mods", () => Game.SelectedMods.Value = new Mod[] { new OsuModHidden(), new OsuModRewindOnMiss() });
            AddStep("change a setting", () => Game.SelectedMods.Value.OfType<ModRewind>().Single().RewindSeconds.Value = 2);

            AddStep("switch to mania", () => Game.Ruleset.Value = new ManiaRuleset().RulesetInfo);
            AddAssert("the first time, osu!'s mods are carried across", () => Game.SelectedMods.Value.Select(m => m.Acronym).OrderBy(a => a), () => Is.EqualTo(new[] { "HD", "RW" }));
            AddStep("pick mania mods", () => Game.SelectedMods.Value = new Mod[] { new ManiaModColumnColours(), new ManiaModRewindOnMiss { RewindSeconds = { Value = 1 } } });

            AddStep("switch to osu!", () => Game.Ruleset.Value = new OsuRuleset().RulesetInfo);
            checkModsFit();

            AddStep("switch to mania", () => Game.Ruleset.Value = new ManiaRuleset().RulesetInfo);
            checkModsFit();

            AddStep("exit the game", () => Game.Exit());
            AddUntilStep("wait for the game to close", () => Game.Parent == null);
            AddStep("dispose it", () => Game.Dispose());
            AddStep("start it again", CreateGame);
            AddUntilStep("wait for load", () => Game.IsLoaded);
            AddUntilStep("wait for intro", () => Game.ScreenStack.CurrentScreen is IntroScreen);
            ConfirmAtMainMenu();
            checkModsFit();

            AddStep("switch to osu!", () => Game.Ruleset.Value = new OsuRuleset().RulesetInfo);
            checkModsFit();

            AddStep("switch to mania", () => Game.Ruleset.Value = new ManiaRuleset().RulesetInfo);
            checkModsFit();
        }

        /// <summary>
        /// The mods selected are the ones picked in the mode the game is in.
        /// </summary>
        private void checkModsFit() => AddUntilStep("the mode's own mods are back", () =>
        {
            var mods = Game.SelectedMods.Value;

            switch (Game.Ruleset.Value.ShortName)
            {
                case "osu":
                    return mods.Count == 2 && mods.Any(m => m is OsuModHidden) && mods.OfType<OsuModRewindOnMiss>().SingleOrDefault()?.RewindSeconds.Value == 2;

                case "mania":
                    return mods.Count == 2 && mods.Any(m => m is ManiaModColumnColours) && mods.OfType<ManiaModRewindOnMiss>().SingleOrDefault()?.RewindSeconds.Value == 1;

                default:
                    return false;
            }
        });
    }
}
