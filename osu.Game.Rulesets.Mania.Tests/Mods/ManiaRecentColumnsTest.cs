// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using NUnit.Framework;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;

namespace osu.Game.Rulesets.Mania.Tests.Mods
{
    /// <summary>
    /// A column pressed again soon after is harder: in the player's record such notes were missed 21% more often than predicted.
    /// </summary>
    public class ManiaRecentColumnsTest
    {
        [Test]
        public void TestAColumnPressedAgainSoonIsHarder()
        {
            var hardness = ManiaModRewind.RecentColumns(new ManiaHitObject[]
            {
                new Note { StartTime = 1000, Column = 0 },
                new Note { StartTime = 1200, Column = 1 },
                // Column 0 again 300 ms later.
                new Note { StartTime = 1300, Column = 0 },
                new Note { StartTime = 2000, Column = 2 },
                // Column 2 again, but 500 ms later.
                new Note { StartTime = 2500, Column = 2 },
                // A chord of columns last pressed 1300 and 1400 ms before.
                new Note { StartTime = 2600, Column = 0 },
                new Note { StartTime = 2600, Column = 1 },
                // A chord with one column pressed 100 ms before.
                new HoldNote { StartTime = 2700, Duration = 300, Column = 1 },
                new Note { StartTime = 2700, Column = 3 },
            });

            Assert.That(hardness(1000), Is.EqualTo(1));
            Assert.That(hardness(1200), Is.EqualTo(1));
            Assert.That(hardness(1300), Is.EqualTo(1 / ManiaModRewind.RECENT_COLUMN_HARDER));
            Assert.That(hardness(2000), Is.EqualTo(1));
            Assert.That(hardness(2500), Is.EqualTo(1));
            Assert.That(hardness(2600), Is.EqualTo(1));
            Assert.That(hardness(2700), Is.EqualTo(1 / ManiaModRewind.RECENT_COLUMN_HARDER));
        }
    }
}
