// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// The late note that a miss comes from (<see cref="LateLead"/>): a repeat of the spot isn't clean while that one is late again.
    /// </summary>
    [TestFixture]
    public class LateLeadTest
    {
        /// <summary>
        /// Plays of notes 200 ms apart, every tenth of them 80 ms late.
        /// </summary>
        /// <param name="missedAfterLate">How often the note after a late one is missed, one in this many.</param>
        /// <param name="missedOtherwise">The same after any other.</param>
        /// <param name="usual">How late the player is at every note.</param>
        private static IEnumerable<string> plays(int missedAfterLate, int missedOtherwise, double usual = 0, double speed = 1)
        {
            int late = 0, others = 0;

            for (int play = 0; play < 10; play++)
            {
                bool wasLate = false;

                yield return JsonConvert.SerializeObject(new
                {
                    t = "notes", id = $"p{play}", ruleset = "osu",
                    tries = Enumerable.Range(0, 200).Select(i =>
                    {
                        bool missed = i > 0 && (wasLate ? ++late % missedAfterLate == 0 : ++others % missedOtherwise == 0);
                        wasLate = !missed && i % 10 == 5;
                        return missed ? new object?[] { 1000 + i * 200, null, 1, speed } : new object?[] { 1000 + i * 200, usual + (wasLate ? 80 : i % 7 - 3), 0, speed };
                    }).ToArray(),
                });
            }
        }

        private static LateLead late => LateLead.Of(plays(3, 30));

        [Test]
        public void TestFoundFromTheRecord()
        {
            Assert.That(late.LateFrom, Is.InRange(0.3, 0.41));
            Assert.That(late.Missed.late, Is.EqualTo(1 / 3d).Within(0.05));
        }

        /// <summary>
        /// Someone who's just as good after a late note never notices any of this.
        /// </summary>
        [Test]
        public void TestNotForSomeoneWithoutIt()
        {
            var lead = LateLead.Of(plays(20, 20));

            Assert.That(lead.LateFrom, Is.Null);
            Assert.That(lead.NoteMissed(1200, (1000, 150), 1, _ => true), Is.False);
            Assert.That(lead.IsLateAgain(1000, 150, 1), Is.False);
        }

        [Test]
        public void TestNothingFromNoRecord() => Assert.That(LateLead.Of(Array.Empty<string>()).LateFrom, Is.Null);

        /// <summary>
        /// Misses that come from nothing before them look like this about 1 time in 100.
        /// </summary>
        [Test]
        public void TestRarelyFoundByChance()
        {
            var random = new Random(4);
            int found = Enumerable.Range(0, 200).Count(_ => new LateLead(Enumerable.Range(0, 1500).Select(_ => (random.NextDouble() - 0.5, random.Next(16) == 0))).LateFrom != null);

            Assert.That(found, Is.LessThanOrEqualTo(6));
        }

        /// <summary>
        /// What's late is late for this player: someone who's always 30 ms late isn't 30 ms late.
        /// </summary>
        [Test]
        public void TestByThePlayersOwnTiming()
        {
            var lead = LateLead.Of(plays(3, 30, usual: 30));

            Assert.That(lead.Usual, Is.EqualTo(30).Within(3));
            Assert.That(lead.NoteMissed(1200, (1000, 60), 1, _ => true), Is.False);
            Assert.That(lead.NoteMissed(1200, (1000, 110), 1, _ => true), Is.True);
        }

        [Test]
        public void TestMayNotBeLateAgain()
        {
            var lead = late;

            Assert.That(lead.IsLateAgain(1000, 90, 1), Is.False);
            Assert.That(lead.NoteMissed(1200, (1000, 90), 1, _ => true), Is.True);
            Assert.That(lead.IsLateAgain(1000, 90, 1), Is.True);
            Assert.That(lead.IsLateAgain(1000, 20, 1), Is.False, "in time");
            Assert.That(lead.IsLateAgain(800, 90, 1), Is.False, "any other note");

            lead.Done();
            Assert.That(lead.IsLateAgain(1000, 90, 1), Is.False, "after the spot");
        }

        /// <summary>
        /// Missed again with that one in time: it isn't what the miss comes from, so it doesn't matter any more.
        /// </summary>
        [Test]
        public void TestNotIfTheMissDoesntComeFromIt()
        {
            var lead = late;

            lead.NoteMissed(1200, (1000, 90), 1, _ => true);
            lead.NoteMissed(1600, (1400, 5), 1, _ => true);
            Assert.That(lead.IsLateAgain(1000, 90, 1), Is.True, "another note was missed");

            lead.NoteMissed(1200, null, 1, _ => true);
            Assert.That(lead.IsLateAgain(1000, 90, 1), Is.True, "not played before it");

            lead.NoteMissed(1200, (1000, 5), 1, _ => true);
            Assert.That(lead.IsLateAgain(1000, 90, 1), Is.False);
        }

        /// <summary>
        /// At the other half of the places it's only recorded.
        /// </summary>
        [Test]
        public void TestOnlyWhereItsTried()
        {
            var lead = late;

            Assert.That(lead.NoteMissed(1200, (1000, 90), 1, _ => false), Is.True);
            Assert.That(lead.Now, Is.EqualTo((1000d, 1200d, false)));
            Assert.That(lead.IsLateAgain(1000, 90, 1), Is.False);
        }

        /// <summary>
        /// A slowed down spot leaves more time between its notes: as late in real time is less late there.
        /// </summary>
        [Test]
        public void TestBySpeed()
        {
            // 80 ms late of the 400 ms there are at half speed.
            Assert.That(LateLead.Of(plays(3, 30, speed: 0.5)).LateFrom, Is.InRange(0.15, 0.21));
        }

        [Test]
        public void TestHalves()
        {
            string[] maps = Enumerable.Range(0, 20).Select(i => $"map{i}").ToArray();
            var places = maps.SelectMany(m => Enumerable.Range(0, 100).Select(i => (map: m, time: 1000d + i * 125))).ToArray();

            Assert.That(places.Count(p => PracticeHalves.Has("late", p.map, p.time)), Is.InRange(900, 1100));
            Assert.That(places.Count(p => PracticeHalves.Has("late", p.map, p.time) == PracticeHalves.Has("return", p.map, p.time)), Is.InRange(900, 1100), "nothing to do with each other");

            // The record is read again much later, by another version of the game.
            Assert.That(PracticeHalves.Has("late", "abc", 1000.4), Is.EqualTo(PracticeHalves.Has("late", "abc", 1000)));
            Assert.That(string.Concat(Enumerable.Range(0, 16).Select(i => PracticeHalves.Has("late", "abc", i * 100) ? 1 : 0)), Is.EqualTo(halves_of_abc));
        }

        private const string halves_of_abc = "1000111010000011";
    }
}
