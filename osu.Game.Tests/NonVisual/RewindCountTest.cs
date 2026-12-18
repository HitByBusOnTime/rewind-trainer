// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Scoring;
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

        private static ScoreInfo savedAt(double? topSpeed, params Mod[] others)
        {
            var ruleset = new OsuRuleset().RulesetInfo;
            var played = new ScoreInfo { Ruleset = ruleset };
            played.APIMods = ModRewind.WithRewindCounts(others.Append(new OsuModRewindOverloadOnMiss { Rewinds = 3, TopSpeed = topSpeed, NotesBetweenMisses = { Value = 50 } }));

            return new ScoreInfo { Ruleset = ruleset, ModsJson = played.ModsJson };
        }

        private static double worth(IEnumerable<Mod> mods) => new OsuRuleset().CreateScoreMultiplierCalculator(new ScoreMultiplierContext(new BeatmapDifficulty())).CalculateFor(mods);

        [TestCase(0.65)]
        [TestCase(1)]
        [TestCase(1.2)]
        public void TestScoreIsWorthItsTopSpeed(double speed)
        {
            var score = savedAt(speed);

            Assert.That(ModRewind.TopSpeedIn(score), Is.EqualTo(speed));
            Assert.That(ModRewind.RewindsIn(score), Is.EqualTo(3));
            Assert.That(worth(score.Mods), Is.EqualTo(speed).Within(0.0001));
            Assert.That(score.Mods.OfType<ModRewind>().Single().NotesBetweenMisses.Value, Is.EqualTo(50), "the settings are still there");
        }

        [Test]
        public void TestOtherModsStillCount() => Assert.That(worth(savedAt(0.8, new OsuModRandom()).Mods), Is.EqualTo(0.8 * 0.7).Within(0.0001));

        [Test]
        public void TestOldScoreKeepsItsWorth()
        {
            Assert.That(ModRewind.TopSpeedIn(savedAt(null)), Is.Null);
            Assert.That(worth(savedAt(null).Mods), Is.EqualTo(1));
            Assert.That(ModRewind.TopSpeedIn(saved(4)), Is.Null, "a mod that doesn't change the speed");
            Assert.That(worth(saved(4).Mods), Is.EqualTo(worth(new Mod[] { new OsuModHidden() })));
        }

        [Test]
        public void TestReplayKeepsTheSpeedAndNewPlayDoesNot()
        {
            var mod = savedAt(0.65).Mods.OfType<ModRewind>().Single();

            // Watching a replay clones the mods of the score.
            Assert.That(((ModRewind)mod.DeepClone()).TopSpeed, Is.EqualTo(0.65));

            // "Use these mods" on a score.
            var forNewPlay = (ModRewind)ModRewind.ForNewPlay(mod);
            Assert.That(forNewPlay.TopSpeed, Is.Null);
            Assert.That(forNewPlay.NotesBetweenMisses.Value, Is.EqualTo(50));
            Assert.That(mod.TopSpeed, Is.EqualTo(0.65), "the score itself is left alone");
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
