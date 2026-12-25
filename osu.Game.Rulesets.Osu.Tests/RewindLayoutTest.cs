// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Osu.Utils;
using osuTK;

namespace osu.Game.Rulesets.Osu.Tests
{
    /// <summary>
    /// Rewind Random's layouts are as hard as the map's: "it rewinds but its like random so it shift its positions after every rewind" (2026-12-24).
    /// </summary>
    [TestFixture]
    public class RewindLayoutTest
    {
        private const float radius = 36;

        /// <summary>
        /// Notes one after another at random places, some of them sliders.
        /// </summary>
        private static RewindLayout.Note[] someNotes(Random random, int count, float furthest)
        {
            var notes = new List<RewindLayout.Note>();
            Vector2 at = anywhere();

            for (int i = 0; i < count; i++)
            {
                Vector2 end = at;
                Vector2[] shape = { Vector2.Zero };

                if (random.Next(4) == 0)
                {
                    Vector2 bend = near(at, 60);
                    end = near(bend, 60);
                    shape = new[] { Vector2.Zero, bend - at, end - at };
                }

                notes.Add(new RewindLayout.Note(at, end, shape, 1000 + 300 * i));
                at = near(end, furthest);
            }

            return notes.ToArray();

            Vector2 anywhere() => new Vector2((float)random.NextDouble() * OsuPlayfield.BASE_SIZE.X, (float)random.NextDouble() * OsuPlayfield.BASE_SIZE.Y);

            Vector2 near(Vector2 from, float distance)
            {
                while (true)
                {
                    Vector2 to = anywhere();

                    if (Vector2.Distance(from, to) <= distance)
                        return to;
                }
            }
        }

        private static Vector2 endOf(RewindLayout.Note note, RewindLayout.Place place) => place.Start + place.Turn.Apply(note.End - note.Start);

        [TestCase(40)]
        [TestCase(150)]
        [TestCase(400)]
        public void TestJumpsStayAsLong(float furthest)
        {
            var random = new Random(1);
            int found = 0, tried = 0;
            double moved = 0;

            for (int i = 0; i < 200; i++)
            {
                var all = someNotes(random, 2 + random.Next(12), furthest);
                var notes = all[..^1];
                var next = all[^1];

                tried++;

                if (RewindLayout.Find(notes, notes.Select(n => n.Start).ToArray(), new[] { (next, next.Start) }, OsuPlayfield.BASE_SIZE, radius, 600, random) is not { } places)
                    continue;

                found++;
                Assert.That(places, Has.Length.EqualTo(notes.Length));

                for (int n = 0; n < notes.Length; n++)
                {
                    Vector2 to = n + 1 < notes.Length ? places[n + 1].Start : next.Start;
                    Vector2 toInMap = n + 1 < notes.Length ? notes[n + 1].Start : next.Start;

                    Assert.That((to - endOf(notes[n], places[n])).Length, Is.EqualTo((toInMap - notes[n].End).Length).Within(0.1));

                    foreach (Vector2 point in notes[n].Shape.Select(p => places[n].Start + places[n].Turn.Apply(p)))
                    {
                        Assert.That(point.X, Is.InRange(-0.1f, OsuPlayfield.BASE_SIZE.X + 0.1f));
                        Assert.That(point.Y, Is.InRange(-0.1f, OsuPlayfield.BASE_SIZE.Y + 0.1f));
                    }
                }

                moved += notes.Select((n, j) => Vector2.Distance(n.Start, places[j].Start)).Average();
            }

            TestContext.Out.WriteLine($"{found} of {tried} moved, by {moved / found:N0} on average");
            Assert.That(found, Is.GreaterThan(tried * 0.95));

            // Where they were is where the hand goes by itself.
            Assert.That(moved / found, Is.GreaterThan(furthest / 2));
        }

        /// <summary>
        /// With room for it every turn is as sharp as it was, and a square that's gone round one way still is one.
        /// </summary>
        [Test]
        public void TestPatternsStayPatterns()
        {
            var random = new Random(2);
            Vector2 middle = OsuPlayfield.BASE_SIZE / 2;

            var square = Enumerable.Range(0, 7).Select(i => middle + new Vector2(i % 4 is 1 or 2 ? 60 : -60, i % 4 is 2 or 3 ? 60 : -60))
                                   .Select((at, i) => new RewindLayout.Note(at, at, new[] { Vector2.Zero }, 1000 + 300 * i)).ToArray();

            var seen = new HashSet<(int, int)>();

            for (int i = 0; i < 50; i++)
            {
                var places = RewindLayout.Find(square[..^1], square[..^1].Select(n => n.Start).ToArray(), new[] { (square[^1], square[^1].Start) }, OsuPlayfield.BASE_SIZE, radius, 600, random);
                Assert.That(places, Is.Not.Null);

                var at = places!.Select(p => p.Start).Append(square[^1].Start).ToArray();

                // Round the square twice is over the same four places.
                for (int n = 4; n < at.Length; n++)
                    Assert.That(Vector2.Distance(at[n], at[n - 4]), Is.LessThan(0.5));

                seen.Add(((int)at[^2].X / 20, (int)at[^2].Y / 20));
            }

            Assert.That(seen, Has.Count.GreaterThan(6), "not the same few places");
        }

        [Test]
        public void TestNothingIsPutOverAnother()
        {
            var random = new Random(3);
            int over = 0, pairs = 0;

            for (int i = 0; i < 100; i++)
            {
                // A star: no two of five at the same place.
                Vector2[] star = Enumerable.Range(0, 6).Select(n => OsuPlayfield.BASE_SIZE / 2 + 130 * new Vector2(MathF.Cos(n * 0.8f * MathF.PI), MathF.Sin(n * 0.8f * MathF.PI))).ToArray();
                var notes = star.Select((at, n) => new RewindLayout.Note(at, at, new[] { Vector2.Zero }, 1000 + 250 * n)).ToArray();
                var places = RewindLayout.Find(notes[..5], star[..5], new[] { (notes[5], star[5]) }, OsuPlayfield.BASE_SIZE, radius, 800, random)!;

                for (int a = 0; a < 5; a++)
                {
                    for (int b = a + 1; b < Math.Min(5, a + 4); b++)
                    {
                        pairs++;

                        if (Vector2.Distance(places[a].Start, places[b].Start) < radius)
                            over++;
                    }
                }
            }

            Assert.That(over, Is.LessThan(pairs * 0.02));
        }

        /// <summary>
        /// "Change the preceding pattern", "introduce different lead-in patterns", "if its partialy then make it fully" (2026-12-25): another pattern every time before the missed note, as fast all in
        /// all, and the same jump to it.
        /// </summary>
        [TestCase(40)]
        [TestCase(150)]
        [TestCase(400)]
        public void TestOtherPatternsLeadIn(float furthest)
        {
            var random = new Random(3);
            int found = 0, tried = 0, turnsAlike = 0, turnsAll = 0, moreRoom = 0;
            double effort = 0, effortInMap = 0;

            for (int i = 0; i < 200; i++)
            {
                var all = someNotes(random, 20, furthest);
                int count = 3 + random.Next(6);
                var before = all[..^(count + 1)];
                var notes = all[^(count + 1)..^1];
                var next = all[^1];
                int last = notes.Length - 2;

                tried++;

                var pattern = RewindLayout.OtherLeadIn(notes, last, before, radius, random);

                Assert.That(pattern[last..], Is.EqualTo(notes[last..]), "what was missed stays the same move");

                if (RewindLayout.Find(pattern, notes.Select(n => n.Start).ToArray(), new[] { (next, next.Start) }, OsuPlayfield.BASE_SIZE, radius, 600, random) is not { } places)
                    continue;

                found++;

                Vector2[] ends = notes.Select((n, j) => endOf(n, places[j])).ToArray();

                // The jump to the missed one, and on from it.
                Assert.That((places[^1].Start - ends[^2]).Length, Is.EqualTo((notes[^1].Start - notes[^2].End).Length).Within(0.1));
                Assert.That((next.Start - ends[^1]).Length, Is.EqualTo((next.Start - notes[^1].End).Length).Within(0.1));

                float longest = all.Zip(all.Skip(1)).Max(p => (p.Second.Start - p.First.End).Length);

                for (int n = 1; n <= last; n++)
                {
                    float length = (places[n].Start - ends[n - 1]).Length, inMap = (notes[n].Start - notes[n - 1].End).Length;
                    Assert.That(length, Is.LessThan(longest + 0.1));

                    effort += length;
                    effortInMap += inMap;

                    if (n < 2)
                        continue;

                    turnsAll++;

                    if (Math.Abs(turnAt(places[n - 1].Start - ends[n - 2], places[n].Start - ends[n - 1]) - turnAt(notes[n - 1].Start - notes[n - 2].End, notes[n].Start - notes[n - 1].End)) < 0.2 && Math.Abs(length - inMap) < 5)
                        turnsAlike++;
                }

                foreach (Vector2 point in notes.SelectMany((n, j) => n.Shape.Select(p => places[j].Start + places[j].Turn.Apply(p))))
                {
                    if (point.X < -0.1f || point.Y < -0.1f || point.X > OsuPlayfield.BASE_SIZE.X + 0.1f || point.Y > OsuPlayfield.BASE_SIZE.Y + 0.1f)
                        moreRoom++;
                }
            }

            TestContext.Out.WriteLine($"{found} of {tried} found, {100 * effort / effortInMap:N0}% as far to move, {100.0 * turnsAlike / turnsAll:N0}% of the turns and jumps as they were");
            Assert.That(found, Is.GreaterThan(tried * 0.8));
            Assert.That(moreRoom, Is.Zero);
            Assert.That(effort / effortInMap, Is.InRange(0.9, 1.1), "neither easier nor harder");
            Assert.That(turnsAlike, Is.LessThan(turnsAll * 0.15), "really another pattern");

            static double turnAt(Vector2 into, Vector2 from) => into.Length < 1 || from.Length < 1 ? 0
                : Math.Acos(Math.Clamp(Vector2.Dot(into, from) / into.Length / from.Length, -1, 1));
        }

        [Test]
        public void TestTurns()
        {
            var random = new Random(4);

            for (int i = 0; i < 100; i++)
            {
                var turn = new RewindLayout.Turn((float)random.NextDouble() * 10 - 5, random.Next(2) == 0);
                var v = new Vector2((float)random.NextDouble() * 100, (float)random.NextDouble() * 100);
                float direction = (float)random.NextDouble() * 6;
                Vector2 along = new Vector2(MathF.Cos(direction), MathF.Sin(direction));

                Assert.That((turn.Undo(turn.Apply(v)) - v).Length, Is.LessThan(0.01));

                // As far along the mirror as before, and as far from it on the other side.
                Vector2 one = turn.Apply(v), other = turn.MirroredAlong(direction).Apply(v);
                Assert.That(Vector2.Dot(one, along), Is.EqualTo(Vector2.Dot(other, along)).Within(0.01));
                Assert.That(Vector2.Dot(one, along.PerpendicularLeft), Is.EqualTo(-Vector2.Dot(other, along.PerpendicularLeft)).Within(0.01));
            }
        }
    }
}
