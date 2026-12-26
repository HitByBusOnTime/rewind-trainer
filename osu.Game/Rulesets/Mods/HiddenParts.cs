// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using osu.Framework.Graphics;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Plays some parts of a Practice map with the ruleset's own mod Hidden (<see cref="PracticePart.Hidden"/>), and the rest as they are. It isn't one of the player's mods, so the score doesn't
    /// have it.
    /// </summary>
    /// <remarks>
    /// The first note of a part, and the first one after a rewind, is shown as without it: there's nothing to go by yet for where and when it comes
    /// (2026-12-16: "it rewinds so fast i cant even see where should i even start clicking"). In mania what's hidden is a piece of the lanes, not each note, so they're hidden there too,
    /// but only once they're near.
    /// </remarks>
    public partial class HiddenParts : Component
    {
        private readonly ModHidden mod;
        private readonly Playfield playfield;

        /// <summary>
        /// Where it's hidden: from the music before a part's first note on, until its last note is over.
        /// </summary>
        private readonly (double from, double until, HitObject first)[] parts;

        /// <summary>
        /// The first note after the last rewind.
        /// </summary>
        private HitObject? startsAgainAt;

        private HiddenParts(ModHidden mod, IBeatmap beatmap, Playfield playfield)
        {
            this.mod = mod;
            this.playfield = playfield;

            parts = beatmap.PracticeParts.Where(p => p.Hidden == true)
                           .Select(p => (part: p, objects: beatmap.HitObjects.Where(o => p.Contains(o.StartTime)).ToList())).Where(p => p.objects.Count > 0)
                           .Select(p => (PartSign.StartOf(beatmap, p.part), p.objects.Max(o => o.GetEndTime()), p.objects.MinBy(o => o.StartTime)!)).ToArray();

            mod.IsFor = isHidden;
            mod.IsThereAt = isThereAt;
        }

        /// <summary>
        /// Call before anything is made of the map's objects.
        /// </summary>
        /// <returns>Null if there's no part for it, or it doesn't go with the player's mods.</returns>
        public static HiddenParts? For<TObject>(DrawableRuleset<TObject> drawableRuleset)
            where TObject : HitObject
        {
            if (ModFor(drawableRuleset.Ruleset, drawableRuleset.Beatmap, drawableRuleset.Mods) is not ModHidden mod)
                return null;

            var result = new HiddenParts(mod, drawableRuleset.Beatmap, drawableRuleset.Playfield);

            mod.ApplyToBeatmap(drawableRuleset.Beatmap);
            (mod as IApplicableToDrawableRuleset<TObject>)?.ApplyToDrawableRuleset(drawableRuleset);
            return result;
        }

        /// <summary>
        /// What some parts of a map are played with, or null if there are none or it doesn't go with the player's mods.
        /// </summary>
        public static ModHidden? ModFor(Ruleset ruleset, IBeatmap beatmap, IReadOnlyList<Mod> mods)
            => beatmap.PracticeParts.Any(p => p.Hidden == true) && ruleset.CreateModFromAcronym("HD") is ModHidden mod
               && !mods.Any(m => m is ModHidden || m.IncompatibleMods.Any(t => t.IsInstanceOfType(mod)) || mod.IncompatibleMods.Any(t => t.IsInstanceOfType(m)))
                ? mod
                : null;

        public void ApplyTo(DrawableHitObject drawable) => mod.ApplyToDrawableHitObject(drawable);

        /// <summary>
        /// Call when a rewind lands.
        /// </summary>
        /// <param name="first">The first note that's played again.</param>
        public void StartsAgainAt(HitObject? first)
        {
            if (first == startsAgainAt)
                return;

            var before = startsAgainAt;
            startsAgainAt = first;

            // What went wrong and what comes into sight from here on is shown anew anyway, but not what's in sight already.
            foreach (var drawable in playfield.HitObjectContainer.AliveObjects.Where(d => d.HitObject == first || d.HitObject == before).ToList())
            {
                foreach (var nested in drawable.NestedHitObjects)
                    nested.RefreshStateTransforms();

                drawable.RefreshStateTransforms();
            }
        }

        private bool isHidden(HitObject hitObject)
        {
            // Spinners have nothing to know by heart.
            if (hitObject is IHasDuration and not IHasPath)
                return false;

            foreach (var part in parts)
            {
                if (hitObject.StartTime >= part.first.StartTime - 1 && hitObject.StartTime <= part.until + 1)
                    return !isOf(part.first, hitObject) && (startsAgainAt == null || !isOf(startsAgainAt, hitObject));
            }

            return false;
        }

        /// <summary>
        /// Whether something is an object or in it, like a slider's head.
        /// </summary>
        private static bool isOf(HitObject whole, HitObject hitObject) => hitObject.StartTime >= whole.StartTime - 1 && hitObject.StartTime <= whole.GetEndTime() + 1;

        private bool isThereAt(double time) => parts.Any(p => time >= p.from && time <= p.until);

        protected override void Update()
        {
            base.Update();
            (mod as IUpdatableByPlayfield)?.Update(playfield);
        }
    }
}
