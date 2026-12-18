// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Framework.Graphics;
using osu.Framework.Localisation;
using osu.Game.Graphics.UserInterface;

namespace osu.Game.Screens.Ranking.Expanded.Statistics
{
    /// <summary>
    /// Rewind Trainer: a <see cref="StatisticDisplay"/> for the speed of a play, in percents of the map's normal speed.
    /// </summary>
    public partial class SpeedStatistic : StatisticDisplay
    {
        private readonly int percents;

        private RollingCounter<int> counter = null!;

        public SpeedStatistic(LocalisableString header, double speed)
            : base(header)
        {
            percents = (int)Math.Round(speed * 100);
        }

        public override void Appear()
        {
            base.Appear();
            counter.Current.Value = percents;
        }

        protected override Drawable CreateContent() => counter = new PercentCounter();

        private partial class PercentCounter : StatisticCounter
        {
            protected override LocalisableString FormatCount(int count) => $"{count}%";
        }
    }
}
