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
    public class MeasuredMapSpeedTest
    {
        private const int between_misses = 30;

        private static List<HitObject> notes(int count, double interval = 200) => Enumerable.Range(0, count).Select(i => new HitObject { StartTime = 1000 + i * interval }).ToList();

        /// <summary>
        /// Earlier plays of a map at the one speed where the player missed once in thirty notes, not counting what comes right after a miss.
        /// </summary>
        private static EarlierPlay[] playsAt(IReadOnlyList<HitObject> objects, double speed) => Enumerable.Range(0, 8).Select(_ =>
        {
            var play = new EarlierPlay();
            play.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Speed, 0, speed));
            play.Events.AddRange(objects.Where((_, i) => i % 35 == 34).Select(o => new EarlierPlay.Event(EarlierPlay.EventType.Miss, o.StartTime, speed)));
            play.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.End, objects[^1].StartTime));
            return play;
        }).ToArray();

        /// <summary>
        /// What a play showed is partly fresh: a replay soon after goes better than it, and a day later that bonus is gone.
        /// </summary>
        [Test]
        public void TestAPlayJustBeforeIsStillFresh()
        {
            var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
            Assert.That(MeasuredMapSpeed.Freshness(now, now), Is.EqualTo(1.06));
            Assert.That(MeasuredMapSpeed.Freshness(now.AddHours(-2), now), Is.EqualTo(1 + 0.06 / Math.E));
            Assert.That(MeasuredMapSpeed.Freshness(now.AddDays(-1), now), Is.EqualTo(1));

            var objects = notes(300);
            EarlierPlay[] at(TimeSpan before) => playsAt(objects, 0.9).Select(p =>
            {
                p.At = now - before;
                return p;
            }).ToArray();

            double justBefore = new MeasuredMapSpeed(objects, between_misses, null, at(TimeSpan.FromMinutes(10)), now: now).Estimate;
            double daysBefore = new MeasuredMapSpeed(objects, between_misses, null, at(TimeSpan.FromDays(3)), now: now).Estimate;
            double unknown = new MeasuredMapSpeed(objects, between_misses, null, playsAt(objects, 0.9), now: now).Estimate;

            Assert.That(justBefore, Is.GreaterThan(daysBefore * 1.04));
            Assert.That(daysBefore, Is.EqualTo(unknown));
        }

        private static MeasuredMapSpeed known(int count, double speed, double? keptUp = null)
        {
            var objects = notes(count);
            return new MeasuredMapSpeed(objects, between_misses, keptUp, playsAt(objects, speed));
        }

        /// <summary>
        /// Plays a map as someone who misses once in thirty notes at <paramref name="real"/> speed, trying again after each miss.
        /// </summary>
        private static (double average, int misses, double fastestJump) play(double real, int count, double steepness = 0.12)
        {
            var objects = notes(count);
            var speed = new MeasuredMapSpeed(objects, between_misses);
            var random = new Random(5);
            var speeds = new List<double>();
            int misses = 0;
            double jump = 0;

            for (int i = 0; i < count;)
            {
                double before = speed.Speed;
                double missesPerNote = Math.Exp(Math.Log(before / real) / steepness) / between_misses;

                if (random.NextDouble() < 1 - Math.Exp(-missesPerNote))
                {
                    speed.Missed(objects[i].StartTime);
                    Assert.That(speed.Speed, Is.LessThanOrEqualTo(before), "a miss never speeds up");
                    misses++;
                    continue;
                }

                speed.Hit(objects[i].StartTime);
                jump = Math.Max(jump, Math.Max(speed.Speed / before, before / speed.Speed));
                speeds.Add(speed.Speed);
                i++;
            }

            return (speeds.Skip(count / 2).Average(), misses, jump);
        }

        /// <summary>
        /// A miss at a pattern the player misses at any speed doesn't slow the map down: that wouldn't help. Other misses still do.
        /// </summary>
        [Test]
        public void TestAMissAtAnySpeedDoesntSlowDown()
        {
            var objects = notes(100);
            var proof = new MeasuredMapSpeed(objects, between_misses, null, playsAt(objects, 1), atAnySpeed: t => t == objects[50].StartTime);
            var usual = new MeasuredMapSpeed(objects, between_misses, null, playsAt(objects, 1));

            foreach (var speed in new[] { proof, usual })
            {
                for (int i = 0; i < 50; i++)
                    speed.Hit(objects[i].StartTime);
            }

            // Earlier plays hit that note too, which said a bit about the player's speed in the usual map.
            double proofBefore = proof.Speed, usualBefore = usual.Speed;

            proof.Missed(objects[50].StartTime);
            usual.Missed(objects[50].StartTime);

            Assert.That(proof.Speed, Is.GreaterThanOrEqualTo(proofBefore - 0.001), "not slower");
            Assert.That(usual.Speed, Is.LessThan(usualBefore - 0.01), "slower");
        }

        [Test]
        public void TestStartsCarefullyWhenNothingIsKnown()
        {
            // Too fast would cost more misses than too slow saves.
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses).Speed, Is.InRange(0.8, 0.9));
            Assert.That(new MeasuredMapSpeed(notes(10), between_misses, expectedFor: _ => 1.5).Speed, Is.InRange(1.3, 1.4));
        }

        [Test]
        public void TestStartsAtTheSpeedOfEarlierPlays()
        {
            Assert.That(known(300, 1.8).Speed, Is.EqualTo(1.8).Within(0.08));
            Assert.That(known(300, 0.7).Speed, Is.EqualTo(0.7).Within(0.03), "also slower than normal");
            Assert.That(known(300, 0.7, 1.35).Speed, Is.EqualTo(0.7).Within(0.03), "one easy part doesn't make the map easy");
            Assert.That(known(300, 1.9, 1.35).Speed, Is.EqualTo(1.35), "never faster than was kept up");
            Assert.That(known(300, 0.3).Speed, Is.EqualTo(0.3).Within(0.02), "also much slower");
        }

        /// <summary>
        /// One lucky or bad play in between says more about luck than about the player.
        /// </summary>
        [Test]
        public void TestOnePlayDoesntDecideIt()
        {
            var objects = notes(300);
            var plays = playsAt(objects, 1);
            var lucky = new EarlierPlay();
            lucky.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Speed, 0, 1.1));
            lucky.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.End, objects[60].StartTime));

            double usual = new MeasuredMapSpeed(objects, between_misses, null, plays).Speed;
            Assert.That(new MeasuredMapSpeed(objects, between_misses, null, plays.Append(lucky)).Speed, Is.InRange(usual + 0.01, usual * 1.12));

            // With other mods it says a little less, but still a lot.
            foreach (var play in plays)
                play.OtherMods = true;

            Assert.That(new MeasuredMapSpeed(objects, between_misses, null, plays).Speed, Is.EqualTo(usual).Within(0.05));
        }

        /// <summary>
        /// What's predicted for each note adds up to what happens.
        /// </summary>
        [TestCase(0.8)]
        [TestCase(1.4)]
        public void TestPredictsTheMisses(double real)
        {
            var objects = notes(3000);
            var speed = new MeasuredMapSpeed(objects, between_misses, null, playsAt(objects.Take(400).ToList(), real));
            var random = new Random(9);

            for (int i = 0; i < objects.Count; i++)
            {
                if (random.NextDouble() < 1 - Math.Exp(-SpeedPrediction.MissesAt(Math.Log(speed.Speed / real), between_misses)))
                    speed.Missed(objects[i].StartTime);
                else
                    speed.Hit(objects[i].StartTime);
            }

            Assert.That(speed.Estimate, Is.EqualTo(real).Within(real * 0.1));
            Assert.That(speed.Misses, Is.InRange(60, 115));
            Assert.That(speed.PredictedMisses, Is.EqualTo(speed.Misses).Within(25));
        }

        [TestCase(0.6, 0.12)]
        [TestCase(0.8, 0.12)]
        [TestCase(0.8, 0.08)]
        [TestCase(1, 0.12)]
        [TestCase(1.2, 0.12)]
        [TestCase(1.5, 0.12)]
        [TestCase(1.5, 0.08)]
        [TestCase(2, 0.12)]
        [TestCase(3.1, 0.12)]
        public void TestFindsHowFastThePlayerIs(double real, double steepness)
        {
            var (average, misses, jump) = play(real, 800, steepness: steepness);

            // A little under it, as the top speed is one they kept up.
            Assert.That(average, Is.InRange(real * 0.75, real * 1.08));
            Assert.That(misses, Is.GreaterThan(2));
            Assert.That(jump, Is.LessThan(1.05), "the music doesn't lurch");
        }

        private static MeasuredMapSpeed hit(MeasuredMapSpeed speed, int from, int count)
        {
            for (int i = from; i < from + count; i++)
                speed.Hit(1000 + i * 200);

            return speed;
        }

        private static int hitUntilAtTopSpeed(MeasuredMapSpeed speed, int from)
        {
            while (!speed.AtTopSpeed && from < 300)
                hit(speed, from++, 1);

            Assert.That(speed.AtTopSpeed, Is.True);
            return from;
        }

        [Test]
        public void TestStopsAtTheSpeedKeptUp()
        {
            var speed = hit(new MeasuredMapSpeed(notes(1000), between_misses, expectedFor: _ => 1.6), 0, 60);
            double kept = speed.KeptUp!.Value;

            Assert.That(kept, Is.InRange(1.4, speed.Speed));
            Assert.That(speed.AtTopSpeed, Is.False);

            speed.Missed(1000 + 60 * 200);
            hit(speed, 60, 10);
            speed.Missed(1000 + 70 * 200);

            hitUntilAtTopSpeed(speed, 70);
            Assert.That(speed.Speed, Is.EqualTo(kept).Within(0.0101));
            Assert.That(speed.AtTopSpeed, Is.True);
            Assert.That(speed.KeptUp, Is.EqualTo(kept).Within(0.0101));
        }

        /// <summary>
        /// The top speed may come from a part that was harder than the rest, so going on at it for longer than was asked raises it little by little. Misses take that back.
        /// </summary>
        [Test]
        public void TestLongRunRaisesTheTopSpeedALittle()
        {
            var speed = hit(new MeasuredMapSpeed(notes(1000), between_misses, expectedFor: _ => 1.6), 0, 60);
            speed.Missed(1000 + 60 * 200);
            hit(speed, 60, 10);
            speed.Missed(1000 + 70 * 200);
            int at = hitUntilAtTopSpeed(speed, 70);

            double top = speed.Speed;
            hit(speed, at, 44);
            Assert.That(speed.Speed, Is.InRange(top * 1.02, top * 1.07));
            Assert.That(speed.AtTopSpeed, Is.True);

            double raised = speed.Speed;

            // A miss starts it over.
            speed.Missed(1000 + (at + 44) * 200);
            hit(speed, at + 44, 28);
            Assert.That(speed.Speed, Is.InRange(top, raised));
        }

        [Test]
        public void TestSoonBackAtItsSpeedAfterASpotLearntSlower()
        {
            var speed = hit(known(1000, 1.2, 1.2), 0, 40);
            double before = speed.Speed;

            speed.Learnt(0.9);
            Assert.That(speed.Speed, Is.EqualTo(0.9), "no jump");

            double last = 0.9;

            for (int i = 40; i < 55; i++)
            {
                hit(speed, i, 1);
                Assert.That(speed.Speed, Is.InRange(last - 0.001, last * (1 + SteadyTiming.MostChange(null, 200 / before)) + 0.011));
                last = speed.Speed;
            }

            Assert.That(speed.Speed, Is.EqualTo(before).Within(0.03));
        }

        /// <summary>
        /// How much the speed changes with a note comes from the player (2026-12-22): the more their hits are off anyway, the less a change throws them off.
        /// </summary>
        [Test]
        public void TestSoonerBackWhenAChangeMattersLess()
        {
            Assert.That(notesUntilBack(40), Is.LessThan(notesUntilBack(10)));

            static int notesUntilBack(double spread)
            {
                var speed = hit(known(1000, 1.2, 1.2), 0, 40);
                double before = speed.Speed;
                speed.Timing = new SteadyTiming((spread, 200));
                speed.Learnt(0.7);

                int notes = 0;

                while (speed.Speed < before * 0.98 && notes < 200)
                    hit(speed, 40 + notes++, 1);

                return notes;
            }
        }

        /// <summary>
        /// However slow the hard spot was, the map gets back to its speed: once every step was so small at 1% that it stayed there.
        /// </summary>
        [Test]
        public void TestBackAtItsSpeedFromNearlyAStandstill()
        {
            var speed = hit(known(1000, 1.2, 1.2), 0, 40);
            double before = speed.Speed;

            speed.Learnt(0.01);
            hit(speed, 40, 110);

            Assert.That(speed.Speed, Is.EqualTo(before).Within(0.05));
        }

        /// <summary>
        /// With a miss slowing it down by 5% at most, it never got to the speed of someone who can only play the map at a third of it.
        /// </summary>
        [Test]
        public void TestFindsSomeoneFarSlowerThanTheMap()
        {
            for (int seed = 0; seed < 10; seed++)
            {
                const double real = 0.35;
                var random = new Random(seed);
                var speed = new MeasuredMapSpeed(notes(1000), between_misses, expectedFor: _ => 1);
                int tries = 0;

                for (int i = 0; speed.Speed > real * 1.2 && tries < 400; tries++)
                {
                    if (random.NextDouble() < 1 - Math.Exp(-Math.Pow(speed.Speed / real, 5) / between_misses))
                        speed.Missed(1000 + i++ * 200);
                    else
                        hit(speed, i++, 1);
                }

                Assert.That(tries, Is.LessThan(300), $"seed {seed}");
            }
        }

        [Test]
        public void TestOneMissOrTheSameNoteAgainDoesntSetTheTopSpeed()
        {
            var speed = hit(new MeasuredMapSpeed(notes(1000), between_misses), 0, 60);
            double kept = speed.KeptUp!.Value;

            for (int i = 0; i < 3; i++)
                speed.Missed(1000 + 60 * 200);

            hit(speed, 60, 300);
            Assert.That(speed.Speed, Is.GreaterThan(kept + 0.1));
        }

        [Test]
        public void TestOneHardSpotDoesntSlowTheMapDownOverAndOver()
        {
            var speed = known(1000, 1.4, 1.4);
            hit(speed, 0, 40);

            double before = speed.Speed;
            speed.Missed(1000 + 40 * 200);

            double after = speed.Speed;
            Assert.That(after, Is.InRange(1.3, before - 0.01));

            // The same note, one a little before it and one a little after.
            speed.Missed(1000 + 40 * 200);
            speed.Missed(1000 + 38 * 200);
            hit(speed, 40, 2);
            speed.Missed(1000 + 42 * 200);
            Assert.That(speed.Speed, Is.GreaterThanOrEqualTo(after));

            speed.Learnt(1.4);
            Assert.That(speed.Speed, Is.EqualTo(1.4));
        }

        [Test]
        public void TestNotKeptUpForLongEnough()
        {
            var speed = new MeasuredMapSpeed(notes(1000), between_misses);

            for (int i = 0; i < 5; i++)
            {
                hit(speed, i * 20, 20);
                speed.Missed(1000 + (i + 1) * 20 * 200);
            }

            Assert.That(speed.KeptUp, Is.Null);
            Assert.That(speed.AtTopSpeed, Is.False);
        }

        [Test]
        public void TestNextPlayCanBeatTheTopSpeedByALittle()
        {
            var speed = new MeasuredMapSpeed(notes(1000), between_misses, 1.3, expectedFor: _ => 1.5);
            Assert.That(speed.Speed, Is.EqualTo(1.3));
            Assert.That(speed.KeptUp, Is.EqualTo(1.3));

            int at = hitUntilAtTopSpeed(speed, 0);
            Assert.That(at, Is.LessThan(42));
            Assert.That(speed.Speed, Is.EqualTo(1.43).Within(0.0051));

            // Not raised yet, as it hasn't been at it for as many notes as were asked.
            hit(speed, at, 28);
            Assert.That(speed.Speed, Is.EqualTo(1.43).Within(0.011));
            Assert.That(speed.KeptUp, Is.EqualTo(1.43).Within(0.03));
        }

        [Test]
        public void TestWorseDayLowersTheTopSpeed()
        {
            var speed = new MeasuredMapSpeed(notes(1000), between_misses, 1.8, expectedFor: _ => 2);

            // Too fast today.
            for (int i = 0; i < 8; i++)
                speed.Missed(1000 + i * 10 * 200);

            hit(speed, 80, 35);
            speed.Missed(1000 + 115 * 200);
            speed.Missed(1000 + 125 * 200);

            Assert.That(speed.KeptUp, Is.LessThan(1.6));
            hit(speed, 126, 35);
            Assert.That(speed.Speed, Is.LessThanOrEqualTo(speed.KeptUp + 0.0051));
        }

        /// <summary>
        /// Normal speed is nothing special: everything goes the same from 70% as from 140%.
        /// </summary>
        [Test]
        public void TestSameAtEverySpeed()
        {
            List<double> speeds(double start)
            {
                var speed = new MeasuredMapSpeed(notes(1000), between_misses, start, expectedFor: _ => start);
                var all = new List<double>();

                for (int i = 0; i < 300; i++)
                {
                    if (i % 45 == 44)
                        speed.Missed(1000 + i * 200);

                    speed.Hit(1000 + i * 200);
                    all.Add(speed.Speed / start);
                }

                return all;
            }

            Assert.That(speeds(0.7), Is.EqualTo(speeds(1.4)).Within(0.03));
            Assert.That(speeds(1), Is.EqualTo(speeds(1.4)).Within(0.03));
        }

        [Test]
        public void TestSlowsDownWithEveryMissButNeverUnderOnePercent()
        {
            var speed = new MeasuredMapSpeed(notes(1500), between_misses);

            for (int i = 0; i < 120; i++)
            {
                double before = speed.Speed;
                speed.Missed(1000 + i * 2000);
                Assert.That(speed.Speed, Is.LessThanOrEqualTo(before));
            }

            Assert.That(speed.Speed, Is.EqualTo(0.01));
        }

        [Test]
        public void TestEarlierPlayIsRemembered()
        {
            var objects = notes(60);
            var slower = new MeasuredMapSpeed(objects, between_misses, expectedFor: _ => 1.05);
            var faster = new MeasuredMapSpeed(objects, between_misses, expectedFor: _ => 1.6);

            foreach (var note in objects.Take(25))
            {
                slower.Hit(note.StartTime);
                faster.Hit(note.StartTime);
            }

            Assert.That(faster.Estimate, Is.GreaterThan(slower.Estimate + 0.1));
            Assert.That(faster.Speed, Is.GreaterThan(slower.Speed));
        }

        [Test]
        public void TestOnlyNewGroundCounts()
        {
            var objects = notes(60);
            var speed = new MeasuredMapSpeed(objects, between_misses);

            foreach (var note in objects.Take(20))
                speed.Hit(note.StartTime);

            double before = speed.Speed;

            for (int i = 0; i < 10; i++)
                speed.Hit(objects[18].StartTime);

            Assert.That(speed.Speed, Is.EqualTo(before));
        }

        [Test]
        public void TestChordCountsOnce()
        {
            var singles = notes(30);
            var chords = singles.SelectMany(n => Enumerable.Range(0, 4).Select(_ => new HitObject { StartTime = n.StartTime })).ToList();

            var single = new MeasuredMapSpeed(singles, between_misses);
            var chord = new MeasuredMapSpeed(chords, between_misses);

            foreach (var note in singles)
                single.Hit(note.StartTime);

            foreach (var note in chords)
                chord.Hit(note.StartTime);

            Assert.That(chord.Speed, Is.EqualTo(single.Speed));
        }

        /// <summary>
        /// The other notes of a chord come first when one of them is missed, as that's only certain later. Also when a long note is let go of.
        /// </summary>
        [Test]
        public void TestMissAfterTheNoteCountedAsHit()
        {
            var missed = known(100, 1);
            var chord = known(100, 1);
            var letGo = known(100, 1);

            foreach (var speed in new[] { missed, chord, letGo })
                hit(speed, 0, 40);

            missed.Missed(1000 + 40 * 200);

            hit(chord, 40, 1);
            chord.Missed(1000 + 40 * 200);

            hit(letGo, 40, 4);
            letGo.Missed(1000 + 40 * 200);

            Assert.That(missed.Misses, Is.EqualTo(1));
            Assert.That(chord.Misses, Is.EqualTo(1));
            Assert.That(letGo.Misses, Is.EqualTo(1));
            Assert.That(chord.Estimate, Is.EqualTo(missed.Estimate).Within(0.002));
            Assert.That(letGo.Estimate, Is.EqualTo(missed.Estimate).Within(0.01));

            // It was played before by now.
            double before = letGo.Estimate;
            letGo.Missed(1000 + 30 * 200);
            Assert.That(letGo.Estimate, Is.EqualTo(before));
            Assert.That(letGo.Misses, Is.EqualTo(1));
        }

        /// <summary>
        /// The music plays on after a slip, so it may not lurch, but it says as much about the player.
        /// </summary>
        [Test]
        public void TestPlaysOnAfterASlip()
        {
            var goesBack = known(200, 1);
            var playsOn = known(200, 1);

            hit(goesBack, 0, 40);
            hit(playsOn, 0, 40);

            double before = playsOn.Speed;
            goesBack.Missed(1000 + 39 * 200 + 50);
            playsOn.Missed(1000 + 39 * 200 + 50, false);

            Assert.That(playsOn.Estimate, Is.EqualTo(goesBack.Estimate).Within(0.0001));
            Assert.That(playsOn.Speed, Is.InRange(before * 0.96, before));
            Assert.That(playsOn.Misses, Is.EqualTo(1));

            for (int i = 40; i < 60; i++)
            {
                before = playsOn.Speed;
                hit(playsOn, i, 1);
                Assert.That(playsOn.Speed / before, Is.InRange(0.969, 1.031));
            }
        }

        [Test]
        public void TestSlowNotesSayLess()
        {
            // Thirty notes far apart, in a map which is mostly fast.
            var objects = notes(30, 2000).Concat(Enumerable.Range(0, 100).Select(i => new HitObject { StartTime = 100000 + i * 150 })).ToList();
            var slow = new MeasuredMapSpeed(objects, between_misses);
            var fast = new MeasuredMapSpeed(objects, between_misses);

            foreach (var note in objects.Take(30))
                slow.Hit(note.StartTime);

            foreach (var note in objects.Skip(30).Take(30))
                fast.Hit(note.StartTime);

            Assert.That(slow.Estimate, Is.LessThan(fast.Estimate - 0.05));
        }

        [Test]
        public void TestEmptyAndSingleNoteMaps()
        {
            Assert.That(new MeasuredMapSpeed(notes(0), between_misses).Interval, Is.Null);

            var single = new MeasuredMapSpeed(notes(1), between_misses);
            single.Hit(1000);
            single.Missed(1000);

            Assert.That(single.Speed, Is.InRange(0.5, 0.9), "all that's known of the player");
        }
    }
}
