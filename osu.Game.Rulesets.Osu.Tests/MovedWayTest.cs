// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.UI;
using osuTK;

namespace osu.Game.Rulesets.Osu.Tests
{
    /// <summary>
    /// What the cursor did wrong goes with the pattern when Rewind Random puts it somewhere else: "make the mistake visual indicators still visible as normal but to change position and visuals so
    /// it makes sense with the new orientation of the circles of random rewind", "cause its still the same patern but place elswere" (2026-12-25).
    /// </summary>
    [TestFixture]
    public class MovedWayTest
    {
        private const int first = 3, last = 9;

        private Random random = null!;
        private OsuHitObject[] notes = null!;
        private Vector2[] starts = null!, ends = null!;

        /// <summary>
        /// Whether the last of them is the one that was missed, so all but the way to it and on from it is another pattern. Otherwise it's the first, and all of them are the same one turned another way.
        /// </summary>
        private bool otherLeadIn;

        [SetUp]
        public void SetUp() => otherLeadIn = false;

        /// <summary>
        /// Moves some notes of a map twice, so they aren't where the map has them before it.
        /// </summary>
        /// <returns>Where they went, for a hundred maps. Those with no other way to put their notes are left out.</returns>
        private IEnumerable<(int seed, MovedWay way)> maps()
        {
            int count = 0;

            for (int seed = 0; count < 100; seed++)
            {
                Assert.That(seed, Is.LessThan(500), "too many maps with no other way to put their notes");

                if (move(seed) is not MovedWay way)
                    continue;

                count++;
                yield return (seed, way);
            }
        }

        private MovedWay? move(int seed)
        {
            random = new Random(seed);

            // Sliders are over well before the next note.
            var difficulty = new BeatmapDifficulty { CircleSize = 4, ApproachRate = 9, SliderMultiplier = 4 };
            var beatmap = new Beatmap<OsuHitObject> { Difficulty = difficulty };

            for (int i = 0; i < 14; i++)
            {
                Vector2 at = anywhere();
                double start = 1000 + 300 * i;

                beatmap.HitObjects.Add(random.Next(3) == 0
                    ? new Slider { StartTime = start, Position = at, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, Vector2.Normalize(new Vector2(256.5f, 192.5f) - at) * 60 }) }
                    : new HitCircle { StartTime = start, Position = at });
            }

            foreach (var note in beatmap.HitObjects)
                note.ApplyDefaults(new ControlPointInfo(), difficulty);

            notes = beatmap.HitObjects.ToArray();
            var mod = new OsuModRewindRandom();
            NotesMoved? moved = null;

            for (int i = 0; i < 2; i++)
            {
                starts = notes.Select(n => n.StackedPosition).ToArray();
                ends = notes.Select(n => n.StackedEndPosition).ToArray();
                moved = mod.Move(null!, beatmap, notes[first].StartTime, notes[last].StartTime, notes[otherLeadIn ? last : first].StartTime);
            }

            return moved?.Way;
        }

        private Vector2 anywhere() => new Vector2((float)random.NextDouble() * OsuPlayfield.BASE_SIZE.X, (float)random.NextDouble() * OsuPlayfield.BASE_SIZE.Y);

        private Vector2 off(float furthest) => new Vector2((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f) * furthest * 2;

        /// <summary>
        /// A click next to a circle is as short of it and as far to the side of the way there as it was.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TestClicksStayOnTheSameSide(bool anotherPattern)
        {
            otherLeadIn = anotherPattern;

            foreach (var (seed, way) in maps())
            {
                for (int i = 1; i < notes.Length; i++)
                {
                    HitObject note = notes[i] is Slider slider ? slider.HeadCircle : notes[i];

                    // On top of each other there's no way from one to the other.
                    if (Vector2.Distance(starts[i], ends[i - 1]) < 10)
                        continue;

                    Vector2 now = notes[i].StackedPosition;
                    Assert.That(Vector2.Distance(way.Near(note, starts[i]), now), Is.LessThan(0.1));

                    // Where the one before it ends is where that ends now, also where the way there is another one.
                    if (i <= last + 1 && i >= first)
                        Assert.That(Vector2.Distance(way.Near(note, ends[i - 1]), notes[i - 1].StackedEndPosition), Is.LessThan(0.1));

                    Vector2 clicked = starts[i] + off(60);
                    Vector2 clickedNow = way.Near(note, clicked);

                    // Those that didn't move are where they were.
                    if (i < first || i > last + 1)
                    {
                        Assert.That(Vector2.Distance(clickedNow, clicked), Is.LessThan(0.1));
                        continue;
                    }

                    var (along, side) = seenFrom(starts[i] - ends[i - 1], clicked - starts[i]);
                    var (alongNow, sideNow) = seenFrom(now - notes[i - 1].StackedEndPosition, clickedNow - now);

                    Assert.That(Math.Abs(sideNow), Is.EqualTo(Math.Abs(side)).Within(0.1));

                    // The way to the first one that moved can be longer or shorter, and those of another pattern before the missed one.
                    if (i > (otherLeadIn ? last - 1 : first) || along > 0)
                        Assert.That(alongNow, Is.EqualTo(along).Within(0.1));
                }
            }

            static (float along, float side) seenFrom(Vector2 way, Vector2 at)
            {
                Vector2 direction = Vector2.Normalize(way);
                return (Vector2.Dot(at, direction), Vector2.Dot(at, direction.PerpendicularLeft));
            }
        }

        /// <summary>
        /// Along a slider it stays as far from the ball, on the same side of the slider.
        /// </summary>
        [Test]
        public void TestLeavingASlider()
        {
            foreach (var (seed, way) in maps())
            {
                foreach (var slider in notes.OfType<Slider>())
                {
                    int i = Array.IndexOf(notes, slider);

                    for (double at = 0; at <= 1; at += 0.25)
                    {
                        Vector2 ball = Vector2.Lerp(starts[i], ends[i], (float)at);
                        Assert.That(Vector2.Distance(way.Near(slider, ball), slider.StackedPositionAt(at)), Is.LessThan(0.1));

                        Vector2 cursor = ball + off(100);
                        Assert.That(Vector2.Distance(way.Near(slider, cursor), slider.StackedPositionAt(at)), Is.EqualTo(Vector2.Distance(cursor, ball)).Within(0.1));
                    }
                }
            }
        }

        /// <summary>
        /// The way of the cursor goes through the notes where they are now, without jumping, and ends at the click.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TestTheWayOfTheCursor(bool anotherPattern)
        {
            otherLeadIn = anotherPattern;

            foreach (var (seed, way) in maps())
            {
                // It gets to every note, a little off, and stays there for a moment.
                var stops = notes.SelectMany((n, i) =>
                {
                    Vector2 by = off(20);
                    return new[] { (time: n.StartTime - 30, at: starts[i] + by), (time: n.GetEndTime() + 30, at: ends[i] + by) };
                }).ToArray();

                bool stretched = Vector2.Distance(notes[first - 1].StackedEndPosition, notes[first].StackedPosition) > 1.3 * Vector2.Distance(ends[first - 1], starts[first]);
                Vector2? before = null, beforeNow = null;

                // What's shown starts at the note before the missed one, if another pattern leads there now.
                for (double time = otherLeadIn ? notes[last - 1].StartTime : stops[0].time; time < stops[^1].time; time++)
                {
                    Vector2 at = cursorAt(time);
                    Vector2 now = way.At(time, at);

                    // The way to the first and from the last can be a lot longer than it was, and the others are as fast as they were. Over a note, two that are turned differently come together.
                    if (before is Vector2 b && beforeNow is Vector2 bn && !(stretched && time < notes[first].StartTime + 30))
                        Assert.That(Vector2.Distance(now, bn), Is.LessThan(Vector2.Distance(at, b) * (time < notes[first].StartTime || time > notes[last].StartTime ? 30 : 1.5f) + 4), $"{seed} at {time}");

                    // Where the way to the first that moved became a lot longer, being a little off is stretched as well. Every other way is as long as it was.
                    if (Array.FindIndex(notes, n => n.StartTime == time) is int i and >= 0 && !(i is first - 1 or first && stretched))
                        Assert.That(Vector2.Distance(now, notes[i].StackedPosition), Is.LessThan(40), $"{seed} at {time}");

                    (before, beforeNow) = (at, now);
                }

                // Clicked too early or too late, next to it.
                for (int i = first; i <= last; i++)
                {
                    HitObject note = notes[i] is Slider slider ? slider.HeadCircle : notes[i];
                    double clicked = notes[i].StartTime + random.Next(-140, 140);
                    Vector2 at = starts[i] + off(60);

                    Assert.That(Vector2.Distance(way.At(clicked, at, (note, clicked)), way.Near(note, at)), Is.LessThan(0.1));
                }

                Vector2 cursorAt(double time)
                {
                    int next = Array.FindIndex(stops, s => s.time > time);
                    var (from, to) = (stops[next - 1], stops[next]);
                    return Vector2.Lerp(from.at, to.at, (float)((time - from.time) / (to.time - from.time)));
                }
            }
        }
    }
}
