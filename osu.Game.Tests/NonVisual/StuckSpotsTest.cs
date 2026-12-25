// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Beatmaps.Timing;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Slowing down the spots a play gets stuck at: when it starts, how it speeds up again, and when the map goes on.
    /// </summary>
    [TestFixture]
    [DefaultFloatingPointTolerance(0.0051)]
    public class StuckSpotsTest
    {
        /// <summary>
        /// A circle every second, from 1 s to 20 s.
        /// </summary>
        private static List<HitObject> circles() => Enumerable.Range(1, 20).Select(i => (HitObject)new HitCircle { StartTime = i * 1000 }).ToList();

        private static StuckSpots create(int rewinds = 3, double slow = 0.75, int clean = 2, List<HitObject>? objects = null, params BreakPeriod[] breaks)
            => new StuckSpots(objects ?? circles(), breaks, (missed, _) => missed - 500, rewinds, slow, clean);

        private static StuckSpots stuckAt(double time, int rewinds = 3, double slow = 0.75, int clean = 2)
        {
            var spots = create(rewinds, slow, clean);

            for (int i = 0; i < rewinds; i++)
                spots.Missed(time);

            Assert.That(spots.Repeating);
            return spots;
        }

        /// <summary>
        /// In a map made of parts of others, a pass ends with the music of its part, before the next song starts. But never before the last note can be hit.
        /// </summary>
        [TestCase(double.PositiveInfinity, 5500)]
        [TestCase(5900, 5500)]
        [TestCase(5300, 5300)]
        [TestCase(5100, 5250)]
        public void TestAPassEndsWithTheMusic(double musicEnd, double end)
        {
            var spots = create();
            spots.MusicEnd = _ => musicEnd;

            for (int i = 0; i < 3; i++)
                spots.Missed(5000);

            Assert.That(spots.Repeating);
            Assert.That(spots.Spot.end, Is.EqualTo(end));
            Assert.That(spots.Played(end - 1), Is.Null);
            Assert.That(spots.Played(end), Is.EqualTo(4500));
        }

        /// <summary>
        /// "sometimes at the very end when its green on a repeted rewind section i do a mistake and it dosent count" (2026-12-25). In that play it ended at 17,081 with a note at 17,103: a press for
        /// that one counted or not by a few milliseconds.
        /// </summary>
        [TestCase(new double[] { 16407, 16581, 16755, 16929, 17103, 17277 }, 16581, 17016, Description = "half way between two notes")]
        [TestCase(new double[] { 4900, 5000, 5100, 5200, 5490, 5590, 5690 }, 5000, 5345, Description = "where a pattern ends on the way there")]
        [TestCase(new double[] { 4900, 5000, 5300, 5400, 5500, 5600, 5700 }, 5000, 5450, Description = "but not right after what was missed")]
        [TestCase(new double[] { 4900, 5000, 5300, 6400, 6500 }, 5000, 5500, Description = "no longer than before")]
        [TestCase(new double[] { 4900, 5000, 5000, 5250, 5250, 5503, 5503 }, 5000, 5376.5, Description = "with chords")]
        [TestCase(new double[] { 4500, 5000, 5500, 6000 }, 5000, 5250, Description = "nor at one that's just as far away as it lasts")]
        public void TestAPassDoesntEndAtANote(double[] times, double missed, double end)
        {
            var spots = create(objects: times.Select(t => (HitObject)new HitCircle { StartTime = t }).ToList());

            for (int i = 0; i < 3; i++)
                spots.Missed(missed);

            Assert.That(spots.Repeating);
            Assert.That(spots.Spot.end, Is.EqualTo(Math.Min(end, missed + 500)));
        }

        [Test]
        public void TestFewMissesRewindAsUsual()
        {
            var spots = create();

            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Repeating, Is.False);
            Assert.That(spots.Speed, Is.EqualTo(1));
            Assert.That(spots.Played(20000), Is.Null, "nothing to repeat");
        }

        /// <summary>
        /// What went wrong is what there is to practise, not holding a long note for seconds after it.
        /// </summary>
        /// <param name="missed">How long after the start of the long note what was missed is.</param>
        /// <param name="judged">How long after its start that was noticed.</param>
        [TestCase(0, 150)] // Its start.
        [TestCase(0, 1500)] // Let go of on the way.
        [TestCase(1200, 1300)] // Another note meanwhile.
        [TestCase(-1, -1)] // Let go of at the wrong time.
        public void TestDoesntWaitForTheEndOfALongNote(double missed, double judged)
        {
            var longNote = new Slider { StartTime = 3000, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(100, 0) }), SliderVelocityMultiplier = 1 };
            longNote.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());
            longNote.RepeatCount = (int)Math.Ceiling(3000 / longNote.SpanDuration) - 1;

            missed = missed < 0 ? longNote.EndTime : longNote.StartTime + missed;
            judged = judged < 0 ? longNote.EndTime : longNote.StartTime + judged;

            var objects = circles().Where(o => o.StartTime < 3000 || o.StartTime > 8000).Append(longNote).ToList();

            // On its own there's nothing to practise.
            var alone = create(objects: objects);
            alone.IsOnlyHeld = o => o == longNote;

            for (int i = 0; i < 20; i++)
                Assert.That(alone.Missed(missed, judgedAt: judged), Is.Null);

            Assert.That(alone.Repeating, Is.False);

            objects.Add(new HitCircle { StartTime = 2800 });

            foreach (bool held in new[] { true, false })
            {
                var spots = create(objects: objects);
                spots.IsOnlyHeld = o => held && o == longNote;

                for (int i = 0; i < 3; i++)
                    spots.Missed(missed, judgedAt: judged);

                Assert.That(spots.Repeating);
                Assert.That(spots.Spot.start, Is.LessThan(longNote.StartTime));
                Assert.That(spots.Spot.end, held ? Is.InRange(judged + 200, judged + 800) : Is.GreaterThan(longNote.EndTime));
            }
        }

        /// <summary>
        /// A spot missed at a pattern the player misses at any speed is played again at full speed, as slowing down wouldn't help. Any other spot gets slower.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestAtAnySpeedStaysAtFullSpeed(bool atAnySpeed)
        {
            var spots = create();
            spots.IsMissedAtAnySpeed = t => atAnySpeed && t == 5000;

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, 1, 1);

            var speeds = new List<double> { spots.Speed };

            for (int i = 0; i < 5; i++)
            {
                spots.Missed(5000, spots.Speed, 1);
                speeds.Add(spots.Speed);
            }

            if (atAnySpeed)
                Assert.That(speeds, Is.All.EqualTo(1));
            else
                Assert.That(speeds[^1], Is.LessThan(0.95));
        }

        /// <summary>
        /// For someone who keeps up 140%, a spot goes slower than that and back up to it, just as it does with 100% for others.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestWorksTheSameFromAFasterFullSpeed(bool measureSpeed)
        {
            List<double> repeat(double own)
            {
                var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, measureSpeed);
                var speeds = new List<double>();

                for (int i = 0; i < 3; i++)
                    spots.Missed(5000, own, own);

                for (int i = 0; i < 20 && spots.Repeating; i++)
                {
                    speeds.Add(spots.Speed);
                    spots.Played(5800);
                }

                Assert.That(spots.Repeating, Is.False);
                Assert.That(spots.FullSpeed, Is.EqualTo(own));
                return speeds;
            }

            var normal = repeat(1);
            var fast = repeat(1.4);

            Assert.That(normal[0], Is.LessThan(0.95));
            Assert.That(normal.TakeLast(2), Is.All.EqualTo(1));
            Assert.That(fast.TakeLast(2), Is.All.EqualTo(1.4));
            Assert.That(fast, Is.EqualTo(normal.Select(s => s * 1.4)).Within(0.0051));
        }

        /// <summary>
        /// Someone who can play the spot clean at up to 80% of full speed, and not faster, isn't kept there for long.
        /// </summary>
        [TestCase(1.2)]
        [TestCase(0.9)]
        public void TestGoesOnWithWhatThePlayerCanDo(double own)
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, true);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, own, own);

            double fastest = 0;
            int passes = 0;

            for (; passes < 100 && spots.Repeating; passes++)
            {
                if (spots.Speed <= own * 0.8)
                {
                    fastest = Math.Max(fastest, spots.Speed);
                    spots.Played(5800);
                }
                else
                    spots.Missed(5000);
            }

            Assert.That(spots.Repeating, Is.False);
            Assert.That(passes, Is.InRange(15, 25));
            Assert.That(spots.FullSpeed, Is.InRange(own * 0.65, own * 0.8 + 0.001), "two clean passes at what they could do");
            Assert.That(fastest, Is.GreaterThan(own * 0.65));
        }

        /// <summary>
        /// Small steps after a miss, bigger ones for every clean pass in a row.
        /// </summary>
        [Test]
        public void TestStepsGrowWithCleanPasses()
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, true);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, 1.2, 1.2);

            for (int i = 0; i < 4; i++)
                spots.Missed(5000);

            var speeds = new List<double> { spots.Speed };

            while (spots.Speed < spots.FullSpeed)
            {
                spots.Played(5800);
                speeds.Add(spots.Speed);
            }

            Assert.That(speeds[1] - speeds[0], Is.InRange(0.04, 0.12));
            Assert.That(speeds[2] - speeds[1], Is.GreaterThan(speeds[1] - speeds[0]));
            Assert.That(speeds, Has.Count.LessThanOrEqualTo(6));
        }

        /// <summary>
        /// Always slower while it's missed, but never all the way to a standstill.
        /// </summary>
        [Test]
        public void TestManyMissesInARowDontStopTheMusic()
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, true);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, 1.2, 1.2);

            double last = spots.Speed;

            for (int i = 0; i < 8; i++)
            {
                spots.Missed(5000);
                Assert.That(spots.Speed, Is.InRange(last * 0.5, last - 0.001));
                last = spots.Speed;
            }
        }

        /// <summary>
        /// Slowing down makes no difference at a spot with only a few notes, so it's soon back.
        /// </summary>
        [Test]
        public void TestShortSpotIsSoonBackAtFullSpeed()
        {
            Assert.That(shareOfTheWayBack(300), Is.EqualTo(shareOfTheWayBack(300, 0)).Within(0.02), "a long one goes in small steps");
            Assert.That(shareOfTheWayBack(1000), Is.GreaterThan(0.95), "nothing but the run-up");
            Assert.That(shareOfTheWayBack(600), Is.InRange(shareOfTheWayBack(300) + 0.1, shareOfTheWayBack(1000)));

            static double shareOfTheWayBack(double interval, int runUp = 2)
            {
                var objects = Enumerable.Range(0, 60).Select(i => (HitObject)new HitCircle { StartTime = i * interval }).ToList();
                double missed = objects.First(o => o.StartTime >= 4000).StartTime;
                var spots = new StuckSpots(objects, Array.Empty<BreakPeriod>(), (time, _) => time - 1600, 3, 0.75, 2, true) { RunUpNotes = runUp };

                for (int i = 0; i < 9; i++)
                    spots.Missed(missed, ownSpeed: 1);

                double slow = spots.Speed;
                Assert.That(slow, Is.LessThan(spots.FullSpeed - 0.1));
                spots.Played(spots.Spot.end);

                return (spots.Speed - slow) / (spots.FullSpeed - slow);
            }
        }

        private static StuckSpots forLater()
            => new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, true) { IsForLater = (_, _) => true };

        private static void getStuck(StuckSpots spots, double time)
        {
            for (int i = 0; i < 3; i++)
                spots.Missed(time, 1.2, 1.2);
        }

        /// <summary>
        /// Left at the first clean pass after enough of them, whatever the speed, and gone on with after the map for about as many as it takes in one go.
        /// </summary>
        [Test]
        public void TestLeftEarlyThenComeBackTo()
        {
            var spots = forLater();
            getStuck(spots, 5000);
            Assert.That(spots.Repeating);
            Assert.That(spots.ForLater, Is.True);

            for (int i = 0; i < 9; i++)
                Assert.That(spots.Missed(5000), Is.Not.Null);

            double speed = spots.Speed;
            Assert.That(speed, Is.LessThan(1));
            Assert.That(spots.Played(5800), Is.Null, "left at the first clean pass");
            Assert.That(spots.Repeating, Is.False);
            Assert.That(spots.WasLearnt, Is.False);
            Assert.That(spots.LeftForLater, Is.EqualTo(1));

            Assert.That(spots.ComeBack(), Is.EqualTo(spots.Spot.start));
            Assert.That(spots.Repeating);
            Assert.That(spots.ComingBack);
            Assert.That(spots.LeftForLater, Is.Zero);
            Assert.That(spots.Speed, Is.EqualTo(speed).Within(0.2), "goes on from what was measured");

            int passes = 10;

            for (; spots.Repeating; passes++)
            {
                if (passes % 2 == 0)
                    spots.Missed(5000);
                else
                    spots.Played(5800);
            }

            Assert.That(passes, Is.InRange(15, 17));
            Assert.That(spots.WasLearnt, Is.False);
            Assert.That(spots.ComeBack(), Is.Null);
        }

        [Test]
        public void TestNotLeftIfLearntBefore()
        {
            var spots = forLater();
            getStuck(spots, 5000);

            int passes = 0;
            for (; spots.Repeating; passes++)
                spots.Played(5800);

            Assert.That(passes, Is.LessThanOrEqualTo(8));
            Assert.That(spots.WasLearnt);
            Assert.That(spots.LeftForLater, Is.Zero);
            Assert.That(spots.ComeBack(), Is.Null);
        }

        /// <summary>
        /// Only ever back in time, and a spot that was got stuck at again isn't come back to twice.
        /// </summary>
        [Test]
        public void TestComesBackToTheLatestFirst()
        {
            var spots = forLater();

            foreach (double time in new[] { 5000, 12000, 5000 })
            {
                getStuck(spots, time);
                for (int i = 0; i < 9; i++)
                    spots.Missed(time);
                spots.Played(time + 800);
            }

            Assert.That(spots.LeftForLater, Is.EqualTo(2));
            double? first = spots.ComeBack();
            Assert.That(first, Is.InRange(11000, 12000));

            while (spots.Repeating)
                spots.Played(12800);

            Assert.That(spots.ComeBack(), Is.InRange(4000, 5000));
        }

        /// <summary>
        /// Without a speed of their own the map always plays at normal speed, and there the spots have to be learnt at that.
        /// </summary>
        [Test]
        public void TestNeverLeftWithoutAnOwnSpeed()
        {
            var spots = forLater();

            for (int i = 0; i < 3; i++)
                spots.Missed(5000);

            Assert.That(spots.ForLater, Is.Null);

            for (int i = 0; i < 9; i++)
                spots.Missed(5000);

            Assert.That(spots.Played(5800), Is.Not.Null);
        }

        [Test]
        public void TestUnfinishedPlaceIsRepeatedAtTheFirstMiss()
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 5, 0.75, 2, true) { IsUnfinishedPlace = time => time == 5000, IsHardPlace = _ => true };

            spots.Missed(3000, 1.2, 1.2);
            Assert.That(spots.Repeating, Is.False);
            spots.Missed(5000, 1.2, 1.2);
            Assert.That(spots.Repeating);
        }

        /// <summary>
        /// Once five misses in a row at full speed were needed to slow down at all, and eleven more to get slow enough. One can be just a slip.
        /// </summary>
        [TestCase(1.2)]
        [TestCase(0.9)]
        public void TestEveryMissInARowSlowsDownMore(double own)
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, true);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, own, own);

            for (int i = 0; i < 20 && spots.Speed < spots.FullSpeed; i++)
                spots.Played(5800);

            Assert.That(spots.Speed, Is.EqualTo(own));

            spots.Missed(5000);
            Assert.That(spots.Speed, Is.EqualTo(own), "one miss can be just a slip");

            double last = spots.Speed;

            for (int miss = 2; miss <= 5; miss++)
            {
                spots.Missed(5000);
                Assert.That(spots.Speed, Is.LessThanOrEqualTo(last - 0.02 * (miss - 1) * own + 0.011), $"miss {miss}");
                last = spots.Speed;
            }

            Assert.That(last, Is.InRange(StuckSpots.SLOWEST_SPEED, own * 0.82));
        }

        /// <summary>
        /// One lucky pass at full speed used to keep that the goal for as long as it took, which was 81 tries once.
        /// </summary>
        [TestCase(1.2)]
        [TestCase(0.86)]
        public void TestLuckyPassDoesntKeepFullSpeedTheGoal(double own)
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, true);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, own, own);

            bool lucky = false;
            int passes = 0;

            for (; passes < 100 && spots.Repeating; passes++)
            {
                if (spots.Speed <= own * 0.8 || (!lucky && spots.Speed >= own - 0.001))
                {
                    lucky |= spots.Speed >= own - 0.001;
                    spots.Played(5800);
                }
                else
                    spots.Missed(5000);
            }

            Assert.That(spots.Repeating, Is.False);
            Assert.That(passes, Is.LessThanOrEqualTo(30));
        }

        [Test]
        public void TestPlaceFromEarlierPlaysIsRepeatedSooner()
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 5, 0.75, 2, true) { IsHardPlace = time => time == 5000 };

            spots.Missed(3000, 1.2, 1.2);
            spots.Missed(3000, 1.2, 1.2);
            spots.Missed(5000, 1.2, 1.2);
            Assert.That(spots.Repeating, Is.False);

            spots.Missed(5000, 1.2, 1.2);
            Assert.That(spots.Repeating);
            Assert.That(spots.FullSpeed, Is.EqualTo(1.2));
        }

        [Test]
        public void TestNormalSpeedStaysTheGoalWithoutAnOwnSpeed()
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, true);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000);

            for (int i = 0; i < 100; i++)
            {
                if (spots.Speed <= 0.8)
                    spots.Played(5800);
                else
                    spots.Missed(5000);
            }

            Assert.That(spots.Repeating);
            Assert.That(spots.FullSpeed, Is.EqualTo(1));
        }

        [Test]
        public void TestFullSpeedIsNoFasterThanThePlayerCameThereOrKeepsUp()
        {
            var spots = create();

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, 1.2, 1.5);

            Assert.That(spots.FullSpeed, Is.EqualTo(1.2));

            spots = create();

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, 1.5, 1.3);

            Assert.That(spots.FullSpeed, Is.EqualTo(1.3));
        }

        [TestCase(1.2, 0.01)]
        [TestCase(1, 0.01)]
        [TestCase(null, 1)]
        public void TestFullSpeedComesDownIfItStaysTooHard(double? own, double lowest)
        {
            var spots = create(clean: 2);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, own ?? 1, own);

            // Clean at every speed but full speed.
            for (int i = 0; i < 200; i++)
            {
                if (spots.Speed < spots.FullSpeed)
                    spots.Played(5800);
                else
                    spots.Missed(5000);
            }

            Assert.That(spots.Repeating);
            Assert.That(spots.FullSpeed, Is.EqualTo(lowest));
            Assert.That(spots.Speed, Is.InRange(0.01, 1));
        }

        [Test]
        public void TestGettingStuckSlowsDown()
        {
            var spots = create();

            spots.Missed(5000);
            spots.Missed(5000);

            Assert.That(spots.Missed(5000), Is.EqualTo(4500), "rewinds to before the spot");
            Assert.That(spots.Repeating);
            Assert.That(spots.Speed, Is.EqualTo(0.75));
        }

        [Test]
        public void TestMissesAllOverTheMapDoNotSlowDown()
        {
            var spots = create();

            foreach (int time in new[] { 1000, 3000, 5000, 7000, 9000, 11000 })
                Assert.That(spots.Missed(time), Is.Null);

            Assert.That(spots.Speed, Is.EqualTo(1));
        }

        [Test]
        public void TestNeighbouringMissesAreOneSpot()
        {
            var spots = create();

            spots.Missed(5000);
            spots.Missed(6000);

            Assert.That(spots.Missed(5000), Is.EqualTo(4500), "starts before the earliest");
            Assert.That(spots.Played(6400), Is.Null, "still going after the latest");
            Assert.That(spots.Played(6500), Is.EqualTo(4500));
        }

        [Test]
        public void TestSpeedsUpWithEachCleanPassThenPlaysOn()
        {
            var spots = stuckAt(5000);
            var speeds = new List<double> { spots.Speed };

            while (spots.Played(5500) is double back)
            {
                Assert.That(back, Is.EqualTo(4500));
                Assert.That(spots.Played(4600), Is.Null, "not at the end of the spot yet");
                speeds.Add(spots.Speed);
                Assert.That(speeds, Has.Count.LessThan(20));
            }

            Assert.That(speeds, Is.EqualTo(new[] { 0.75, 0.85, 0.95, 1, 1 }));
            Assert.That(spots.Repeating, Is.False);
            Assert.That(spots.Speed, Is.EqualTo(1));
        }

        /// <summary>
        /// The spot stays where it is, whatever comes up from before it.
        /// </summary>
        [Test]
        public void TestStartStaysWhereItIs()
        {
            var spots = stuckAt(5000);
            double speed = spots.Speed;

            for (int i = 0; i < 5; i++)
                Assert.That(spots.Missed(4000), Is.EqualTo(4500));

            Assert.That(spots.Spot.start, Is.EqualTo(4500));
            Assert.That(spots.Speed, Is.EqualTo(speed));
        }

        /// <summary>
        /// Something long that was let go of inside the spot has to be held from its start again.
        /// </summary>
        [Test]
        public void TestLongObjectFromBeforeTheSpotIsPlayedFromItsStart()
        {
            var slider = new Slider { StartTime = 4100, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(100, 0) }) };
            slider.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());
            Assert.That(slider.EndTime, Is.InRange(4600, 4990));

            var spots = create(objects: circles().Append(slider).OrderBy(o => o.StartTime).ToList());

            for (int i = 0; i < 3; i++)
                spots.Missed(5000);

            Assert.That(spots.Spot.start, Is.EqualTo(4500));
            Assert.That(spots.Missed(4600), Is.EqualTo(3600));
            Assert.That(spots.Spot.start, Is.EqualTo(3600));
        }

        /// <summary>
        /// Missing a note while something long is held elsewhere isn't missing the long one.
        /// </summary>
        [Test]
        public void TestNoteDuringALongOne()
        {
            var longNote = new Slider { StartTime = 4100, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(100, 0) }) };
            longNote.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());
            longNote.RepeatCount = (int)Math.Ceiling(3000 / longNote.SpanDuration) - 1;

            var spots = create(objects: circles().Append(longNote).OrderBy(o => o.StartTime).ToList());

            for (int i = 0; i < 3; i++)
                spots.Missed(6000);

            Assert.That(spots.Spot.start, Is.EqualTo(5500));
            Assert.That(spots.Missed(6000), Is.EqualTo(5500));
        }

        /// <summary>
        /// Missing the first note after a rewind changes nothing: not the speed, not the clean passes so far, and it doesn't make a spot either.
        /// </summary>
        [Test]
        public void TestMissThatDoesntCount([Values] bool measureSpeed)
        {
            var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 2500, 3, 0.75, 2, measureSpeed);

            for (int i = 0; i < 10; i++)
                Assert.That(spots.Missed(10000, 1, 1, counts: false), Is.Null);

            Assert.That(spots.Repeating, Is.False);

            for (int i = 0; i < 3; i++)
                spots.Missed(10000, 1, 1);

            Assert.That(spots.Repeating);

            for (int pass = 0; spots.Repeating; pass++)
            {
                Assert.That(pass, Is.LessThan(30));
                var before = (spots.Speed, spots.CleanPasses, spots.HalfCleanSpeed, spots.FullSpeed);

                for (int i = 0; i < 4; i++)
                    Assert.That(spots.Missed(8000, spots.Speed, 1, counts: false), Is.EqualTo(7500));

                Assert.That((spots.Speed, spots.CleanPasses, spots.HalfCleanSpeed, spots.FullSpeed), Is.EqualTo(before));
                spots.Played(20000);
            }

            Assert.That(spots.WasLearnt);
        }

        [Test]
        public void TestMissAtFullSpeedStartsTheCleanPassesAgain()
        {
            var spots = stuckAt(5000, slow: 0.95);

            Assert.That(spots.Played(5500), Is.Not.Null);
            Assert.That(spots.Speed, Is.EqualTo(1));
            Assert.That(spots.Played(5500), Is.Not.Null, "one clean pass of two");
            Assert.That(spots.CleanPasses, Is.EqualTo(1));

            Assert.That(spots.Missed(5000), Is.EqualTo(4500));
            Assert.That(spots.CleanPasses, Is.Zero);
            Assert.That(spots.Speed, Is.EqualTo(1), "one miss doesn't slow it down again");

            Assert.That(spots.Played(5500), Is.Not.Null);
            Assert.That(spots.Played(5500), Is.Null);
            Assert.That(spots.Repeating, Is.False);
        }

        /// <summary>
        /// Each spot gets its own number of clean passes once it's back at full speed. A miss there can make it less, but never more.
        /// </summary>
        [Test]
        public void TestCleanPassesAreChosenForTheSpot()
        {
            var chosen = new HashSet<int>();

            for (int seed = 0; seed < 40; seed++)
            {
                var spots = new StuckSpots(circles(), Array.Empty<BreakPeriod>(), (missed, _) => missed - 500, 3, 0.75, 2, true) { CleanPassChoice = new CleanPassChoice(1250, new Random(seed)) };

                for (int i = 0; i < 3; i++)
                    spots.Missed(5000, 1, 1);

                while (spots.Speed < spots.FullSpeed)
                    Assert.That(spots.Played(5800), Is.Not.Null, "not before it's back at full speed");

                int needed = spots.CleanPassesNeeded;
                chosen.Add(needed);
                Assert.That(needed, Is.InRange(1, CleanPassChoice.MOST));

                if (needed > 1)
                {
                    Assert.That(spots.Played(5800), Is.Not.Null);
                    Assert.That(spots.CleanPassesNeeded, Is.EqualTo(needed), "it doesn't change while it goes well");
                    Assert.That(spots.CleanPassesSoFar, Is.EqualTo(1));
                }

                spots.Missed(5000, 1, 1);
                Assert.That(spots.CleanPasses, Is.Zero);

                while (spots.Speed < spots.FullSpeed)
                    spots.Played(5800);

                Assert.That(spots.CleanPassesNeeded, Is.LessThanOrEqualTo(needed));
                needed = spots.CleanPassesNeeded;

                for (int i = 1; i < needed; i++)
                    Assert.That(spots.Played(5800), Is.Not.Null);

                Assert.That(spots.Played(5800), Is.Null);
                Assert.That(spots.CleanPassesSoFar, Is.EqualTo(needed), "for the record");
                Assert.That(spots.Repeating, Is.False);
            }

            Assert.That(chosen, Has.Count.GreaterThan(2));
        }

        [Test]
        public void TestStillStuckGetsSlowerButNeverBelowOnePercent()
        {
            var spots = stuckAt(5000);
            var speeds = new List<double>();

            for (int i = 0; i < 60; i++)
            {
                spots.Missed(5000);
                if (speeds.LastOrDefault() != spots.Speed)
                    speeds.Add(spots.Speed);
            }

            Assert.That(speeds, Is.EqualTo(new[] { 0.75, 0.65, 0.55, 0.45, 0.35, 0.25, 0.15, 0.05, 0.01 }));

            // And one clean pass is enough to get faster again, however long it was stuck for.
            spots.Played(5500);
            Assert.That(spots.Speed, Is.EqualTo(0.05));
        }

        [Test]
        public void TestLearntSpotTakesAsManyRewindsToSlowDownAgain()
        {
            var spots = stuckAt(5000, clean: 1, slow: 0.95);

            spots.Played(5500);
            spots.Played(5500);
            Assert.That(spots.Repeating, Is.False);

            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Missed(5000), Is.EqualTo(4500));
        }

        [Test]
        public void TestRewindIntoALearntSpotGoesToItsStart()
        {
            var spots = stuckAt(5000, clean: 1, slow: 0.95);

            Assert.That(spots.FromStartOfLearnt(5200), Is.EqualTo(5200), "not learnt yet");

            spots.Played(5500);
            spots.Played(5500);

            Assert.That(spots.FromStartOfLearnt(5200), Is.EqualTo(4500));
            Assert.That(spots.FromStartOfLearnt(5600), Is.EqualTo(5600), "after the spot");
            Assert.That(spots.FromStartOfLearnt(3000), Is.EqualTo(3000), "before the spot");
        }

        /// <summary>
        /// "at a section i did so many mistakes that it puled me to a early section where i could barely made it on slow speed at the speed at the section i did before" (2026-12-25).
        /// </summary>
        [Test]
        public void TestAMistakeAfterADoneSpotDoesntGoBackIntoIt()
        {
            var spots = create(clean: 1, slow: 0.95);

            for (int i = 0; i < 3; i++)
                spots.Missed(5000, 0.4, 0.4);

            Assert.That(spots.DoneAt(4600), Is.Null, "not done yet");

            while (spots.Repeating)
                spots.Played(spots.Spot.end);

            Assert.That(spots.Spot, Is.EqualTo((4500, 5500)));
            Assert.That(spots.NotIntoDone(4600, 7000, 1), Is.EqualTo(5700), "to the first note after it");
            Assert.That(spots.NotIntoDone(3600, 7000, 0.5), Is.EqualTo(5850), "nor past it");
            Assert.That(spots.NotIntoDone(4600, 6000, 1), Is.EqualTo(4700), "to its last one, if there's no other before what was missed");
            Assert.That(spots.NotIntoDone(5900, 7000, 1), Is.EqualTo(5900), "after it, it's where it was");
            Assert.That(spots.NotIntoDone(4800, 5000, 1), Is.EqualTo(4500), "missed in it, it starts where every pass did");
            Assert.That(spots.NotIntoDone(2600, 3000, 1), Is.EqualTo(2600), "before it");

            Assert.That(spots.DoneAt(4700), Is.EqualTo(0.4), "as slow as it was done");
            Assert.That(spots.DoneAt(5700), Is.Null);
            Assert.That(spots.DoneAt(3600), Is.Null);
        }

        /// <summary>
        /// The last notes of one part and the first of the next can be close together, but what was practised before has nothing to do with what comes after.
        /// </summary>
        [Test]
        public void TestSpotStaysInItsPart()
        {
            // The first part has the notes up to 5 s.
            var spots = create(rewinds: 2, clean: 1);
            spots.IsSamePart = (a, b) => a < 5500 == b < 5500;

            Assert.That(spots.Missed(5000), Is.Null);
            Assert.That(spots.Missed(6000), Is.Null);
            Assert.That(spots.Repeating, Is.False, "one miss in each part");

            Assert.That(spots.Missed(5000), Is.EqualTo(4500));
            Assert.That(spots.Repeating);

            while (spots.Repeating)
                spots.Played(spots.Spot.end);

            Assert.That(spots.FromStartOfLearnt(4800), Is.EqualTo(4500), "in the part");
            Assert.That(spots.FromStartOfLearnt(5200), Is.EqualTo(5200), "before the first note of the next one");

            Assert.That(spots.Missed(6000), Is.EqualTo(5500), "not back to what was learnt");
        }

        /// <summary>
        /// A spot that's repeated ends before a spinner, so going back to its start never goes past one.
        /// </summary>
        [Test]
        public void TestSpotEndsBeforeASpinner()
        {
            var spots = create(rewinds: 1, clean: 1, objects: new List<HitObject> { new HitCircle { StartTime = 4500 }, new HitCircle { StartTime = 5000 }, new Spinner { StartTime = 5300, EndTime = 7000 }, new HitCircle { StartTime = 9000 } });
            spots.IsSpinner = o => o is Spinner;

            spots.Missed(5000);
            Assert.That(spots.Repeating);
            Assert.That(spots.Spot.end, Is.EqualTo(5150), "half way to it, as between any two notes");
        }

        [Test]
        public void TestRewindFarIntoALongLearntSpotStaysWhereItIs()
        {
            var spots = create(clean: 1, slow: 0.95, objects: new List<HitObject> { new Spinner { StartTime = 4000, EndTime = 9000 }, new HitCircle { StartTime = 15000 } });

            for (int i = 0; i < 3; i++)
                spots.Missed(5000);

            spots.Played(9500);
            spots.Played(9500);

            Assert.That(spots.Repeating, Is.False);
            Assert.That(spots.FromStartOfLearnt(8000), Is.EqualTo(8000), "not back over all of it");
        }

        [Test]
        public void TestPassEndsBeforeABreak()
        {
            var spots = create(objects: new List<HitObject> { new HitCircle { StartTime = 5000 }, new HitCircle { StartTime = 20000 } },
                breaks: new BreakPeriod(5300, 19000));

            for (int i = 0; i < 3; i++)
                spots.Missed(5000);

            Assert.That(spots.Played(5299), Is.Null);
            Assert.That(spots.Played(5300), Is.Not.Null);
        }

        [Test]
        public void TestPassAtTheEndOfTheMapEndsBeforeTheResults()
        {
            var spots = stuckAt(20000);

            Assert.That(spots.Played(20100), Is.Null, "a late hit still counts");
            Assert.That(spots.Played(20300), Is.Not.Null);
        }

        [Test]
        public void TestMissInsideALongObjectRepeatsAllOfIt()
        {
            var spots = create(objects: new List<HitObject> { new HitCircle { StartTime = 1000 }, new Spinner { StartTime = 4000, EndTime = 7000 }, new HitCircle { StartTime = 12000 } });

            for (int i = 0; i < 2; i++)
                spots.Missed(6500);

            Assert.That(spots.Missed(5000), Is.EqualTo(3500));
            Assert.That(spots.Played(7400), Is.Null);
            Assert.That(spots.Played(7500), Is.EqualTo(3500));
        }
    }
}
