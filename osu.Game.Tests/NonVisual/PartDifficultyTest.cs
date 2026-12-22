// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    [DefaultFloatingPointTolerance(0.0051)]
    public class PartDifficultyTest
    {
        private const int between_misses = 30;

        /// <summary>
        /// An easy start, then a hard part, then easy again, each with its own time between notes.
        /// </summary>
        private static double[] easyThenHard(int easy = 40, int hard = 100, double easyGap = 600, double hardGap = 200)
        {
            var starts = new List<double> { 1000 };

            for (int i = 1; i < easy * 2 + hard; i++)
                starts.Add(starts[^1] + (i > easy && i <= easy + hard ? hardGap : easyGap));

            return starts.ToArray();
        }

        private static PartDifficulty partsOf(double[] starts, double[]? efforts = null)
            => new PartDifficulty(starts, starts.Select(_ => 1d).ToArray(), efforts ?? starts.Select(_ => 1d).ToArray(), mostChange: _ => 0.02);

        private static List<HitObject> notesAt(IEnumerable<double> starts) => starts.Select(s => new HitObject { StartTime = s }).ToList();

        [Test]
        public void TestNothingToCompare()
        {
            Assert.That(partsOf(Array.Empty<double>()).SpeedAt(0), Is.EqualTo(1));
            Assert.That(partsOf(new double[] { 1000 }).SpeedAt(0), Is.EqualTo(1).Within(0.001));
            Assert.That(partsOf(new double[] { 1000, 1200 }, new double[2]).SpeedAt(1), Is.EqualTo(1), "no effort at all");
            Assert.That(partsOf(new double[] { 1000, 1200 }).DemandOf(-1), Is.EqualTo(1));
            Assert.That(partsOf(new double[] { 1000, 1200 }).DemandOf(2), Is.EqualTo(1));
        }

        [Test]
        public void TestSameAllThroughIsOneSpeed()
        {
            var parts = partsOf(Enumerable.Range(0, 300).Select(i => 1000 + i * 300d).ToArray());

            for (int i = 10; i < 300; i++)
            {
                Assert.That(parts.SpeedAt(i), Is.EqualTo(1).Within(0.01));
                Assert.That(parts.DemandOf(i), Is.EqualTo(1).Within(0.01));
            }
        }

        [Test]
        public void TestHardPartIsSlowerAndEasyPartsFaster()
        {
            var parts = partsOf(easyThenHard());

            Assert.That(parts.DemandOf(30), Is.LessThan(0.9));
            Assert.That(parts.DemandOf(90), Is.GreaterThan(1.05));

            Assert.That(parts.SpeedAt(0), Is.EqualTo(1).Within(0.02), "not faster before anything was played");
            Assert.That(parts.SpeedAt(90), Is.LessThan(0.97));
            Assert.That(parts.SpeedAt(175), Is.GreaterThan(1.15));
        }

        [Test]
        public void TestSlowsDownBeforeTheHardPart()
        {
            var parts = partsOf(easyThenHard());

            // The first note after a short gap is the 42nd.
            Assert.That(parts.SpeedAt(25), Is.GreaterThan(parts.SpeedAt(41) + 0.1));
            Assert.That(parts.SpeedAt(50), Is.EqualTo(parts.SpeedAt(90)).Within(0.04), "soon as slow as in the middle of it");

            for (int i = 0; i < 180; i++)
                Assert.That(parts.SpeedAt(i) * parts.DemandOf(i), Is.LessThan(1.15), $"never much harder than the rest, also at {i}");

            for (int i = 1; i < 180; i++)
                Assert.That(parts.SpeedAt(i) / parts.SpeedAt(i - 1), Is.InRange(1 / 1.0201, 1.0201), $"no jump at {i}");
        }

        [Test]
        public void TestMissedAsOftenAsAtOneSpeed()
        {
            var parts = partsOf(easyThenHard());
            double misses = Enumerable.Range(0, 180).Average(i => Math.Pow(parts.SpeedAt(i) * parts.DemandOf(i), 1 / SpeedPrediction.STEEPNESS));

            // The speed at the start is held back, so it's a little easier.
            Assert.That(misses, Is.EqualTo(1).Within(0.1));
        }

        [Test]
        public void TestEffortCountsNotOnlyHowManyThereAre()
        {
            double[] starts = Enumerable.Range(0, 200).Select(i => 1000 + i * 300d).ToArray();
            var parts = partsOf(starts, starts.Select((_, i) => i is >= 100 and < 150 ? 3d : 1).ToArray());

            Assert.That(parts.DemandOf(125), Is.GreaterThan(parts.DemandOf(50) * 1.3));
            Assert.That(parts.SpeedAt(125), Is.LessThan(parts.SpeedAt(50) * 0.8));
        }

        [Test]
        public void TestAFewEasyNotesDontMakeTheMusicRace()
        {
            // Five easy notes in the middle of a hard part.
            double[] starts = Enumerable.Range(0, 200).Select(i => 1000 + i * 200d).ToArray();
            var parts = partsOf(starts, starts.Select((_, i) => i is >= 100 and < 105 ? 0.2 : 1).ToArray());

            Assert.That(parts.SpeedAt(102), Is.EqualTo(parts.SpeedAt(60)).Within(0.1));
        }

        /// <summary>
        /// What was reported: an easy start took the map to 120%, and the hard part after it was played at that speed.
        /// </summary>
        [Test]
        public void TestEasyStartIsNoProofForTheHardPart()
        {
            double[] starts = easyThenHard(60, 200);

            var speed = new MeasuredMapSpeed(notesAt(starts), between_misses);
            double fastest = 0;

            for (int i = 0; i < 61; i++)
            {
                speed.Hit(starts[i]);
                fastest = Math.Max(fastest, speed.Speed);
            }

            Assert.That(fastest, Is.GreaterThan(1.2), "the easy part itself may get faster");
            Assert.That(speed.Speed, Is.LessThan(fastest - 0.15), "but not the hard part after it");
            
            // Hitting 60 easy notes in a row does say something, but not that all of the map can be played like the easy part.
            Assert.That(speed.Estimate, Is.LessThan(fastest - 0.2));
        }

        [Test]
        public void TestStartsWhereOtherMapsSay()
        {
            var starts = easyThenHard();
            double? asked = null;

            var speed = new MeasuredMapSpeed(notesAt(starts), between_misses, expectedFor: effort =>
            {
                asked = effort;
                return 0.8;
            });

            Assert.That(asked, Is.EqualTo(speed.Effort));
            Assert.That(speed.Speed, Is.InRange(0.69, 0.78));
            Assert.That(speed.Estimate, Is.InRange(0.69, 0.78));

            // What's known about the map itself is better.
            Assert.That(new MeasuredMapSpeed(notesAt(starts), between_misses, 1.2, expectedFor: _ => 2).Speed, Is.EqualTo(1.2).Within(0.02));
            Assert.That(new MeasuredMapSpeed(notesAt(starts), between_misses, expectedFor: _ => null).Speed, Is.InRange(0.8, 0.9));
            Assert.That(new MeasuredMapSpeed(notesAt(starts), between_misses, expectedFor: _ => 0.001).Speed, Is.EqualTo(0.01), "never under one percent");
        }

        /// <summary>
        /// In a Practice map's parts the hard notes play at the speed of the rest of their map: it doesn't slow down there until each part is missed about once.
        /// </summary>
        [Test]
        public void TestPracticePartsPlayHardNotesAtTheMapsSpeed()
        {
            var starts = easyThenHard();

            double speedAt(bool practice, int note)
            {
                var speed = new MeasuredMapSpeed(notesAt(starts), between_misses, 1) { NoSlowerAtHardNotes = practice };
                speed.StartAt(starts[note]);
                return speed.Speed;
            }

            Assert.That(speedAt(false, 90), Is.LessThan(speedAt(false, 10) * 0.97), "slower at the hard part of the map itself");
            Assert.That(speedAt(true, 90), Is.EqualTo(speedAt(true, 10)).Within(0.001), "not in a part of a Practice map");
        }

        [Test]
        public void TestEffortComparesMaps()
        {
            double[] slow = Enumerable.Range(0, 200).Select(i => 1000 + i * 400d).ToArray();
            double[] fast = Enumerable.Range(0, 200).Select(i => 1000 + i * 200d).ToArray();

            Assert.That(partsOf(fast).Effort, Is.GreaterThan(partsOf(slow).Effort + 0.3));
            Assert.That(partsOf(slow, slow.Select(_ => 2d).ToArray()).Effort, Is.EqualTo(partsOf(slow).Effort + Math.Log(2)).Within(0.001));
            Assert.That(partsOf(Array.Empty<double>()).Effort, Is.Null);
        }

        [Test]
        public void TestEasyPartDoesntCountAsFaster()
        {
            double[] starts = easyThenHard(80, 200);

            var speed = new MeasuredMapSpeed(notesAt(starts), between_misses, 1, expectedFor: _ => 1);
            double fastest = 0;

            for (int i = 0; i < 80; i++)
            {
                speed.Hit(starts[i]);
                fastest = Math.Max(fastest, speed.Speed);
            }

            Assert.That(fastest, Is.GreaterThan(1.1));
            Assert.That(speed.KeptUp, Is.LessThan(fastest - 0.05));
            Assert.That(speed.FastestPlayed, Is.LessThan(fastest - 0.05));
        }

        /// <summary>
        /// Made-up players on a map with easy and hard parts. The hard parts should be missed less than at one speed for all, and the map still find the player's speed.
        /// </summary>
        [TestCase(0.8)]
        [TestCase(1)]
        [TestCase(1.5)]
        public void TestFindsTheSpeedOnAMapWithEasyAndHardParts(double real)
        {
            var starts = new List<double> { 1000 };

            for (int i = 1; i < 900; i++)
                starts.Add(starts[^1] + (i / 60 % 2 == 0 ? 450 : 180));

            var parts = partsOf(starts.ToArray());
            var random = new Random(1);
            var found = new List<double>();
            double hardMisses = 0;
            int hardNotes = 0;

            for (int play = 0; play < 12; play++)
            {
                var speed = new MeasuredMapSpeed(notesAt(starts), between_misses);

                for (int i = 0; i < starts.Count; i++)
                {
                    bool missed = random.NextDouble() < 1 - Math.Exp(-SpeedPrediction.MissesAt(Math.Log(speed.Speed * parts.DemandOf(i) / real), between_misses));

                    if (i > 300 && parts.DemandOf(i) > 1)
                    {
                        hardNotes++;
                        hardMisses += missed ? 1 : 0;
                    }

                    if (missed)
                        speed.Missed(starts[i]);

                    speed.Hit(starts[i]);
                }

                found.Add(speed.UsualSpeed!.Value);
            }

            Assert.That(found.Average(), Is.EqualTo(real).Within(real * 0.12));
            Assert.That(hardMisses / hardNotes, Is.LessThan(0.05));
        }
    }
}
