// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class HandLeavingTest
    {
        [Test]
        public void TestNothingIsLateBeforeItKnowsThePlayer()
        {
            var leaving = new HandLeaving();

            for (int i = 0; i < HandLeaving.ENOUGH - 1; i++)
                leaving.Hit(false, 0.3 + 0.02 * (i % 5));

            Assert.That(leaving.LateBy(false, 0.9), Is.Null);
            leaving.Hit(false, 0.34);
            Assert.That(leaving.LateBy(false, 0.9), Is.EqualTo(0.56).Within(0.01));
            Assert.That(leaving.LateBy(true, 0.9), Is.Null, "sliders are left at another time");
        }

        [Test]
        public void TestLateIsLaterThanHitsAre()
        {
            var leaving = new HandLeaving();

            // From 20% to 60%, 40% on average.
            for (int i = 0; i < 50; i++)
                leaving.Hit(false, 0.2 + 0.1 * (i % 5));

            Assert.That(leaving.LateBy(false, 0.5), Is.Null);
            Assert.That(leaving.LateBy(false, 0.6), Is.EqualTo(0.2).Within(1e-6));
            Assert.That(leaving.LateBy(false, 0.1), Is.Null);
        }

        [Test]
        public void TestWhenItLeft()
        {
            Vector2 from = new Vector2(100, 100), to = new Vector2(300, 100);

            // There from the start, leaves after 200, is on the next one from 281 on, and goes back to the first after that.
            var way = Enumerable.Range(0, 60).Select(i => (time: i * 10.0, at: i <= 20 ? from : i < 40 ? Vector2.Lerp(from, to, (i - 20) / 10f) : from)).ToList();

            Assert.That(HandLeaving.LeftAt(way, from, 30, to, 30, 0), Is.EqualTo(210));
            Assert.That(HandLeaving.LeftAt(way, from, 30, to, 30, 220), Is.Null, "it was gone by then");
            Assert.That(HandLeaving.LeftAt(new List<(double, Vector2)>(), from, 30, to, 30, 0), Is.Null);
        }
    }
}
