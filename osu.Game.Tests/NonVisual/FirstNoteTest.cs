// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class FirstNoteTest
    {
        private FirstNote notes = null!;
        private Slider slider = null!;

        /// <summary>
        /// A circle every second, from 1 s to 20 s, with a slider at 8 s.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            slider = new Slider { StartTime = 8000, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(100, 0) }) };
            slider.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());

            notes = new FirstNote(Enumerable.Range(1, 20).Select(i => i == 8 ? (HitObject)slider : new HitCircle { StartTime = i * 1000 }), 5);
        }

        [Test]
        public void TestOnlyTheFirstNoteAfterARewind()
        {
            Assert.That(notes.Missed(10000), Is.False, "nothing has gone back yet");
            notes.Landed(5500);
            Assert.That(notes.Missed(6000), Is.True, "the first note");
            notes.Landed(5500);
            Assert.That(notes.Missed(7000), Is.False, "the second one");
            notes.Landed(2500);
            Assert.That(notes.Missed(7000), Is.False, "played up to from further back");
        }

        [Test]
        public void TestAllOfASliderIsOneNote()
        {
            Assert.That(slider.EndTime, Is.InRange(8300, 8990));

            notes.Missed(12000);
            notes.Landed(7900);
            Assert.That(notes.Missed(slider.EndTime), Is.True);
            Assert.That(notes.StartOf(slider.EndTime), Is.EqualTo(8000));
        }

        /// <summary>
        /// A press that wasn't for any note was most likely meant for the nearest one.
        /// </summary>
        [TestCase(5700, true)]
        [TestCase(6300, true)]
        [TestCase(6700, false)]
        public void TestStrayPress(double time, bool first)
        {
            notes.Missed(10000);
            notes.Landed(5500);
            Assert.That(notes.Missed(time), Is.EqualTo(first));
        }

        /// <summary>
        /// There's nothing further back, so it's the note itself that's being practised.
        /// </summary>
        [Test]
        public void TestTheFirstNoteOfTheMapCounts()
        {
            for (int i = 0; i < 4; i++)
            {
                Assert.That(notes.Missed(1000), Is.False);
                notes.Landed(500);
            }
        }

        [Test]
        public void TestCountsWhenItsOverAndOver()
        {
            notes.Missed(10000);
            notes.Landed(5500);

            for (int i = 0; i < 4; i++)
                Assert.That(notes.Missed(6000), Is.True);

            Assert.That(notes.Missed(6000), Is.False);
            Assert.That(notes.Missed(6000), Is.False, "until it's hit");

            notes.Passed();
            Assert.That(notes.Missed(6000), Is.True);
        }

        [Test]
        public void TestNotInARowAfterAnotherMiss()
        {
            notes.Missed(10000);
            notes.Landed(5500);

            for (int i = 0; i < 4; i++)
                notes.Missed(6000);

            notes.Missed(10000);
            Assert.That(notes.Missed(6000), Is.True);
        }

        [Test]
        public void TestNothingLeftToPlay()
        {
            notes.Landed(30000);
            Assert.That(notes.Missed(20000), Is.False);

            notes = new FirstNote(Enumerable.Empty<HitObject>(), 5);
            notes.Landed(0);
            Assert.That(notes.Missed(100), Is.False);
            Assert.That(notes.StartOf(100), Is.EqualTo(100));
        }
    }
}
