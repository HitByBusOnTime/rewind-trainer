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
using osu.Game.Online.Leaderboards;
using osu.Game.Overlays;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Ranking;
using osu.Game.Screens.Ranking.Contracted;
using osu.Game.Screens.Ranking.Expanded;
using osu.Game.Screens.Ranking.Expanded.Accuracy;
using osu.Game.Screens.Ranking.Expanded.Statistics;
using osu.Game.Screens.Select;
using osu.Game.Tests.Resources;
using osu.Game.Users.Drawables;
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

        private static ScoreInfo playedAt(double topSpeed) => played(new OsuModRewindOverloadOnMiss { Rewinds = 22, TopSpeed = topSpeed }, new OsuModOverlapColours());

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
        public void TestExpandedPanelWithSpeed()
        {
            showPanel(playedAt(0.64), PanelState.Expanded);
            AddUntilStep("says the speed", () => says("top speed") && says("64%"));
            AddAssert("and rewinds", () => says("rewinds") && says("22"));
            AddAssert("everything fits above the date", () =>
            {
                var date = this.ChildrenOfType<PlayedOnText>().Single().ScreenSpaceDrawQuad;
                return this.ChildrenOfType<StatisticDisplay>().Max(s => s.ScreenSpaceDrawQuad.BottomLeft.Y) - date.TopLeft.Y;
            }, () => Is.LessThanOrEqualTo(0.5f));
            AddAssert("title isn't under the circle", () =>
            {
                var circle = this.ChildrenOfType<AccuracyCircle>().Single().ScreenSpaceDrawQuad;
                return this.ChildrenOfType<ExpandedPanelMiddleContent.ClickableMetadata>().Single().ScreenSpaceDrawQuad.BottomLeft.Y - circle.TopLeft.Y;
            }, () => Is.LessThanOrEqualTo(0));
        }

        [Test]
        public void TestContractedPanelWithSpeed()
        {
            showPanel(playedAt(1.2), PanelState.Contracted);
            AddUntilStep("says the speed", () => says("top speed") && says("120%"));
            AddAssert("everything fits", () =>
            {
                var panel = this.ChildrenOfType<ContractedPanelMiddleContent>().Single().ScreenSpaceDrawQuad;
                return this.ChildrenOfType<ModIcon>().Max(s => s.ScreenSpaceDrawQuad.BottomLeft.Y) - panel.BottomLeft.Y;
            }, () => Is.LessThanOrEqualTo(0));
        }

        [Test]
        public void TestTooltipWithSpeed()
        {
            showTooltip(playedAt(0.64));
            AddUntilStep("says the speed", () => says("top speed") && says("64%"));
            AddAssert("and that the score is multiplied by it", () => says("0.64x"));
        }

        [Test]
        public void TestNoSpeedForOtherRewindMods()
        {
            showTooltip(rewound(12));
            AddUntilStep("says rewinds", () => says("rewinds"));
            AddAssert("no speed", () => !says("top speed"));
        }

        [TestCase(700, true)]
        [TestCase(660, true)]
        [TestCase(560, false)]
        public void TestLeaderboardRowWithSpeed(float width, bool fits)
        {
            AddStep("show a row", () => Child = new Container
            {
                Anchor = Anchor.Centre,
                Origin = Anchor.Centre,
                Width = width,
                AutoSizeAxes = Axes.Y,
                Child = new BeatmapLeaderboardScore(playedAt(0.64)) { Shear = Vector2.Zero, Rank = 1 },
            });
            AddUntilStep("says rewinds", () => label("REWINDS").IsPresent);
            AddUntilStep($"speed is {(fits ? "shown" : "left out")}", () => label("TOP SPEED").Parent!.Parent!.Alpha, () => Is.EqualTo(fits ? 1 : 0));
            AddAssert("statistics stay clear of the avatar", () => label("MAX COMBO").ScreenSpaceDrawQuad.TopLeft.X - this.ChildrenOfType<ClickableAvatar>().Single().ScreenSpaceDrawQuad.TopRight.X,
                () => fits ? Is.GreaterThan(100) : Is.GreaterThan(0));

            SpriteText label(string text) => this.ChildrenOfType<SpriteText>().Single(t => t.Text.ToString() == text);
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
