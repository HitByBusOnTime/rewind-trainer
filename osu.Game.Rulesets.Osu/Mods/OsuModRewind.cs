// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Framework.Testing;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Osu.Mods
{
    public abstract class OsuModRewind : ModRewind<OsuHitObject, OsuAction>
    {
        public override Type[] IncompatibleMods => base.IncompatibleMods.Append(typeof(OsuModAutopilot)).ToArray();

        // Moving the cursor and smoke are fine; only clicks could hit something.
        protected override bool IgnoreDuringRewind(OsuAction action) => action is OsuAction.LeftButton or OsuAction.RightButton;

        protected override (Vector2 centre, float radius)? PlaceOf(HitObject hitObject, DrawableRuleset<OsuHitObject> drawableRuleset)
        {
            if (hitObject is not OsuHitObject osuObject || hitObject is Spinner)
                return null;

            Vector2 centre = drawableRuleset.Playfield.ToScreenSpace(osuObject.StackedPosition);
            return (centre, (drawableRuleset.Playfield.ToScreenSpace(osuObject.StackedPosition + new Vector2((float)osuObject.Radius, 0)) - centre).Length);
        }

        // Getting to a circle in time is what's hard: the player it was measured on missed by how fast the cursor had to move, much more than by how many circles there were.
        protected override double EffortOf(HitObject hitObject, HitObject? previous)
        {
            double distance = hitObject is OsuHitObject to && previous is OsuHitObject from && hitObject is not Spinner && previous is not Spinner
                ? (to.Position - from.Position).Length / (2 * to.Radius)
                : 0;

            return EffortOfReaching(distance, hitObject, previous);
        }

        // After clicking the orange circle to resume, the game waits to ignore that click in gameplay, so it has to arrive.
        protected override bool LetPressThrough(DrawableRuleset<OsuHitObject> drawableRuleset)
            => drawableRuleset.Playfield.ChildrenOfType<OsuResumeOverlay.OsuResumeOverlayInputBlocker>().Any(b => b.BlockNextPress);
    }
}
