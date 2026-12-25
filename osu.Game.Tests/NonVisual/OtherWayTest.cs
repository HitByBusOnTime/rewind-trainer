// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Catch.UI;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// Another way into a note that goes wrong over and over (<see cref="OtherWay"/>).
    /// </summary>
    [TestFixture]
    public class OtherWayTest
    {
        [Test]
        public void TestHalfOfThePlaces()
        {
            int others = Enumerable.Range(0, 4000).Count(i => ModRewindRandom.GetsOtherWays($"map {i % 40}", 500 + 137 * i));
            Assert.That(others, Is.InRange(1850, 2150));

            // The same place in a Practice map.
            var original = new Beatmap { BeatmapInfo = { MD5Hash = "original" } };
            var practice = new Beatmap { BeatmapInfo = { MD5Hash = "practice" }, PracticeParts = new[] { new PracticePart("original", 60000, 70000, 2000, new BeatmapDifficulty()) } };

            for (int time = 60000; time < 70000; time += 250)
                Assert.That(ModRewindRandom.GetsOtherWays(practice, time - 58000), Is.EqualTo(ModRewindRandom.GetsOtherWays(original, time)));
        }

        [Test]
        public void TestAsFarAsItWasOff()
        {
            var random = new Random(1);
            var way = (100f, 300.0);

            Assert.That(ModRewindRandom.OtherLength(way, new[] { way }, 15, true, 30, 1000, random), Is.EqualTo(130).Within(0.01));
            Assert.That(ModRewindRandom.OtherLength(way, new[] { way }, 15, false, 30, 1000, random), Is.EqualTo(70).Within(0.01));
            // Not another jump altogether, no further than it can be, and not by what nobody would notice.
            Assert.That(ModRewindRandom.OtherLength(way, new[] { way }, 15, true, 400, 1000, random), Is.EqualTo(150).Within(0.01));
            Assert.That(ModRewindRandom.OtherLength(way, new[] { way }, 15, true, 30, 120, random), Is.EqualTo(70).Within(0.01));
            Assert.That(ModRewindRandom.OtherLength(way, new[] { way }, 15, true, 1, 1000, random), Is.EqualTo(115).Within(0.01));

            // The timing: one of those the map has at about the same rhythm.
            var nearby = new[] { way, (200f, 300.0), (20f, 300.0), (900f, 1000.0) };
            Assert.That(ModRewindRandom.OtherLength(way, nearby, 15, true, null, 1000, random), Is.EqualTo(200).Within(0.01));
            Assert.That(ModRewindRandom.OtherLength(way, nearby, 15, false, null, 1000, random), Is.EqualTo(20).Within(0.01));
            // In a stream there's no other.
            Assert.That(ModRewindRandom.OtherLength((30, 100), new[] { (30f, 100.0), (32f, 100.0) }, 15, true, null, 1000, random), Is.Null);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TestOsu(bool stoppedShort)
        {
            int changed = 0, longer = 0;

            for (int seed = 0; seed < 300; seed++)
            {
                var random = new Random(seed);
                var beatmap = new Beatmap<OsuHitObject>();

                for (int i = 0; i < 14; i++)
                    beatmap.HitObjects.Add(new HitCircle { StartTime = 1000 + 300 * i, Position = new Vector2(random.Next(40, 470), random.Next(40, 340)) });

                foreach (var h in beatmap.HitObjects)
                    h.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty());

                float way(int note) => (beatmap.HitObjects[note].Position - beatmap.HitObjects[note - 1].Position).Length;
                float[] map = Enumerable.Range(1, 13).Select(way).ToArray();
                var mod = new OsuModRewindRandom();

                // Four notes lead up to the ninth, which was missed.
                var moved = mod.Move(null!, beatmap, 2200, 3400, 3400, new OtherWay(seed % 2 == 0, stoppedShort ? 1.2 : null))!;
                Assert.That(beatmap.HitObjects.Select(h => h.Position), Is.All.Matches<Vector2>(p => p.X >= -0.1f && p.Y >= -0.1f && p.X <= OsuPlayfield.BASE_SIZE.X + 0.1f && p.Y <= OsuPlayfield.BASE_SIZE.Y + 0.1f));
                // The way on from it, which is where the map goes on, isn't touched.
                Assert.That(way(9), Is.EqualTo(map[8]).Within(0.5));

                if (moved.Other != null)
                {
                    float[] said = moved.Other.Split('/').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    Assert.That(way(8), Is.EqualTo(said[0]).Within(1));
                    Assert.That(map[7], Is.EqualTo(said[1]).Within(1));
                    Assert.That(Math.Abs(way(8) - map[7]), Is.GreaterThan(beatmap.HitObjects[8].Radius * 0.45));
                    changed++;
                    if (way(8) > map[7]) longer++;
                }

                // And back to the map's own.
                Assert.That(mod.Move(null!, beatmap, 2200, 3400, 3400)!.Other, Is.Null);
                Assert.That(way(8), Is.EqualTo(map[7]).Within(0.5));
            }

            TestContext.Out.WriteLine($"changed {changed} of 300, longer {longer}");
            Assert.That(changed, Is.GreaterThan(240));
            Assert.That(longer / (double)changed, Is.InRange(0.35, 0.65));
        }

        [Test]
        public void TestCatch()
        {
            int changed = 0, longer = 0;

            for (int seed = 0; seed < 300; seed++)
            {
                var random = new Random(seed);
                var beatmap = new Beatmap<CatchHitObject> { Difficulty = new BeatmapDifficulty { CircleSize = 4 } };

                for (int i = 0; i < 14; i++)
                    beatmap.HitObjects.Add(new Fruit { StartTime = 1000 + 300 * i, X = random.Next(0, 512) });

                foreach (var h in beatmap.HitObjects)
                    h.ApplyDefaults(new ControlPointInfo(), beatmap.Difficulty);

                Catch(beatmap);
                float way(int note) => Math.Abs(beatmap.HitObjects[note].EffectiveX - beatmap.HitObjects[note - 1].EffectiveX);
                float map = way(8);
                bool hyper = beatmap.HitObjects.OfType<Fruit>().ElementAt(7).HyperDash;
                var mod = new CatchModRewindRandom();
                var moved = mod.Move(null!, beatmap, 2200, 3400, 3400, new OtherWay(seed % 2 == 0))!;

                Assert.That(beatmap.HitObjects.Select(h => h.EffectiveX), Is.All.InRange(0f, CatchPlayfield.WIDTH));

                if (moved.Other == null)
                    continue;

                Assert.That(hyper || !beatmap.HitObjects.OfType<Fruit>().ElementAt(7).HyperDash, "no hyperdash the map doesn't have");
                Assert.That(way(8), Is.EqualTo(float.Parse(moved.Other.Split('/')[0], CultureInfo.InvariantCulture)).Within(1));
                changed++;
                if (way(8) > map) longer++;
            }

            TestContext.Out.WriteLine($"changed {changed} of 300, longer {longer}");
            Assert.That(changed, Is.GreaterThan(200));
            Assert.That(longer / (double)changed, Is.InRange(0.3, 0.7));

            static void Catch(Beatmap<CatchHitObject> beatmap) => osu.Game.Rulesets.Catch.Beatmaps.CatchBeatmapProcessor.InitialiseHyperDash(beatmap);
        }

        [Test]
        public void TestTaiko()
        {
            for (int seed = 0; seed < 200; seed++)
            {
                var random = new Random(seed);
                var beatmap = new Beatmap<TaikoHitObject>();

                for (int i = 0; i < 12; i++)
                    beatmap.HitObjects.Add(new Hit { StartTime = 1000 + 150 * i, Type = random.Next(2) == 0 ? HitType.Centre : HitType.Rim });

                bool same() => ((Hit)beatmap.HitObjects[7]).Type == ((Hit)beatmap.HitObjects[6]).Type;
                bool map = same();
                var mod = new TaikoModRewindRandom();

                Assert.That(mod.Move(null!, beatmap, 1450, 2050, 2050, new OtherWay(true))!.Other, Is.EqualTo(map ? "other colour" : "same colour"));
                Assert.That(same(), Is.Not.EqualTo(map));
                Assert.That(mod.Move(null!, beatmap, 1450, 2050, 2050)!.Other, Is.Null);
                Assert.That(same(), Is.EqualTo(map));
            }
        }

        [Test]
        public void TestMania()
        {
            var random = new Random(4);

            for (int i = 0; i < 200; i++)
            {
                // Two notes at once, then the missed one in column 2, 200 ms later. Column 5 is held through it all, and column 6 needed again 100 ms later.
                var chord = new[] { (0, 1000.0, 1000.0), (3, 1000.0, 1000.0) };
                var others = new[] { (2, 1200.0, 1200.0), (5, 500.0, 2000.0), (6, 1100.0, 1100.0) };

                int[] same = ManiaModRewindRandom.OtherFinger(7, chord, new[] { 2 }, others, 200, true, random)!;
                Assert.That(same, Does.Contain(2));
                Assert.That(same.Distinct().Count(), Is.EqualTo(2));
                Assert.That(same, Has.None.EqualTo(5).And.None.EqualTo(6));
                // Only the one that has to.
                Assert.That(same.Zip(new[] { 0, 3 }).Count(p => p.First == p.Second), Is.EqualTo(1));

                int[] other = ManiaModRewindRandom.OtherFinger(7, new[] { (2, 1000.0, 1000.0), (3, 1000.0, 1000.0) }, new[] { 2 }, others, 200, false, random)!;
                Assert.That(other, Does.Not.Contain(2));
                Assert.That(other[1], Is.EqualTo(3));

                // The map never needs a finger again as soon as that.
                Assert.That(ManiaModRewindRandom.OtherFinger(7, chord, new[] { 2 }, others, 300, true, random), Is.Null);
            }
        }
    }
}
