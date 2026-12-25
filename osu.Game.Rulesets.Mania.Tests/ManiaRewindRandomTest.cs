// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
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
                var notes = Enumerable.Range(0, 12).Select(n => (start: 1000 + 100.0 * n, inMap: random.Next(1, 7))).Select((n, at) => (n.start, was: (at < 5 ? first : second)[n.inMap], now: columns[n.inMap])).ToArray();

                int[] now = ManiaModRewindRandom.LanesAt(2500, 7, notes, new[] { (0, 2600.0) });
                Assert.That(now.Order(), Is.EqualTo(Enumerable.Range(0, 7)));
                Assert.That(now[0], Is.Zero);

                foreach (var note in notes)
                {
                    now = ManiaModRewindRandom.LanesAt(note.start, 7, notes, Array.Empty<(int, double)>());
                    Assert.That(now[note.was], Is.EqualTo(note.now));
                }
            }

            int[] shuffled()
            {
                int[] others = Enumerable.Range(1, 6).ToArray();
                random.Shuffle(others);
                return others.Prepend(0).ToArray();
            }
        }

        /// <summary>
        /// "Introduce different lead-in patterns", "if its partialy then make it fully" (2026-12-25): with the same swap for all of them it stayed the same pattern for other fingers.
        /// </summary>
        [TestCase(4)]
        [TestCase(7)]
        public void TestOtherPatternsLeadIn(int keys)
        {
            var random = new Random(5);
            int found = 0, onlySwapped = 0;
            double soon = 0, soonInMap = 0;

            for (int i = 0; i < 200; i++)
            {
                // A stream with no column twice in a row and a chord now and then. The first eight lead up to the rest.
                var map = new List<(int column, double start, double end)>();
                int[] before = Array.Empty<int>();

                for (int n = 0; n < 12; n++)
                {
                    int[] chord = Enumerable.Range(0, keys).Where(c => !before.Contains(c)).OrderBy(_ => random.Next()).Take(random.Next(4) == 0 ? 2 : 1).ToArray();
                    map.AddRange(chord.Select(c => (c, 1000 + 100.0 * n, 1000 + 100.0 * n)));
                    before = chord;
                }

                var lead = map.Where(n => n.start < 1800).ToArray();
                var rest = map.Where(n => n.start >= 1800).ToArray();
                double closest = closestTogether(map);

                int[]? columns = ManiaModRewindRandom.OtherLeadIn(keys, lead.Select(n => (n.column, n.column, n.start, n.end)).ToArray(), rest.Select(n => (n.column, n.column, n.start, n.end)).ToArray(),
                    closest, random);

                if (columns == null)
                    continue;

                found++;

                var now = lead.Select((n, j) => (columns[j], n.start, n.end)).Concat(rest).ToArray();
                Assert.That(closestTogether(now), Is.GreaterThanOrEqualTo(closest - 1), "no jack the map doesn't have");
                Assert.That(now.Distinct().Count(), Is.EqualTo(now.Length), "never two notes in one");

                soon += now.Count(a => now.Any(b => b.Item1 == a.Item1 && b.start > a.start && b.start - a.start < 250));
                soonInMap += map.Count(a => map.Any(b => b.column == a.column && b.start > a.start && b.start - a.start < 250));

                // The same columns for all notes of each one would be the old pattern.
                if (lead.Select((n, j) => (n.column, columns[j])).Distinct().GroupBy(p => p.column).All(g => g.Count() == 1))
                    onlySwapped++;
            }

            TestContext.Out.WriteLine($"{found} of 200 found, {onlySwapped} only swapped, the same finger again soon {100 * soon / soonInMap:N0}% as often");
            Assert.That(found, Is.GreaterThan(190));
            Assert.That(onlySwapped, Is.LessThan(10));
            Assert.That(soon / soonInMap, Is.InRange(0.85, 1.15), "neither easier nor harder");

            static double closestTogether(IEnumerable<(int column, double start, double end)> notes)
                => notes.GroupBy(n => n.column).SelectMany(c => c.OrderBy(n => n.start).Zip(c.OrderBy(n => n.start).Skip(1), (a, b) => b.start - a.end)).DefaultIfEmpty(double.PositiveInfinity).Min();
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
