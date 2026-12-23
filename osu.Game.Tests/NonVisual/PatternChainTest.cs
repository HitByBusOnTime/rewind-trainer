// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Legacy;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Taiko;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Rewind Trainer: each part of the Practice map after what prepares it (<see cref="PatternChain"/>).
    /// </summary>
    public class PatternChainTest
    {
        private static PracticeSpots.Spot spot(string map, double start = 0, double end = 5000) => new PracticeSpots.Spot(map, start, end, default);

        private static PatternChain.Piece piece(PracticeSpots.Spot spot, params (int way, int times, double misses)[] ways)
            => new PatternChain.Piece(spot, ways.ToDictionary(w => w.way, w => (w.times, w.misses)));

        private static IReadOnlyList<string> order(params PatternChain.Piece[] pieces)
            => PatternChain.Order(pieces.Select(p => p.Spot), s => pieces.Single(p => p.Spot == s)).Select(s => s.Map).ToList();

        /// <summary>
        /// The hardest is still what it's for, but what carries it comes before, and before that what carries that one.
        /// </summary>
        [Test]
        public void TestEachStepCarriesTheNext()
        {
            Assert.That(order(
                piece(spot("goal"), (1, 5, 0.1), (2, 5, 2)),
                piece(spot("nothing alike"), (9, 10, 1)),
                piece(spot("step"), (2, 5, 0.5), (3, 5, 1)),
                piece(spot("start"), (3, 8, 0.2))), Is.EqualTo(new[] { "start", "step", "goal", "nothing alike" }));
        }

        /// <summary>
        /// It starts where the player is: nothing is added or left out, and what's alike comes from the easier to the harder one, not the other way round.
        /// </summary>
        [Test]
        public void TestOnlyTheOrderChanges()
        {
            var random = new Random(1);
            var pieces = Enumerable.Range(0, 60).Select(i => piece(spot($"{i % 25}", i * 10_000, i * 10_000 + 5000),
                Enumerable.Range(0, 6).Select(_ => random.Next(12)).Distinct().Select(w => (w, random.Next(1, 9), random.NextDouble())).ToArray())).ToArray();
            var spots = pieces.Select(p => p.Spot).ToList();

            var ordered = PatternChain.Order(spots, s => pieces.Single(p => p.Spot == s));

            Assert.That(ordered, Is.EquivalentTo(spots));
            Assert.That(ordered.Zip(ordered.Skip(1), (a, b) => a.Map == b.Map), Has.None.True, "never the same song twice in a row");
            Assert.That(order(piece(spot("easier"), (1, 5, 0.2)), piece(spot("harder"), (1, 5, 2))), Is.EqualTo(new[] { "easier", "harder" }));
            Assert.That(order(piece(spot("harder"), (1, 5, 2)), piece(spot("easier"), (1, 5, 0.2))), Is.EqualTo(new[] { "easier", "harder" }));
        }

        /// <summary>
        /// What was prepared already needs no more of it: the rest keeps its order, the most important first.
        /// </summary>
        [Test]
        public void TestWhatIsPreparedNeedsNoMore()
        {
            Assert.That(order(
                piece(spot("first"), (1, 20, 3)),
                piece(spot("second"), (1, 20, 3.5)),
                piece(spot("a"), (1, 20, 0.2)),
                piece(spot("b"), (1, 1, 0.1))), Is.EqualTo(new[] { "a", "first", "second", "b" }));
        }

        [Test]
        public void TestWithoutPiecesAsBefore()
        {
            var spots = new[] { spot("c"), spot("a"), spot("b") };

            Assert.That(PatternChain.Order(spots), Is.EqualTo(spots));
            Assert.That(PatternChain.Order(spots, s => piece(s)), Is.EqualTo(spots), "nothing known of them");
        }

        [Test]
        public void TestEndlessTakesWhatPreparesTheStuckSpots()
        {
            var pieces = new[] { piece(spot("other"), (7, 9, 1)), piece(spot("little"), (1, 1, 1)), piece(spot("much"), (1, 6, 1), (2, 6, 1)) };
            var goals = new[] { piece(spot("stuck"), (1, 5, 1), (2, 5, 1)) };

            Assert.That(PatternChain.MostHelpfulFirst(pieces.Select(p => p.Spot), goals, s => pieces.Single(p => p.Spot == s)).Select(s => s.Map), Is.EqualTo(new[] { "much", "little", "other" }));
            Assert.That(PatternChain.MostHelpfulFirst(pieces.Select(p => p.Spot), Array.Empty<PatternChain.Piece>(), s => throw new InvalidOperationException()).Select(s => s.Map),
                Is.EqualTo(new[] { "other", "little", "much" }), "nothing stuck: as they were");
        }

        /// <summary>
        /// In every mode: the same moves as fast in real time are the same, whatever the song's beat, and slower ones aren't.
        /// </summary>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void TestTheSameMovesAtTheSameRealSpeed(int mode)
        {
            var hard = pieceIn(mode, 150, 300, 2);
            var alike = pieceIn(mode, 150, 450, 1);
            var slower = pieceIn(mode, 300, 300, 1);

            Assert.That(hard.Ways.Values.Sum(w => w.times), Is.EqualTo(19), "every note but the first");
            Assert.That(alike.Ways.Keys, Is.EquivalentTo(hard.Ways.Keys), "another beat, as fast");
            Assert.That(PatternChain.Help(alike, hard), Is.GreaterThan(PatternChain.Help(hard, alike)));
            Assert.That(PatternChain.Help(slower, hard), Is.Zero);
            Assert.That(PatternChain.Order(new[] { hard.Spot, slower.Spot, alike.Spot }, s => new[] { hard, slower, alike }.Single(p => p.Spot == s)),
                Is.EqualTo(new[] { alike.Spot, hard.Spot, slower.Spot }));
        }

        private static PatternChain.Piece pieceIn(int mode, double gap, double beat, double misses)
        {
            Ruleset ruleset = mode switch { 1 => new TaikoRuleset(), 2 => new CatchRuleset(), 3 => new ManiaRuleset(), _ => new OsuRuleset() };
            var map = new Beatmap { BeatmapInfo = { Ruleset = ruleset.RulesetInfo, Difficulty = new BeatmapDifficulty { CircleSize = 4 } } };
            map.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = beat });

            for (int i = 0; i < 20; i++)
                map.HitObjects.Add(note(mode, 1000 + i * gap, i));

            var playable = new FlatWorkingBeatmap(map).GetPlayableBeatmap(ruleset.RulesetInfo);

            return PatternChain.Of(spot($"{gap} {beat}", 1000, 1000 + 19 * gap), playable, mode, playable.HitObjects.Select(o => o.StartTime).Distinct().ToDictionary(t => t, _ => misses / 20));
        }

        private static HitObject note(int mode, double time, int i) => mode == 3
            ? new ConvertHitCircle { StartTime = time, Position = new Vector2(64 + i % 4 * 128, 192), Samples = { new HitSampleInfo(HitSampleInfo.HIT_NORMAL) } }
            : new ConvertHitCircle { StartTime = time, Position = new Vector2(100 + i % 2 * 200, 192), Samples = { new HitSampleInfo(HitSampleInfo.HIT_NORMAL) } };
    }
}
