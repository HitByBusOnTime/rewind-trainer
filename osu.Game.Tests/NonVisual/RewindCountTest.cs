// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Scoring;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class RewindCountTest
    {
        private static ScoreInfo saved(int rewinds)
        {
            var ruleset = new OsuRuleset().RulesetInfo;
            var played = new ScoreInfo { Ruleset = ruleset };
            played.APIMods = ModRewind.WithRewindCounts(new Mod[] { new OsuModHidden(), new OsuModRewindOnMiss { Rewinds = rewinds } });

            // As it comes back from the database.
            return new ScoreInfo { Ruleset = ruleset, ModsJson = played.ModsJson };
        }

        [Test]
        public void TestCountComesBackWithTheScore() => Assert.That(ModRewind.RewindsIn(saved(4)), Is.EqualTo(4));

        [Test]
        public void TestNoRewindsIsStillSaid() => Assert.That(ModRewind.RewindsIn(saved(0)), Is.EqualTo(0));

        [Test]
        public void TestTheCountDoesNotChangeTheMods()
        {
            var mods = saved(7).Mods;

            Assert.That(mods.Select(m => m.GetType()), Is.EquivalentTo(new[] { typeof(OsuModHidden), typeof(OsuModRewindOnMiss) }));
            Assert.That(mods.OfType<OsuModRewindOnMiss>().Single().Rewinds, Is.Zero, "the count isn't a setting");
        }

        [Test]
        public void TestPlayWithoutARewindModHasNoCount()
        {
            var score = new ScoreInfo { Ruleset = new OsuRuleset().RulesetInfo, Mods = new Mod[] { new OsuModHidden() } };
            Assert.That(ModRewind.RewindsIn(score), Is.Null);
        }

        [Test]
        public void TestOldScoreHasNoCount()
        {
            var score = new ScoreInfo { Ruleset = new OsuRuleset().RulesetInfo, Mods = new Mod[] { new OsuModRewindOnMiss() } };
            Assert.That(ModRewind.RewindsIn(score), Is.Null);
        }
    }
}
