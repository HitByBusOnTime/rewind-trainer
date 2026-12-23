// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Performance;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class RecordingFrameRateTest
    {
        [TestCase(49.99, 60, 300)]
        [TestCase(60, 60, 120)]
        [TestCase(59.94, 60, 120)]
        [TestCase(75, 60, 300)]
        [TestCase(120, 60, 240)]
        [TestCase(144, 60, 720)]
        [TestCase(165, 60, 660)]
        [TestCase(240, 60, 480)]
        [TestCase(0, 60, 120)]
        public void TestFitsBothTheVideoAndTheScreen(double screen, double video, double expected)
            => Assert.That(new RecordingFrameRate(screen, video).Rate, Is.EqualTo(expected));

        /// <summary>
        /// There's always one the game can draw, no lower than what it draws by itself.
        /// </summary>
        [Test]
        public void TestEveryScreen()
        {
            for (int screen = 24; screen <= 480; screen++)
            {
                double rate = new RecordingFrameRate(screen, 60).Rate;
                Assert.That(rate, Is.InRange(2 * screen * 0.99, 1000), $"{screen} Hz");
                Assert.That(rate % 60 == 0 || rate == 1000, $"{screen} Hz: {rate}");
            }
        }

        [TestCase(8333333ul, 60)] // 60 fps.
        [TestCase(8341666ul, 59.94)]
        [TestCase(16666666ul, 60)] // 30 fps, or 60 and "Limit capture framerate".
        [TestCase(4166666ul, 120)]
        [TestCase(0ul, 60)]
        [TestCase(1ul, 60)]
        [TestCase(ulong.MaxValue, 60)]
        public void TestRateOfTheVideo(ulong interval, double expected) => Assert.That(RecordingFrameRate.VideoRate(interval), Is.EqualTo(expected).Within(0.01));

        [Test]
        public void TestGoesBackToTheGamesOwn()
        {
            var rate = new RecordingFrameRate(50, 60);

            Assert.That(rate.Limits(100, 200), Is.EqualTo((300d, 600d)));
            Assert.That(rate.Limits(300, 600), Is.EqualTo((300d, 600d)));
            // The game gives them back not quite the same.
            Assert.That(rate.Limits(300.00001200000048, 600.00002400000096), Is.EqualTo((300d, 600d)));
            Assert.That(rate.Before(300.00001200000048, 600.00002400000096), Is.EqualTo((100d, 200d)));

            // The player chose another frame limiter in the meantime.
            Assert.That(rate.Before(200, 400), Is.EqualTo((200d, 400d)));
            Assert.That(rate.Limits(200, 400), Is.EqualTo((300d, 600d)));
            Assert.That(rate.Before(300, 600), Is.EqualTo((200d, 400d)));
        }

        /// <summary>
        /// The player's second recording: 170 frames a second in the first 5 seconds of the first map, on a computer that holds 300 after that.
        /// </summary>
        [Test]
        public void TestSlowStartOfAMapDoesntCount()
        {
            var rate = new RecordingFrameRate(50, 60);

            for (int map = 0; map < 3; map++)
            {
                rate.StartOver();
                Assert.That(times(12, rate, 170), Has.All.False);
                Assert.That(times(100, rate, 299), Has.All.False);
                Assert.That(rate.Rate, Is.EqualTo(300));
            }
        }

        [Test]
        public void TestDrawsLessIfItCantKeepUp()
        {
            var rate = new RecordingFrameRate(50, 60);
            times(10, rate, 299);

            // Slow now and then.
            for (int i = 0; i < 50; i++)
                Assert.That(rate.Drawn(i % 9 == 0 ? 295 : 90), Is.False);

            rate.Drawn(299);
            Assert.That(times(10, rate, 210), Is.EqualTo(Enumerable.Range(1, 10).Select(i => i == 10)));
            Assert.That(rate.Rate, Is.EqualTo(180));

            // Never so low that it's worse than before.
            Assert.That(times(10, rate, 40)[^1], Is.True);
            Assert.That(rate.Rate, Is.EqualTo(120));
            Assert.That(times(20, rate, 40), Has.All.False);

            // Another map can be a lot easier to draw.
            rate.StartOver();
            Assert.That(rate.Rate, Is.EqualTo(300));
        }

        [Test]
        public void TestTriesTheFullRateAgain()
        {
            var rate = new RecordingFrameRate(50, 60);
            times(10, rate, 299);

            // Something else on the computer was busy for a while.
            times(10, rate, 210);
            Assert.That(rate.Rate, Is.EqualTo(180));
            times(29, rate, 180);
            Assert.That(rate.Rate, Is.EqualTo(180));
            Assert.That(rate.Drawn(180), Is.True);
            Assert.That(rate.Rate, Is.EqualTo(300));
            times(100, rate, 299);
            Assert.That(rate.Rate, Is.EqualTo(300));

            // It is again, so the next time it waits longer.
            times(10, rate, 210);
            times(59, rate, 180);
            Assert.That(rate.Rate, Is.EqualTo(180));
            rate.Drawn(180);
            Assert.That(rate.Rate, Is.EqualTo(300));
        }

        private static bool[] times(int count, RecordingFrameRate rate, double drawn) => Enumerable.Range(0, count).Select(_ => rate.Drawn(drawn)).ToArray();

        /// <summary>
        /// The reason for all this: at the game's own 100 frames a second on a 50 Hz screen, things move by 20, 20 and 10 ms in the video.
        /// </summary>
        [Test]
        public void TestMovesEvenlyInTheVideo()
        {
            Assert.That(unevenness(100), Is.EqualTo(28).Within(3));
            Assert.That(unevenness(new RecordingFrameRate(50, 60).Rate), Is.LessThan(15));
        }

        /// <summary>
        /// How much the steps in a video of 60 fps differ, in percent. The frames come 0.3 ms early or late, as measured.
        /// </summary>
        private static double unevenness(double rate)
        {
            var random = new Random(1);
            var all = new List<double>();

            for (int phase = 0; phase < 20; phase++)
            {
                const double interval = 500 / 60d;
                var taken = new List<double>();
                double last = -1000;

                // What OBS does (frame_ready() in its graphics-hook.h).
                for (int i = 0; i < rate * 10; i++)
                {
                    double drawn = i * 1000 / rate + (random.NextDouble() - 0.5);
                    if (drawn - last < interval) continue;

                    last = drawn - last > interval * 2 ? drawn : last + interval;
                    taken.Add(drawn);
                }

                var steps = new List<double>();
                double before = 0;
                int newest = 0;

                for (double time = 100 + phase * 1000 / 60d / 20; time < 9900; time += 1000 / 60d)
                {
                    while (newest + 1 < taken.Count && taken[newest + 1] <= time) newest++;
                    if (before > 0) steps.Add(taken[newest] - before);
                    before = taken[newest];
                }

                double average = steps.Average();
                all.Add(100 * Math.Sqrt(steps.Average(s => (s - average) * (s - average))) / average);
            }

            return all.Average();
        }
    }
}
