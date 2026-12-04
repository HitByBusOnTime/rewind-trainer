// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Screens.Select;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class YourMapBadgeTest
    {
        private static BeatmapInfo add(BeatmapSetInfo set, string name, int onlineId)
        {
            var beatmap = new BeatmapInfo { DifficultyName = name, OnlineID = onlineId, BeatmapSet = set };
            set.Beatmaps.Add(beatmap);
            return beatmap;
        }

        [TestCase("Easy (fast edit)", "Easy")]
        [TestCase("Easy (copy)", "Easy")]
        [TestCase("Easy (copy) (2)", "Easy")]
        [TestCase("alone (copy) (copy) (1)", "alone")]
        [TestCase("Easy", "Easy")]
        [TestCase("practic", "practic")]
        public void TestMadeFrom(string name, string from) => Assert.That(YourMapBadge.MadeFrom(name), Is.EqualTo(from));

        [Test]
        public void TestOnlyTheDifficultyItWasMadeFromIsMarked()
        {
            var set = new BeatmapSetInfo { OnlineID = 5 };
            var easy = add(set, "Easy", 10);
            var normal = add(set, "Normal", 11);
            var mine = add(set, "Easy (fast edit)", -1);

            Assert.That(YourMapBadge.KindOf(easy), Is.EqualTo(YourMapBadge.BadgeKind.HasYourMap));
            Assert.That(YourMapBadge.KindOf(normal), Is.EqualTo(YourMapBadge.BadgeKind.None), "no edit of this one");
            Assert.That(YourMapBadge.KindOf(mine), Is.EqualTo(YourMapBadge.BadgeKind.None), "your own aren't marked");
            Assert.That(YourMapBadge.KindOf(set), Is.EqualTo(YourMapBadge.BadgeKind.HasYourMap));
        }

        [Test]
        public void TestAnOriginalWhoseNameEndsInANumber()
        {
            var set = new BeatmapSetInfo { OnlineID = 7 };
            var insane2 = add(set, "Insane (2)", 13);
            var insane = add(set, "Insane", 14);
            add(set, "Insane (2) (copy)", -1);

            Assert.That(YourMapBadge.KindOf(insane2), Is.EqualTo(YourMapBadge.BadgeKind.HasYourMap));
            Assert.That(YourMapBadge.KindOf(insane), Is.EqualTo(YourMapBadge.BadgeKind.HasYourMap), "the name also reads as a copy of a copy of Insane");
        }

        [Test]
        public void TestARenamedEditMarksNothing()
        {
            var set = new BeatmapSetInfo { OnlineID = 6 };
            var easy = add(set, "Easy", 12);
            add(set, "practic", 0);

            Assert.That(YourMapBadge.KindOf(easy), Is.EqualTo(YourMapBadge.BadgeKind.None));
            Assert.That(YourMapBadge.KindOf(set), Is.EqualTo(YourMapBadge.BadgeKind.None));
        }

        [Test]
        public void TestTheGamesOwnSampleMapIsNotYours()
        {
            var builtIn = new BeatmapSetInfo { OnlineID = -1, Protected = true };
            var easy = add(builtIn, "Easy", 0);
            add(builtIn, "Easy (copy)", 0);

            Assert.That(YourMapBadge.KindOf(easy), Is.EqualTo(YourMapBadge.BadgeKind.None));
        }
    }
}
