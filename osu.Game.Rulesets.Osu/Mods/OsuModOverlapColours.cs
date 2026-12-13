// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.Skinning.Legacy;
using osu.Game.Rulesets.UI;
using osuTK;
using osuTK.Graphics;

namespace osu.Game.Rulesets.Osu.Mods
{
    /// <summary>
    /// Gives circles which overlap on the screen different colours, with their approach circles, so it's easy to see which ring belongs to which circle.
    /// The colours are always the same ones, whatever the skin or the beatmap says.
    /// </summary>
    public class OsuModOverlapColours : Mod, IApplicableToDrawableRuleset<OsuHitObject>, IApplicableToDrawableHitObject
    {
        public override string Name => "Overlap Colours";
        public override string Acronym => "OC";
        public override IconUsage? Icon => FontAwesome.Solid.Palette;
        public override ModType Type => ModType.Fun;
        public override LocalisableString Description => "Overlapping circles and their approach circles get different colours, the same in every skin.";
        public override Type[] IncompatibleMods => new[] { typeof(OsuModSynesthesia) };

        /// <summary>
        /// In the order they're used. Circles that don't overlap anything have the first one, one that overlaps it the second, and so on.
        /// </summary>
        public static readonly IReadOnlyList<Color4> COLOURS = new[]
        {
            Color4Extensions.FromHex("2e9bff"), // blue
            Color4Extensions.FromHex("ffc800"), // yellow
            Color4Extensions.FromHex("ff3d6e"), // pink
            Color4Extensions.FromHex("33d95b"), // green
            Color4Extensions.FromHex("b35cff"), // purple
            Color4Extensions.FromHex("f2f2f2"), // white
        };

        /// <summary>
        /// How long after its end an object may still be on the screen, as it's hit late and fades out.
        /// </summary>
        private const double stays_after_end = 150;

        private readonly Dictionary<HitObject, Color4> colours = new Dictionary<HitObject, Color4>();

        public void ApplyToDrawableRuleset(DrawableRuleset<OsuHitObject> drawableRuleset)
        {
            // Worked out here because every mod that moves objects (like Random) is done by now.
            var objects = drawableRuleset.Objects.Cast<OsuHitObject>().ToList();

            foreach (var (hitObject, index) in objects.Zip(ColoursFor(objects)))
                setColour(hitObject, COLOURS[index]);

            void setColour(HitObject hitObject, Color4 colour)
            {
                colours[hitObject] = colour;

                foreach (var nested in hitObject.NestedHitObjects)
                    setColour(nested, colour);
            }
        }

        /// <summary>
        /// Which of the <see cref="COLOURS"/> each object has: the first that nothing it overlaps has already.
        /// </summary>
        /// <param name="objects">The beatmap's top-level objects, by start time.</param>
        public static int[] ColoursFor(IReadOnlyList<OsuHitObject> objects)
        {
            int[] result = new int[objects.Count];
            var onScreen = new List<(int index, double end, Vector2[] points)>();

            for (int i = 0; i < objects.Count; i++)
            {
                if (objects[i] is Spinner)
                    continue;

                double appears = objects[i].StartTime - objects[i].TimePreempt;
                onScreen.RemoveAll(o => o.end + stays_after_end <= appears);

                var points = pointsOf(objects[i]);

                // In the order they came.
                var overlapped = onScreen.Where(o => overlap(o.points, points, objects[i].Radius + objects[o.index].Radius)).Select(o => result[o.index]).ToList();

                int free = Enumerable.Range(0, COLOURS.Count).FirstOrDefault(c => !overlapped.Contains(c), -1);

                // With more at once than there are colours, share with the one that's gone the soonest.
                result[i] = free >= 0 ? free : Enumerable.Range(0, COLOURS.Count).MinBy(c => overlapped.LastIndexOf(c));

                onScreen.Add((i, objects[i].GetEndTime(), points));
            }

            return result;
        }

        private static bool overlap(Vector2[] first, Vector2[] second, double distance)
            => first.Any(a => second.Any(b => (a - b).LengthSquared < distance * distance));

        /// <summary>
        /// Where the middle of an object's circle is, and for a slider everywhere along it, closely enough for nothing to fit between.
        /// </summary>
        private static Vector2[] pointsOf(OsuHitObject hitObject)
        {
            if (hitObject is not Slider slider)
                return new[] { hitObject.StackedPosition };

            int steps = Math.Max(1, (int)Math.Ceiling(slider.Path.Distance / (slider.Radius / 2)));

            return Enumerable.Range(0, steps + 1).Select(i => slider.StackedPosition + slider.Path.PositionAt(i / (double)steps)).ToArray();
        }

        public void ApplyToDrawableHitObject(DrawableHitObject drawable)
        {
            // Every update, as the game sets the skin's colour again whenever an object is used or the skin changes.
            drawable.OnUpdate += _ =>
            {
                if (drawable.HitObject == null || !colours.TryGetValue(drawable.HitObject, out var colour))
                    return;

                drawable.AccentColour.Value = colour;

                if (drawable is not DrawableSlider slider || slider.SliderBody == null)
                    return;

                // Skins and beatmaps can have a colour of their own for all sliders.
                slider.SliderBody.AccentColour = colour.Opacity(slider.SliderBody.AccentColour.A);

                if (slider.SliderBody is LegacySliderBody)
                    slider.SliderBody.BorderColour = Color4.White;
            };
        }
    }
}
