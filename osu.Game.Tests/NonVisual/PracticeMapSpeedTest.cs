// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class PracticeMapSpeedTest
    {
        private const double gap = 200;

        private static readonly PracticePart[] parts =
        {
            new PracticePart("hard", 11000, 12800, 1000, new BeatmapDifficulty()),
            new PracticePart("easy", 51000.3, 52800.3, 5000, new BeatmapDifficulty()),
            new PracticePart("hard", 31000, 32800, 9000, new BeatmapDifficulty()),
        };

        private static List<HitObject> notesFrom(double start, int count) => Enumerable.Range(0, count).Select(i => new HitObject { StartTime = start + i * gap }).ToList();

        private static readonly List<HitObject> objects = parts.SelectMany(p => notesFrom(p.At, 10)).ToList();

        private static PracticeMapSpeed create()
            => new PracticeMapSpeed(objects, 10, parts, map => map == "hard" ? mapPlayedAt(0.4, 1000) : mapPlayedAt(1.2, 1000.3));

        /// <summary>
        /// A map of which the player missed one note in ten at a speed.
        /// </summary>
        private static MeasuredMapSpeed mapPlayedAt(double speed, double start)
        {
            var notes = notesFrom(start, 400);

            return new MeasuredMapSpeed(notes, 10, speed, Enumerable.Range(0, 4).Select(_ =>
            {
                var play = new EarlierPlay();
                play.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Speed, 0, speed));
                play.Events.AddRange(notes.Where((_, i) => i % 15 == 14).Select(o => new EarlierPlay.Event(EarlierPlay.EventType.Miss, o.StartTime, speed)));
                play.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.End, notes[^1].StartTime));
                return play;
            }));
        }

        private static void hitAll(MeasuredMapSpeed speed, int part, int from = 0)
        {
            foreach (var note in notesFrom(parts[part].At, 10).Skip(from))
            {
                speed.MoveTo(note.StartTime, _ => true);
                speed.Hit(note.StartTime);
            }
        }

        [Test]
        public void TestEachPartStartsAtItsMapsSpeed()
        {
            var speed = create();
            double hard = speed.Speed;

            Assert.That(hard, Is.InRange(0.3, 0.42));

            hitAll(speed, 0);
            Assert.That(speed.Speed, Is.InRange(hard * 0.99, hard * 1.12), "still at that map's speed after its last note");

            speed.MoveTo(2801, _ => false);
            Assert.That(speed.Speed, Is.LessThan(0.5), "not everything is over yet");

            speed.MoveTo(2801, _ => true);
            Assert.That(speed.Speed, Is.InRange(0.95, 1.25), "at once, and before the next part starts");

            hitAll(speed, 1);
            speed.MoveTo(6801, _ => true);
            Assert.That(speed.Speed, Is.InRange(hard * 0.95, hard * 1.2));
        }

        /// <summary>
        /// A foundation has to be done perfectly, not fast: nothing else is as easy, so following the player would play it much faster than it is.
        /// </summary>
        [Test]
        public void TestAFoundationIsNoFasterThanItIs()
        {
            PracticeMapSpeed with(bool foundation) => new PracticeMapSpeed(objects, 10, parts.Select(p => p.Map == "easy" ? p with { Foundation = foundation } : p).ToArray(),
                map => map == "hard" ? mapPlayedAt(0.4, 1000) : mapPlayedAt(1.6, 1000.3));

            Assert.That(with(false).SpeedFor(5000), Is.GreaterThan(1.1));
            Assert.That(with(true).SpeedFor(5000), Is.EqualTo(1));
            Assert.That(with(true).SpeedFor(1000), Is.EqualTo(with(false).SpeedFor(1000)));

            var speed = with(true);
            hitAll(speed, 0);
            speed.MoveTo(2801, _ => true);
            Assert.That(speed.Speed, Is.EqualTo(1));
        }

        /// <summary>
        /// What's missed in one part counts for the map it's from, and for no other.
        /// </summary>
        [Test]
        public void TestMissesOnlyCountForTheirOwnMap()
        {
            var untouched = create();
            hitAll(untouched, 0);
            untouched.MoveTo(2801, _ => true);

            var speed = create();

            foreach (int i in new[] { 0, 6 })
            {
                speed.Hit(1000 + i * gap);
                speed.Missed(1000 + (i + 1) * gap);
            }

            speed.Learnt(0.1);
            Assert.That(speed.Speed, Is.EqualTo(0.1).Within(0.01));

            hitAll(speed, 0, 8);
            speed.MoveTo(2801, _ => true);
            Assert.That(speed.Speed, Is.EqualTo(untouched.Speed).Within(0.001));

            hitAll(speed, 1);
            speed.MoveTo(6801, _ => true);
            Assert.That(speed.Speed, Is.InRange(0.2, 0.42), "a bit slower by the misses, but not as slow as one spot was learnt at");
            Assert.That(speed.Misses, Is.EqualTo(2));
        }

        /// <summary>
        /// The end of a long note can be missed once the next part is already up.
        /// </summary>
        [Test]
        public void TestLateMissGoesBackToItsPart()
        {
            var speed = create();
            hitAll(speed, 0);
            speed.MoveTo(2801, _ => true);

            Assert.That(speed.SpeedFor(2800), Is.LessThan(0.5));
            speed.Missed(2800);
            Assert.That(speed.Speed, Is.LessThan(0.5));

            speed.Hit(2800);
            speed.MoveTo(2801, _ => true);
            Assert.That(speed.Speed, Is.GreaterThan(0.95));
        }

        [Test]
        public void TestWhatWasKeptUpIsKnownForEachMap()
        {
            var speed = create();

            for (int part = 0; part < 3; part++)
                hitAll(speed, part);

            Assert.That(speed.KeptUpOn.Select(m => m.map), Is.EqualTo(new[] { "hard", "easy" }));
            Assert.That(speed.KeptUpOn.First().speed, Is.LessThan(0.5));
            Assert.That(speed.KeptUpOn.Last().speed, Is.GreaterThan(0.95));
        }
    }
}
