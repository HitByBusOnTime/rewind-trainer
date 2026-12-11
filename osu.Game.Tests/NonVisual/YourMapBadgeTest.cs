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
            Assert.That(YourMapBadge.KindOf(set), Is.EqualTo(YourMapBadge.BadgeKind.HasYourMap));

            var yours = YourMapBadge.MarkOf(mine);
            Assert.That(yours.Kind, Is.EqualTo(YourMapBadge.BadgeKind.MadeFrom));
            Assert.That(yours.Text, Is.EqualTo("FROM Easy"));
            Assert.That(yours.Colour, Is.EqualTo(YourMapBadge.MarkOf(easy).Colour), "your edit has the colour of the map it came from");
        }

        [Test]
        public void TestAnOriginalWhoseNameEndsInANumber()
        {
            var set = new BeatmapSetInfo { OnlineID = 7 };
            var insane2 = add(set, "Insane (2)", 13);
            var insane = add(set, "Insane", 14);
            var mine = add(set, "Insane (2) (copy)", -1);

            Assert.That(YourMapBadge.KindOf(insane2), Is.EqualTo(YourMapBadge.BadgeKind.HasYourMap));
            Assert.That(YourMapBadge.KindOf(insane), Is.EqualTo(YourMapBadge.BadgeKind.None), "the nearest name wins, so the edit belongs to Insane (2) only");
            Assert.That(YourMapBadge.MarkOf(mine).Text, Is.EqualTo("FROM Insane (2)"));
        }

        [Test]
        public void TestEachPairHasItsOwnColour()
        {
            var set = new BeatmapSetInfo { OnlineID = 8 };
            var easy = add(set, "Easy", 20);
            var hard = add(set, "Hard", 21);
            add(set, "Normal", 22);
            var easyCopy = add(set, "Easy (copy)", -1);
            var easyCopyOfCopy = add(set, "Easy (copy) (copy)", -1);
            var hardEdit = add(set, "Hard (fast edit)", -1);

            var easyColour = YourMapBadge.MarkOf(easy).Colour;
            var hardColour = YourMapBadge.MarkOf(hard).Colour;

            Assert.That(hardColour, Is.Not.EqualTo(easyColour), "two pairs in one set never share a colour");
            Assert.That(YourMapBadge.MarkOf(easyCopy).Colour, Is.EqualTo(easyColour));
            Assert.That(YourMapBadge.MarkOf(easyCopyOfCopy).Colour, Is.EqualTo(easyColour), "a copy of your copy still belongs to Easy");
            Assert.That(YourMapBadge.MarkOf(easyCopyOfCopy).Text, Is.EqualTo("FROM Easy"));
            Assert.That(YourMapBadge.MarkOf(hardEdit).Colour, Is.EqualTo(hardColour));
            Assert.That(YourMapBadge.MarkOf(hardEdit).Text, Is.EqualTo("FROM Hard"));
        }

        [Test]
        public void TestALongNameIsShortened()
        {
            var set = new BeatmapSetInfo { OnlineID = 9 };
            add(set, "Lemon's Extra Extreme Insane", 30);
            var mine = add(set, "Lemon's Extra Extreme Insane (fast edit)", -1);

            Assert.That(YourMapBadge.MarkOf(mine).Text, Is.EqualTo("FROM Lemon's Extra Ext…"));
        }

        [Test]
        public void TestARenamedEditMarksNothing()
        {
            var set = new BeatmapSetInfo { OnlineID = 6 };
            var easy = add(set, "Easy", 12);
            var practic = add(set, "practic", 0);

            Assert.That(YourMapBadge.KindOf(easy), Is.EqualTo(YourMapBadge.BadgeKind.None));
            Assert.That(YourMapBadge.KindOf(practic), Is.EqualTo(YourMapBadge.BadgeKind.None));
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

        [TestCase(0, 10000, 0)]
        [TestCase(4000, 10000, 40)]
        [TestCase(4099, 10000, 40)]
        [TestCase(12000, 10000, 100)]
        public void TestStartPercent(double yours, double songLength, int expected)
            => Assert.That(YourMapBadge.StartPercent(yours, songLength), Is.EqualTo(expected));

        /// <summary>
        /// The user's Galaxy Collapse edit, starting at 5:25.818 in a song of about 6:46: the editor says 80% there.
        /// Counted against the original's notes (0:00.013 to about 5:54) it said 92%, which the editor puts at 6:13, past the last note.
        /// </summary>
        [Test]
        public void TestCountsLikeTheEditor() => Assert.That(YourMapBadge.StartPercent(325818, 406000), Is.EqualTo(80));

        [Test]
        public void TestNoLengthNoPercent() => Assert.That(YourMapBadge.StartPercent(5000, 0), Is.Null);

        [Test]
        public void TestACopyOfACopyIsMeasuredAgainstTheOriginal()
        {
            var set = new BeatmapSetInfo { OnlineID = 5 };
            var insane = add(set, "Insane", 10);
            add(set, "Insane (fast edit)", -1);
            add(set, "Insane (fast edit) (2)", -1);
            var copyOfCopy = add(set, "Insane (fast edit) (2) (fast edit)", -1);

            var mark = YourMapBadge.MarkOf(copyOfCopy);

            Assert.That(mark.Source, Is.SameAs(insane));
            Assert.That(mark.Yours, Is.SameAs(copyOfCopy));
            Assert.That(mark.Text, Is.EqualTo("FROM Insane"));
        }
    }
}
