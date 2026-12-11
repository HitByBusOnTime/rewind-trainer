// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Testing;
using osu.Game.Overlays;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Scoring;
using osu.Game.Screens.Ranking;
using osu.Game.Screens.Select;
using osu.Game.Tests.Resources;
using osuTK;

namespace osu.Game.Tests.Visual.Ranking
{
    /// <summary>
    /// Rewind Trainer: how many times a play rewound shows on its results and in the leaderboard.
    /// </summary>
    public partial class TestSceneRewindCount : OsuTestScene
    {
        [Cached]
        private OverlayColourProvider colourProvider { get; set; } = new OverlayColourProvider(OverlayColourScheme.Aquamarine);

        private static ScoreInfo played(params Mod[] mods)
        {
            var score = TestResources.CreateTestScoreInfo();
            score.APIMods = ModRewind.WithRewindCounts(mods);
            return score;
        }

        private static ScoreInfo rewound(int rewinds) => played(new OsuModRewindOnMiss { Rewinds = rewinds });

        private bool says(string text) => this.ChildrenOfType<SpriteText>().Any(t => string.Equals(t.Text.ToString(), text, StringComparison.OrdinalIgnoreCase));

        private void showPanel(ScoreInfo score, PanelState state) => AddStep($"show {state.ToString().ToLowerInvariant()} panel", () => Child = new ScorePanel(score, true)
        {
            Anchor = Anchor.Centre,
            Origin = Anchor.Centre,
            State = state,
        });

        [Test]
        public void TestExpandedPanel()
        {
            showPanel(rewound(3), PanelState.Expanded);
            AddUntilStep("says rewinds", () => says("rewinds"));
        }

        [Test]
        public void TestContractedPanel()
        {
            showPanel(rewound(5), PanelState.Contracted);
            AddUntilStep("says rewinds", () => says("rewinds"));
            AddAssert("says how many", () => says("5"));
        }

        [Test]
        public void TestNothingWithoutARewindMod()
        {
            showPanel(played(new OsuModHidden()), PanelState.Expanded);
            AddWaitStep("let it appear", 5);
            AddAssert("no rewinds", () => !says("rewinds"));
        }

        [Test]
        public void TestScoreTooltip()
        {
            showTooltip(rewound(12));
            AddUntilStep("says rewinds", () => says("rewinds"));
            AddAssert("says how many", () => says("12"));
        }

        [Test]
        public void TestNoTooltipRowWithoutARewindMod()
        {
            showTooltip(played(new OsuModHidden()));
            AddUntilStep("shows the accuracy", () => says("accuracy"));
            AddAssert("no rewinds", () => !says("rewinds"));
        }

        private void showTooltip(ScoreInfo score) => AddStep("show a score's tooltip", () =>
        {
            var tooltip = new BeatmapLeaderboardScore.LeaderboardScoreTooltip(colourProvider)
            {
                Anchor = Anchor.Centre,
                Origin = Anchor.Centre,
            };

            Child = tooltip;
            tooltip.SetContent(score);
            tooltip.Show();
        });

        [Test]
        public void TestLeaderboardRow()
        {
            BeatmapLeaderboardScore row = null!;

            AddStep("show a wide row", () => Child = new Container
            {
                Anchor = Anchor.Centre,
                Origin = Anchor.Centre,
                Width = 900,
                AutoSizeAxes = Axes.Y,
                Child = row = new BeatmapLeaderboardScore(rewound(2))
                {
                    Shear = Vector2.Zero,
                    Rank = 1,
                },
            });
            AddStep("show it", () => row.Show());
            AddUntilStep("says rewinds", () => says("rewinds"));
            AddAssert("says how many", () => says("2"));
        }
    }
}
