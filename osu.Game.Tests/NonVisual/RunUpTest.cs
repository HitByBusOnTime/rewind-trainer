// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps.Timing;
using osu.Game.Configuration;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Scoring;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class RunUpTest
    {
        private static HitObject[] circles(params double[] times) => times.Select(t => (HitObject)new HitCircle { StartTime = t }).ToArray();

        private static double[] every(double gap, int count = 30) => Enumerable.Range(0, count).Select(i => 1000 + i * gap).ToArray();

        private static double land(IReadOnlyList<HitObject> objects, double missed, double speed = 1, int notes = 4, double[]? earlier = null)
            => RunUp.GetRewindTarget(objects, missed, notes, 1250, speed, earlier);

        private static int notesBefore(IReadOnlyList<HitObject> objects, double landing, double missed)
            => objects.Where(o => o.StartTime >= landing && o.StartTime < missed).Select(o => o.StartTime).Distinct().Count();

        /// <summary>
        /// The same number of notes at any spacing, so how long it takes follows the music. Unless they're so far apart that it takes long.
        /// </summary>
        [TestCase(80, 4)]
        [TestCase(120, 4)]
        [TestCase(300, 4)]
        [TestCase(600, 2)]
        [TestCase(1200, 1)]
        [TestCase(3000, 1)]
        public void TestFollowsTheNotes(double gap, int expected)
        {
            var objects = circles(every(gap));
            double missed = objects[15].StartTime;
            double landing = land(objects, missed);

            Assert.That(notesBefore(objects, landing, missed), Is.EqualTo(expected));
            Assert.That(objects.First(o => o.StartTime >= landing).StartTime - landing, Is.InRange(40, 500), "time to get to the first note");
        }

        /// <summary>
        /// "make so rewinds cant go before a spinner" (2026-12-24): not with any of the rewind mods, however many notes they go back.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestNeverBackPastASpinner(bool overload)
        {
            ModRewind mod = overload ? new OsuModRewindOverloadOnMiss() : new OsuModRewindOnMiss();
            var before = circles(every(200, 10));
            var spinner = new Spinner { StartTime = 3000, EndTime = 5000 };
            var after = circles(every(200, 10).Select(t => t + 4200).ToArray());
            var objects = before.Append(spinner).Concat(after).ToArray();

            for (int missed = 0; missed < after.Length; missed++)
            {
                double landing = mod.FindLanding(objects, after[missed].StartTime, 1);
                Assert.That(landing, Is.InRange(spinner.EndTime, after[missed].StartTime), $"note {missed + 1} after it");

                if (missed >= 2)
                    Assert.That(notesBefore(objects, landing, after[missed].StartTime), Is.GreaterThanOrEqualTo(2), "still a run-up");
            }

            foreach (double during in new[] { 3000.0, 4000.0 })
                Assert.That(mod.FindLanding(objects, during, 1), Is.InRange(before[^1].StartTime + 1, 3000), "a missed spinner is played again, and nothing before it");

            Assert.That(mod.FindLanding(objects, before[^1].StartTime, 1), Is.LessThan(before[^2].StartTime), "one that comes later doesn't matter");

            // The next note right when it ends, with no room to land in between.
            var tight = new HitObject[] { before[0], spinner, new HitCircle { StartTime = 5000 }, new HitCircle { StartTime = 5150 } };
            Assert.That(mod.FindLanding(tight, 5000, 1), Is.EqualTo(5000));
            Assert.That(mod.FindLanding(tight, 5150, 1), Is.EqualTo(5000));

            // Notes while it's spun can't be played without it.
            var together = new HitObject[] { before[0], spinner, new HitCircle { StartTime = 4500 } };
            Assert.That(mod.FindLanding(together, 4500, 1), Is.InRange(before[0].StartTime + 1, 3000));
        }

        /// <summary>
        /// "and make the rewind not rewind before a skip section" (2026-12-24): what's before a break is another section, and going back there meant sitting through the break again.
        /// </summary>
        [Test]
        public void TestNeverBeforeABreak([Values(1, 2, 4)] int pastBreak)
        {
            var mod = new OsuModRewindOnMiss();
            var before = circles(every(200, 10).ToArray());
            double breakEnd = before[^1].StartTime + 10000;
            var after = circles(every(200, 10).Select(t => t + breakEnd).ToArray());
            var objects = before.Concat(after).ToArray();
            var breaks = new[] { new BreakPeriod(before[^1].StartTime + 200, breakEnd) };

            double land(HitObject missed) => mod.FindLanding(ModRewind.SinceLastBreak(objects, breaks, missed.StartTime), missed.StartTime, 1);

            Assert.That(land(after[pastBreak - 1]), Is.InRange(breaks[0].StartTime, after[0].StartTime));
            Assert.That(land(before[^1]), Is.EqualTo(mod.FindLanding(objects, before[^1].StartTime, 1)), "one that comes later doesn't matter");

            Assert.That(ModRewind.NoBreakBetween(breaks, before[^1].StartTime, after[0].StartTime), Is.False);
            Assert.That(ModRewind.NoBreakBetween(breaks, after[0].StartTime, before[^1].StartTime), Is.False);
            Assert.That(ModRewind.NoBreakBetween(breaks, after[0].StartTime, after[5].StartTime), Is.True);
        }

        [Test]
        public void TestStartsWhereThePatternDoes()
        {
            // Six notes, a longer gap, then eight more.
            var objects = circles(every(150, 6).Concat(every(150, 8).Select(t => t + 1200)).ToArray());

            Assert.That(notesBefore(objects, land(objects, objects[12].StartTime), objects[12].StartTime), Is.EqualTo(6), "the first of the pattern is two notes further back");
            Assert.That(notesBefore(objects, land(objects, objects[9].StartTime), objects[9].StartTime), Is.EqualTo(4), "doesn't leave out notes for the one a note later");
        }

        [Test]
        public void TestFasterMusicLeavesRoomForMore()
        {
            var objects = circles(every(600));
            double missed = objects[15].StartTime;

            Assert.That(notesBefore(objects, land(objects, missed, 0.5), missed), Is.EqualTo(1));
            Assert.That(notesBefore(objects, land(objects, missed, 2), missed), Is.EqualTo(4));
        }

        [Test]
        public void TestNeverStartsInsideALongNote()
        {
            var objects = new List<HitObject> { new Note { StartTime = 1000 }, new HoldNote { StartTime = 2000, Duration = 5000 } };
            objects.AddRange(Enumerable.Range(0, 20).Select(i => new Note { StartTime = 2200 + i * 200, Column = 1 }));

            Assert.That(land(objects, 5000), Is.InRange(1000, 1950));
        }

        [Test]
        public void TestStartOfTheMap()
        {
            var objects = circles(every(300));

            Assert.That(land(objects, 1000), Is.InRange(500, 900));
            Assert.That(land(objects, 1600), Is.InRange(500, 900));
        }

        [Test]
        public void TestAChordIsOneNote()
        {
            var objects = every(250).SelectMany(t => Enumerable.Range(0, 4).Select(c => (HitObject)new Note { StartTime = t, Column = c })).ToArray();
            double missed = objects[60].StartTime;

            Assert.That(notesBefore(objects, land(objects, missed), missed), Is.EqualTo(4));
        }

        [Test]
        public void TestNeverBackPastAnEarlierLanding()
        {
            var objects = circles(every(300));
            double missed = objects[15].StartTime;
            double landing = land(objects, missed);

            Assert.That(land(objects, missed, earlier: new[] { landing - 2000 }), Is.EqualTo(landing));
            Assert.That(land(objects, missed, earlier: new[] { missed - 400 }), Is.EqualTo(landing), "that one is too close to the note");
        }

        [Test]
        public void TestMissedTickStartsTheWholeObjectAgain()
        {
            var objects = circles(every(300, 8)).Append(new HoldNote { StartTime = 4000, Duration = 5000 }).ToArray();

            Assert.That(land(objects, 7000), Is.EqualTo(land(objects, 4000)).And.LessThan(4000));
        }

        [Test]
        public void TestNotWhileTheNoteBeforeCanStillBeHit()
        {
            var objects = circles(every(800));

            foreach (var circle in objects)
            {
                circle.HitWindows = new DefaultHitWindows();
                circle.HitWindows.SetDifficulty(5);
            }

            double landing = land(objects, objects[10].StartTime, notes: 1);
            double before = objects.Last(o => o.StartTime < landing).StartTime;

            Assert.That(landing, Is.GreaterThan(before + objects[0].HitWindows.WindowFor(HitResult.Meh)));
        }

        /// <summary>
        /// Every rewind mod goes back in notes. Only Overload chooses how many by itself.
        /// </summary>
        [Test]
        public void TestSettingsOfAllRewindMods()
        {
            static string[] settings(Mod mod) => mod.GetOrderedSettingsSourceProperties().Select(s => s.Item2.Name).ToArray();

            var objects = circles(every(100));

            foreach (var mod in new ModRewind[] { new OsuModRewindOnMiss(), new OsuModRewindOnNotSS(), new ManiaModRewindOnMiss(), new OsuModRewindOverloadOnMiss(), new ManiaModRewindOverloadOnNotSS() })
            {
                bool overload = mod.RunUps != null;

                Assert.That(overload, Is.EqualTo(mod.Acronym is "RO" or "OS"));
                Assert.That(settings(mod), Is.Unique);
                Assert.That(settings(mod), Is.SupersetOf(new[] { nameof(ModRewind.AnimationSeconds), nameof(ModRewind.HoldSeconds) }));
                Assert.That(settings(mod), overload ? Has.None.EqualTo(nameof(ModRewind.RunUpNotes)) : Has.Some.EqualTo(nameof(ModRewind.RunUpNotes)));
                Assert.That(mod.FindLanding(objects, 3000, 1), Is.EqualTo(land(objects, 3000)));
            }
        }

        /// <summary>
        /// Going back over a rest, or a long note that was already held, only makes the player wait.
        /// </summary>
        [TestCase(2)]
        [TestCase(8)]
        public void TestOverloadStaysAfterARest(int notes)
        {
            var objects = circles(Enumerable.Range(0, 10).Select(i => 1000d + i * 300).Concat(new[] { 7000d, 7300, 7600 }).ToArray());

            try
            {
                RunUpChoice.AlwaysInTests = notes;

                Assert.That(new OsuModRewindOverloadOnMiss().FindLanding(objects, 7600, 1), Is.InRange(6500, 7000));
                // There's nothing else to play before this one.
                Assert.That(new OsuModRewindOverloadOnMiss().FindLanding(objects, 7000, 1), Is.InRange(3300, 3700));
            }
            finally
            {
                RunUpChoice.AlwaysInTests = 4;
            }
        }

        /// <summary>
        /// Overload has no limit in seconds, and a pattern that starts a bit earlier doesn't make it go further. It does what was chosen.
        /// </summary>
        [Test]
        public void TestOverloadGoesBackAsManyNotesAsChosen()
        {
            // Slow notes in pairs.
            var objects = circles(Enumerable.Range(0, 20).Select(i => 1000d + i / 2 * 1500 + i % 2 * 500).ToArray());
            double missed = objects[15].StartTime;

            foreach (int notes in RunUpChoice.OPTIONS)
            {
                try
                {
                    RunUpChoice.AlwaysInTests = notes;

                    double landing = new OsuModRewindOverloadOnMiss().FindLanding(objects, missed, 1);
                    Assert.That(objects.Count(o => o.StartTime >= landing && o.StartTime < missed), Is.EqualTo(notes));
                }
                finally
                {
                    RunUpChoice.AlwaysInTests = 4;
                }
            }

            Assert.That(new OsuModRewindOnMiss().FindLanding(objects, missed, 1), Is.GreaterThan(missed - 2000), "the normal rewind stays as it was");
        }

        /// <summary>
        /// The music starts whole beats before the first note, with about the same time to find it whatever the speed is.
        /// </summary>
        [TestCase(100, 1, 300)]
        [TestCase(110, 1, 330)]
        [TestCase(215, 1, 430)]
        [TestCase(215, 0.5, 215)]
        [TestCase(400, 1, 400)]
        [TestCase(900, 1, 600)]
        public void TestCountsInWithTheMusic(double gap, double speed, double expected)
        {
            var objects = Enumerable.Range(0, 20).Select(i => new HitObject { StartTime = 1000 + i * gap }).ToList();

            Assert.That(RunUp.CountIn(objects, objects[5].StartTime, speed), Is.EqualTo(expected).Within(0.01));
            Assert.That(RunUp.CountIn(objects, objects[^1].StartTime, speed), Is.EqualTo(300 * speed).Within(0.01), "nothing after it");

            foreach (var circle in new[] { 450d, 600, 1200 })
            {
                var circles = Enumerable.Range(0, 20).Select(i => new ApproachingObject { StartTime = 1000 + i * gap, TimePreempt = circle }).ToList();
                double wholeApproach = Math.Min(circle, 1500 * speed);

                Assert.That(RunUp.CountIn(circles, circles[5].StartTime, speed), Is.InRange(wholeApproach - 0.01, wholeApproach + 300 * speed + 0.01), "all of its approach");
            }
        }

        private class ApproachingObject : HitObject, IHasTimePreempt
        {
            public double TimePreempt { get; set; }
        }

        /// <summary>
        /// A long note which was held already doesn't have to be held again for what comes after it. But while it's held, pressing something else is what there is to practise.
        /// </summary>
        [Test]
        public void TestLandsInsideALongNoteThatStaysDone()
        {
            var held = new Hold { StartTime = 1000, EndTime = 4000 };
            var objects = new[] { 500d, 3000, 3300, 3600, 3900, 4200, 4500 }.Select(t => new HitObject { StartTime = t }).Append(held).ToList();

            double landing(double missed, bool done) => RunUp.GetRewindTarget(objects, missed, 4, 1250, 1, null, o => done && o == held);

            Assert.That(landing(4500, false), Is.LessThan(1000));
            Assert.That(landing(4500, true), Is.InRange(2900, 3600));
            Assert.That(landing(3600, true), Is.LessThan(1000));
        }

        private class Hold : HitObject, osu.Game.Rulesets.Objects.Types.IHasDuration
        {
            public double EndTime { get; set; }

            public double Duration
            {
                get => EndTime - StartTime;
                set => EndTime = StartTime + value;
            }
        }
    }
}
