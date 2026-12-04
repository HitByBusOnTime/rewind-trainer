// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using NUnit.Framework;
using osu.Game.Rulesets.Mania.Judgements;
using osu.Game.Rulesets.Mania.Scoring;
using osu.Game.Rulesets.Scoring;

namespace osu.Game.Rulesets.Mania.Tests
{
    [TestFixture]
    public class ManiaJudgementsWithoutPerfectAndGoodTest
    {
        [Test]
        public void TestPerfectBecomesGreatAndGoodBecomesOk()
        {
            var windows = new ManiaHitWindows();
            windows.SetDifficulty(8);

            Assert.That(windows.IsHitResultAllowed(HitResult.Perfect), Is.False);
            Assert.That(windows.IsHitResultAllowed(HitResult.Good), Is.False);

            // Spot on, which used to be a Perfect.
            Assert.That(windows.ResultFor(0), Is.EqualTo(HitResult.Great));

            // Just outside the Great window, which used to be a Good.
            Assert.That(windows.ResultFor(windows.WindowFor(HitResult.Great) + 1), Is.EqualTo(HitResult.Ok));
            Assert.That(windows.ResultFor(-(windows.WindowFor(HitResult.Great) + 1)), Is.EqualTo(HitResult.Ok));

            Assert.That(windows.ResultFor(windows.WindowFor(HitResult.Meh)), Is.EqualTo(HitResult.Meh));
        }

        [Test]
        public void TestGreatIsTheBest()
        {
            Assert.That(new ManiaJudgement().MaxResult, Is.EqualTo(HitResult.Great));
            Assert.That(new ManiaRuleset().GetValidHitResults(), Has.No.Member(HitResult.Perfect).And.No.Member(HitResult.Good));
        }
    }
}
