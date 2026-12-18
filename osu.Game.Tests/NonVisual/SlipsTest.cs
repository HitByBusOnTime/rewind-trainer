// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class SlipsTest
    {
        private Slips slips = null!;

        /// <summary>
        /// A note every 100 ms, some of them chords.
        /// </summary>
        [SetUp]
        public void SetUp() => slips = new Slips(Enumerable.Range(0, 100).SelectMany(i => Enumerable.Repeat(i * 100d, 1 + i % 3)));

        /// <summary>
        /// A rewind goes back four notes.
        /// </summary>
        private bool slip(double time) => slips.IsAgain(time, time - 400);

        [Test]
        public void TestPlaysOnAfterOneNowAndThen()
        {
            for (int time = 1000; time < 9000; time += 600)
                Assert.That(slip(time), Is.False, $"at {time}");
        }

        [Test]
        public void TestGoesBackForAnotherInTheSameStretch()
        {
            Assert.That(slip(1000), Is.False);
            Assert.That(slip(1300), Is.True);
        }

        [Test]
        public void TestGoesBackForTheSameNoteNextTime()
        {
            Assert.That(slip(1000), Is.False);

            slips.Missed(1800);
            slips.WentBack(1900, 900);

            // Just before the next note.
            Assert.That(slip(1090), Is.True);
            slips.WentBack(1100, 700);

            // It went well this time.
            slips.Missed(1800);
            slips.WentBack(1900, 900);
            Assert.That(slip(1000), Is.False);
        }

        [Test]
        public void TestMissedNoteIsNoSlipNextTime()
        {
            slips.Missed(1800);
            slips.WentBack(1900, 1400);

            Assert.That(slip(1800), Is.True);
        }

        [Test]
        public void TestNotReachedAgainYet()
        {
            Assert.That(slip(1500), Is.False);
            slips.Missed(1800);
            slips.WentBack(1900, 1000);

            // Missed before it got there.
            slips.Missed(1200);
            slips.WentBack(1300, 800);

            Assert.That(slip(1500), Is.True);
        }

        [Test]
        public void TestOneInEachPassAtDifferentNotes()
        {
            for (int pass = 0; pass < 4; pass++)
            {
                Assert.That(slips.IsAgain(1000 + pass * 200, 900), Is.False, $"pass {pass}");
                slips.WentBack(2000, 900);
            }

            Assert.That(slips.IsAgain(1000, 900), Is.False);
            Assert.That(slips.IsAgain(1900, 900), Is.True, "two in one pass");
        }
    }
}
