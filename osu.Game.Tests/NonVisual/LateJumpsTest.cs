// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Database;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Beatmaps;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// New layouts in the practice map get jumps as fast as the ones the player's hand is late on (2026-12-21).
    /// </summary>
    public class LateJumpsTest
    {
        private static OsuBeatmap mapOf(params (double time, float x, float y)[] circles)
        {
            var beatmap = new OsuBeatmap { BeatmapInfo = { Difficulty = new BeatmapDifficulty { CircleSize = 4 } } };
            beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = 500 });

            foreach (var (time, x, y) in circles)
            {
                var circle = new HitCircle { StartTime = time, Position = new Vector2(x, y) };
                circle.ApplyDefaults(beatmap.ControlPointInfo, beatmap.Difficulty);
                beatmap.HitObjects.Add(circle);
            }

            return beatmap;
        }

        private static float distance(OsuBeatmap map, int to) => (map.HitObjects[to].Position - map.HitObjects[to - 1].Position).Length;

        [Test]
        public void TestSlowJumpsAreMadeAsFastAsTheLateOnes()
        {
            var map = mapOf((1000, 100, 192), (1500, 180, 192), (2000, 180, 300), (2100, 200, 300), (2600, 400, 300), (3100, 100, 100));
            float radius = (float)((OsuHitObject)map.HitObjects[0]).Radius;
            float farthest = Enumerable.Range(1, map.HitObjects.Count - 1).Max(i => distance(map, i));
            float stream = distance(map, 3), fast = distance(map, 5);

            // 8 radii a second: half a second apart is 4 radii.
            Assert.That(new OsuRuleset().PlaceJumps(map, 0, 10000, 8), Is.True);

            Assert.That(distance(map, 1), Is.EqualTo(4 * radius).Within(1), "a slow jump, made faster");
            Assert.That(distance(map, 3), Is.EqualTo(stream).Within(0.01), "a stream stays");
            Assert.That(distance(map, 5), Is.EqualTo(fast).Within(1), "a faster jump stays");
            Assert.That(Enumerable.Range(1, map.HitObjects.Count - 1).Max(i => distance(map, i)), Is.LessThanOrEqualTo(farthest + 1), "nothing further than the map goes");
            Assert.That(map.HitObjects.OfType<OsuHitObject>().All(o => o.X >= 0 && o.X <= OsuPlayfieldWidth && o.Y >= 0 && o.Y <= OsuPlayfieldHeight), "all inside the playfield");
        }

        private const float OsuPlayfieldWidth = 512, OsuPlayfieldHeight = 384;

        [Test]
        public void TestOnlyBetweenTheTimes()
        {
            var map = mapOf((1000, 100, 192), (1500, 180, 192), (2000, 260, 192), (2500, 340, 192), (3000, 420, 192), (3500, 100, 100));
            var before = map.HitObjects.Select(o => ((OsuHitObject)o).Position).ToArray();

            new OsuRuleset().PlaceJumps(map, 2000, 3000, 20);

            float moved(int i) => (((OsuHitObject)map.HitObjects[i]).Position - before[i]).Length;

            Assert.That(moved(0), Is.Zero);
            Assert.That(moved(1), Is.Zero);
            Assert.That(distance(map, 3), Is.GreaterThan(80 + 10), "the jumps between them are faster");
            Assert.That(moved(5), Is.Zero, "after them");
        }

        [Test]
        public void TestTheSpeedIsTheMiddleOfTheJumpsMissedShort()
        {
            // Jumps of 3 radii at 1000 ms, 6 at 500, ... one every half second.
            var circles = new List<(double, float, float)>();
            float radius = (float)((OsuHitObject)mapOf((0, 0, 0)).HitObjects[0]).Radius;

            for (int i = 0; i < 24; i++)
                circles.Add((1000 + i * 500, i % 2 == 0 ? 100 : 100 + (2 + i % 5) * radius, 192));

            var map = mapOf(circles.ToArray());
            var record = new List<string> { "{\"t\":\"play\",\"id\":\"p1\",\"ruleset\":\"osu\",\"map\":\"m\"}" };
            var expected = new List<double>();

            for (int i = 1; i < 24; i++)
            {
                double speed = i % 3 == 0 ? 0.8 : 1;
                string slider = i == 7 ? ",\"aimSlider\":true" : string.Empty;
                record.Add($"{{\"t\":\"rewind\",\"id\":\"p1\",\"missed\":{1000 + i * 500},\"speed\":{speed.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"aimKind\":\"short\"{slider}}}");

                float jump = Math.Abs(circles[i].Item2 - circles[i - 1].Item2) / radius;

                if (i != 7 && jump >= 2)
                    expected.Add(jump / 0.5 * speed);
            }

            // Missed past it: not counted.
            record.Add("{\"t\":\"rewind\",\"id\":\"p1\",\"missed\":2000,\"speed\":1,\"aimKind\":\"past\"}");

            double? found = PracticeMapUpdater.LateJumpSpeed(record, "osu", new OsuRuleset(), _ => new PracticeSpots.Map(map, map));
            var sorted = expected.Order().ToList();

            Assert.That(found, Is.EqualTo(Math.Round(sorted[sorted.Count / 2])));
            Assert.That(PracticeMapUpdater.LateJumpSpeed(record.Take(6).ToList(), "osu", new OsuRuleset(), _ => new PracticeSpots.Map(map, map)), Is.Null, "too few to say");
            Assert.That(PracticeMapUpdater.LateJumpSpeed(record, "mania", new OsuRuleset(), _ => new PracticeSpots.Map(map, map)), Is.Null, "another mode's plays");
        }

        [Test]
        public void TestSavedWithThePart()
        {
            var part = new PracticePart("0123456789abcdef0123456789abcdef", 100, 900, 5000, new BeatmapDifficulty(), "12", new RandomPlacement("0123456789abcdef0123456789abcdef", "{\"seed\":8}"),
                3, 0.4567, true, 0.123, 21.5);

            var saved = PracticePart.Decode(part.Encode());

            Assert.That(saved.Jumps, Is.EqualTo(21.5));
            Assert.That(saved.CountIn, Is.EqualTo(3));
            Assert.That(saved.Predicted, Is.EqualTo(0.457).Within(0.0005));
            Assert.That(saved.Timing, Is.True);
            Assert.That(saved.UsualNotBest, Is.EqualTo(0.123).Within(0.0005));
            Assert.That(saved.Random, Is.EqualTo(part.Random));
            var plain = part with { Jumps = null };
            Assert.That(PracticePart.Decode(plain.Encode()).Jumps, Is.Null);
        }
    }
}
