// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.Skinning.Default;
using osu.Game.Rulesets.Osu.Skinning.Legacy;
using osu.Game.Skinning;
using osuTK;
using osuTK.Graphics;

namespace osu.Game.Rulesets.Osu.Tests.Mods
{
    public partial class TestSceneOsuModOverlapColours : OsuModTestScene
    {
        [Resolved]
        private SkinManager skins { get; set; } = null!;

        [TearDownSteps]
        public override void TearDownSteps()
        {
            base.TearDownSteps();
            AddStep("default skin again", () => skins.CurrentSkinInfo.SetDefault());
        }

        private static HitCircle circle(double time, float x, float y = 100) => new HitCircle { StartTime = time, Position = new Vector2(x, y) };

        private static Slider slider(double time, float x, float length) => new Slider
        {
            StartTime = time,
            Position = new Vector2(x, 100),
            Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(length, 0) }),
        };

        private static int[] coloursFor(params OsuHitObject[] objects)
        {
            foreach (var hitObject in objects)
                hitObject.ApplyDefaults(new ControlPointInfo(), new BeatmapDifficulty { ApproachRate = 5, CircleSize = 5 });

            return OsuModOverlapColours.ColoursFor(objects);
        }

        [Test]
        public void TestOnlyOverlappingOnesDiffer()
        {
            Assert.That(coloursFor(circle(1000, 50), circle(1200, 200), circle(1400, 350)), Is.EqualTo(new[] { 0, 0, 0 }), "apart");
            Assert.That(coloursFor(circle(1000, 50), circle(1200, 80), circle(1400, 350)), Is.EqualTo(new[] { 0, 1, 0 }), "the first two overlap");
            Assert.That(coloursFor(circle(1000, 50), circle(5000, 50)), Is.EqualTo(new[] { 0, 0 }), "same place, but not at the same time");
            Assert.That(coloursFor(circle(1000, 50), circle(1100, 50), circle(1200, 50), circle(1300, 50)), Is.EqualTo(new[] { 0, 1, 2, 3 }), "a stack");
            Assert.That(coloursFor(circle(1000, 50), circle(1100, 90), circle(1200, 130), circle(1300, 170)), Is.EqualTo(new[] { 0, 1, 0, 1 }), "a stream");
            Assert.That(coloursFor(), Is.Empty);
        }

        [Test]
        public void TestWholeSliderCounts()
        {
            Assert.That(coloursFor(slider(1000, 50, 300), circle(1500, 200)), Is.EqualTo(new[] { 0, 1 }), "on the middle of it");
            Assert.That(coloursFor(slider(1000, 50, 300), circle(1500, 345)), Is.EqualTo(new[] { 0, 1 }), "on its end");
            Assert.That(coloursFor(slider(1000, 50, 300), circle(1500, 200, 250)), Is.EqualTo(new[] { 0, 0 }), "under it");
            Assert.That(coloursFor(new Spinner { StartTime = 1000, Duration = 1000 }, circle(1500, 256, 192)), Is.EqualTo(new[] { 0, 0 }), "spinners aren't circles");
        }

        /// <summary>
        /// Any two which overlap differ, however dense it gets, as long as there are enough colours. Otherwise the two closest in time still do.
        /// </summary>
        [Test]
        public void TestDenseMaps()
        {
            var random = new Random(1);
            var objects = Enumerable.Range(0, 2000).Select(i => (OsuHitObject)circle(1000 + i * 150, random.Next(0, 512), random.Next(0, 384))).ToArray();
            int[] colours = coloursFor(objects);

            int overlapping = 0;

            for (int i = 0; i < objects.Length; i++)
            {
                for (int j = i + 1; j < Math.Min(objects.Length, i + 9); j++)
                {
                    if (objects[j].StartTime - objects[j].TimePreempt >= objects[i].StartTime || (objects[i].Position - objects[j].Position).Length >= 2 * objects[i].Radius)
                        continue;

                    overlapping++;
                    Assert.That(colours[i], Is.Not.EqualTo(colours[j]), $"{i} and {j}");
                }
            }

            Assert.That(overlapping, Is.GreaterThan(200));

            int[] stack = coloursFor(Enumerable.Range(0, 100).Select(i => (OsuHitObject)circle(1000 + i * 60, 100)).ToArray());

            for (int i = 5; i < stack.Length; i++)
                Assert.That(stack.Skip(i - 5).Take(6).Distinct().Count(), Is.EqualTo(6));
        }

        /// <summary>
        /// The circle, its ring and a slider's body all have the mod's colour, on the default skin, the classic one and with colours from the beatmap.
        /// </summary>
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void TestSameInEverySkin(bool classic, bool otherMods)
        {
            AddStep(classic ? "classic skin" : "default skin", () =>
            {
                if (classic)
                    skins.CurrentSkinInfo.Value = skins.DefaultClassicSkin.SkinInfo;
                else
                    skins.CurrentSkinInfo.SetDefault();
            });

            CreateModTest(new ModTestData
            {
                Mods = otherMods ? new Mod[] { new OsuModOverlapColours(), new OsuModHardRock() } : new Mod[] { new OsuModOverlapColours() },
                Autoplay = true,
                CreateBeatmap = () => new Beatmap
                {
                    Difficulty = new BeatmapDifficulty { ApproachRate = 3 },
                    HitObjects = new List<HitObject>
                    {
                        circle(2500, 60),
                        circle(2700, 90),
                        new HitCircle { StartTime = 2900, Position = new Vector2(400, 300), NewCombo = true },
                        slider(3100, 250, 150),
                        circle(3300, 330),
                    },
                },
                PassCondition = () => seen.Count == 5 && seen.All(s => s.Value.Count == 1) && Player.ScoreProcessor.HasCompleted.Value,
            });

            AddStep("start looking", () =>
            {
                seen.Clear();
                bodies.Clear();
                Player.OnUpdate += _ => look();
            });
            AddUntilStep("all done", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("colours by place", () => seen.OrderBy(s => s.Key).Select(s => s.Value.Single()), () => Is.EqualTo(new[] { 0, 1, 0, 0, 1 }.Select(i => OsuModOverlapColours.COLOURS[i])));
            AddAssert("slider too", () => bodies.Distinct(), () => Is.EqualTo(new[] { OsuModOverlapColours.COLOURS[0] }));
        }

        private readonly Dictionary<double, HashSet<Color4>> seen = new Dictionary<double, HashSet<Color4>>();
        private readonly List<Color4> bodies = new List<Color4>();

        /// <summary>
        /// The colours things are really drawn with.
        /// </summary>
        private void look()
        {
            foreach (var drawable in Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableHitCircle>().Where(d => d.IsAlive && d.HitObject != null && d.IsLoaded && !d.Judged))
            {
                double time = drawable.HitObject.StartTime;

                // Only from the second update, as the first one sets it.
                if (Player.GameplayClockContainer.CurrentTime < time - drawable.HitObject.TimePreempt + 100)
                    continue;

                if (!seen.TryGetValue(time, out var colours))
                    seen[time] = colours = new HashSet<Color4>();

                foreach (var ring in drawable.ApproachCircle.ChildrenOfType<LegacyApproachCircle>())
                    colours.Add(ring.Colour);
                foreach (var ring in drawable.ApproachCircle.ChildrenOfType<DefaultApproachCircle>())
                    colours.Add(ring.Colour);
                foreach (var piece in drawable.ChildrenOfType<LegacyMainCirclePiece>())
                    colours.Add(piece.ChildrenOfType<LegacyKiaiFlashingDrawable>().First().Colour);

                colours.Add(drawable.AccentColour.Value);
            }

            foreach (var body in Player.DrawableRuleset.Playfield.ChildrenOfType<DrawableSlider>().Where(s => s.IsAlive && s.HitObject != null && s.SliderBody != null)
                                       .Where(s => Player.GameplayClockContainer.CurrentTime > s.HitObject.StartTime - s.HitObject.TimePreempt + 100))
                bodies.Add(body.SliderBody.AccentColour.Opacity(1f));
        }
    }
}
