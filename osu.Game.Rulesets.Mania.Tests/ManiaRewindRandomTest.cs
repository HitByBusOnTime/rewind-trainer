// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mania.Mods;

namespace osu.Game.Rulesets.Mania.Tests
{
    [TestFixture]
    public class ManiaRewindRandomTest
    {
        [TestCase(4)]
        [TestCase(7)]
        public void TestColumnsSwap(int keys)
        {
            var random = new Random(1);

            for (int i = 0; i < 200; i++)
            {
                // A stream with no column twice in a row, and what comes after it.
                int last = -1;
                int[] lanes = Enumerable.Range(0, 16).Select(_ => last = Enumerable.Range(0, keys).Where(c => c != last).ElementAt(random.Next(keys - 1))).ToArray();
                (int column, double start, double end)[] stream = lanes.Select((c, n) => (c, 1000 + 100.0 * n, 1000 + 100.0 * n)).ToArray();
                double closest = stream.Min(a => stream.Where(b => b.column == a.column && b.start > a.start).Select(b => b.start - a.start).DefaultIfEmpty(double.PositiveInfinity).Min());

                int[]? columns = ManiaModRewindRandom.Find(keys, stream[..8].Select(n => (n.column, n.column, n.start, n.end)).ToArray(), stream[8..], closest, random);

                Assert.That(columns, Is.Not.Null);
                Assert.That(columns!.Distinct().Count(), Is.EqualTo(keys));
                Assert.That(stream[..8].Any(n => columns[n.column] != n.column));

                // The first that stays isn't in the column of the last that moved: that would be a jack the map doesn't have.
                Assert.That(columns[lanes[7]], Is.Not.EqualTo(lanes[8]));
            }
        }

        [Test]
        public void TestNothingUnderAHeldNote()
        {
            var random = new Random(2);

            for (int i = 0; i < 200; i++)
            {
                // Held in the first column since before the rewind, and till after its last note.
                var notes = new[] { (1, 1, 1000.0, 1000.0), (2, 2, 1200.0, 1200.0), (3, 3, 1400.0, 1900.0) };
                int[]? columns = ManiaModRewindRandom.Find(5, notes, new[] { (0, 0.0, 1300.0), (3, 2100.0, 2100.0) }, 100, random);

                Assert.That(columns, Is.Not.Null);
                Assert.That(columns![1], Is.Not.Zero);
                Assert.That(columns[2], Is.Not.Zero);
            }
        }

        /// <summary>
        /// Where a wrong key is shown once the columns have swapped: with the notes that were in it, and never in the column of the note it was for.
        /// </summary>
        [Test]
        public void TestLanesStayApart()
        {
            var random = new Random(4);

            for (int i = 0; i < 500; i++)
            {
                // Notes that were in other columns than the map has them, the first few in others again. One column has a long note in it that was held already.
                int[] first = shuffled(), second = shuffled(), columns = shuffled();
                var notes = Enumerable.Range(0, 12).Select(n => (start: 1000 + 100.0 * n, inMap: random.Next(1, 7))).Select((n, at) => (n.start, n.inMap, was: (at < 5 ? first : second)[n.inMap])).ToArray();

                int[] now = ManiaModRewindRandom.LanesAt(2500, columns, notes, new[] { (0, 2600.0) });
                Assert.That(now.Order(), Is.EqualTo(Enumerable.Range(0, 7)));
                Assert.That(now[0], Is.Zero);

                foreach (var note in notes)
                {
                    now = ManiaModRewindRandom.LanesAt(note.start, columns, notes, Array.Empty<(int, double)>());
                    Assert.That(now[note.was], Is.EqualTo(columns[note.inMap]));
                }
            }

            int[] shuffled()
            {
                int[] others = Enumerable.Range(1, 6).ToArray();
                random.Shuffle(others);
                return others.Prepend(0).ToArray();
            }
        }

        [Test]
        public void TestNowhereToGo()
        {
            var random = new Random(3);

            Assert.That(ManiaModRewindRandom.Find(1, new[] { (0, 0, 1000.0, 1000.0) }, Array.Empty<(int, double, double)>(), 100, random), Is.Null);

            // All columns but its own are held.
            Assert.That(ManiaModRewindRandom.Find(2, new[] { (0, 0, 1000.0, 1000.0) }, new[] { (1, 0.0, 3000.0) }, 100, random), Is.Null);
        }
    }
}
