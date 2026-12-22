// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Input;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// "Auto adjust" of the tablet and the mouse: made-up players whose hand is used to other settings than there are.
    /// </summary>
    [TestFixture]
    public class AimAdjustTest
    {
        // The scatter of the player's own clicks in 340 replays, in osu! units.
        private const double scatter = 15;

        private static readonly AimSettings tablet = new AimSettings { Tablet = true, Area = new Vector2(140, 88), Middle = new Vector2(76, 48), Rotation = 180, Screen = new Vector2(910, 512) };
        private static readonly AimSettings mouse = new AimSettings { Sensitivity = 1.06 };

        /// <param name="random">What it's made up with.</param>
        /// <param name="count">How many clicks.</param>
        /// <param name="lands">Where the cursor goes for a circle, before the scatter.</param>
        /// <param name="scatter">How much clicks scatter each way.</param>
        /// <param name="travels">For a mouse: how far the cursor goes of the way it should.</param>
        public static List<AimClick> Clicks(Random random, int count, Func<Vector2, Vector2> lands, double scatter, double travels = 1)
        {
            var clicks = new List<AimClick>();
            Vector2 from = Vector2.Zero;

            for (int i = 0; i < count; i++)
            {
                var target = new Vector2(random.Next(-230, 231), random.Next(-170, 171));
                var at = lands(from + (target - from) * (float)travels) + new Vector2((float)(normal() * scatter), (float)(normal() * scatter));
                clicks.Add(new AimClick(target, at, from, 36));
                from = target;
            }

            return clicks;

            double normal() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        }

        private static AimAdjust.Advice adviceFor(AimSettings now, AimSettings hand, int plays, int seed, int each = 300)
        {
            var random = new Random(seed);

            return AimAdjust.For(now, Enumerable.Range(0, plays).Select(_ => (IReadOnlyList<AimClick>)(now.Tablet
                ? Clicks(random, each, target => AimAdjust.OnScreen(now, AimAdjust.OnTablet(hand, target)), scatter)
                : Clicks(random, each, at => at, scatter, now.Sensitivity / hand.Sensitivity))).ToArray());
        }

        [Test]
        public void TestThereAndBack([Values(0, 90, 180, 187)] float rotation)
        {
            var settings = tablet with { Rotation = rotation };
            var place = new Vector2(123, -45);
            Assert.That((AimAdjust.OnScreen(settings, AimAdjust.OnTablet(settings, place)) - place).Length, Is.LessThan(0.01));
        }

        [TestCase(132, 84, 76, 48, 180)]
        [TestCase(148, 93, 76, 48, 180)]
        [TestCase(140, 88, 79, 46, 180)]
        [TestCase(140, 88, 76, 48, 185)]
        [TestCase(133, 90, 78, 49, 176)]
        public void TestFindsTheAreaOfTheHand(float width, float height, float x, float y, float rotation)
        {
            var hand = tablet with { Area = new Vector2(width, height), Middle = new Vector2(x, y), Rotation = rotation };
            var advice = adviceFor(tablet, hand, 15, 1);

            Assert.That(advice.Change, Is.Not.Null);
            Assert.That(advice.Change!.Area.X, Is.EqualTo(width).Within(1));
            Assert.That(advice.Change.Area.Y, Is.EqualTo(height).Within(1));
            Assert.That(advice.Change.Middle.X, Is.EqualTo(x).Within(1));
            Assert.That(advice.Change.Middle.Y, Is.EqualTo(y).Within(1));
            Assert.That(advice.Change.Rotation, Is.EqualTo(rotation).Within(1));
            Assert.That(advice.MoreOnCircle, Is.GreaterThan(0));
        }

        /// <summary>
        /// The pen can't go off the tablet, so the area doesn't either, unless the player has it there.
        /// </summary>
        [Test]
        public void TestStaysOnTheTablet([Values(0, 180, 184)] float rotation, [Values] bool offAlready)
        {
            var now = tablet with { Middle = new Vector2(offAlready ? 84 : 78, 48), Rotation = rotation };
            var hand = now with { Middle = new Vector2(offAlready ? 88 : 84, 48) };
            var random = new Random(1);
            var plays = Enumerable.Range(0, 15).Select(_ => (IReadOnlyList<AimClick>)Clicks(random, 300, target => AimAdjust.OnScreen(now, AimAdjust.OnTablet(hand, target)), scatter)).ToArray();

            var change = AimAdjust.For(now, plays, new Vector2(152, 95)).Change;
            Assert.That(change, Is.Not.Null);

            if (offAlready)
                Assert.That(change!.Middle.X, Is.EqualTo(88).Within(1));
            else
            {
                Assert.That(change!.Middle.X, Is.GreaterThan(78));
                double angle = rotation * Math.PI / 180;
                Assert.That(change.Middle.X + (change.Area.X * Math.Abs(Math.Cos(angle)) + change.Area.Y * Math.Abs(Math.Sin(angle))) / 2, Is.LessThanOrEqualTo(152.02));
            }
        }

        [TestCase(0.95)]
        [TestCase(1.2)]
        public void TestFindsTheSensitivityOfTheHand(double sensitivity)
        {
            var advice = adviceFor(mouse, new AimSettings { Sensitivity = sensitivity }, 15, 1);
            Assert.That(advice.Change?.Sensitivity, Is.EqualTo(sensitivity).Within(0.02));
        }

        /// <summary>
        /// Settings that fit stay, however few or many plays there are: at most one time in 20 there's a change, as the statistics promise.
        /// </summary>
        [Test]
        public void TestLeavesWhatFits([Values] bool withTablet, [Values(2, 5, 20)] int plays)
        {
            var settings = withTablet ? tablet : mouse;
            int changed = Enumerable.Range(0, 200).Count(seed => adviceFor(settings, settings, plays, seed, 150).Change != null);
            Assert.That(changed, Is.LessThanOrEqualTo(10));
        }

        [Test]
        public void TestSaysWhenItCantTell()
        {
            Assert.That(adviceFor(tablet, tablet, 2, 1, 100).ClicksNeeded, Is.GreaterThan(100));
            Assert.That(adviceFor(tablet, tablet, 40, 1).ClicksNeeded, Is.Null);
            Assert.That(AimAdjust.For(tablet, Array.Empty<IReadOnlyList<AimClick>>()).Clicks, Is.Zero);
        }
    }
}
