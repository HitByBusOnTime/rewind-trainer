// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Rulesets.Judgements;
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

        [SettingSource("Rewind on clicks that hit nothing", "A click next to everything counts as a miss, and so does a second one on the same circle or slider. Clicks for a spinner are fine.")]
        public BindableBool RewindOnStrayPresses { get; } = new BindableBool(true);

        protected override bool CountStrayPresses => RewindOnStrayPresses.Value;

        /// <summary>
        /// How long before and after a spinner a click is still for that, in real time: a button can be down before it starts, and it takes a moment to notice that it's done.
        /// </summary>
        private const double spinner_window = 250;

        protected override bool IsFor(OsuAction action, double time, HitObject hitObject, JudgementResult? result)
            => hitObject is Spinner && time >= hitObject.StartTime - spinner_window * RealTime && time <= hitObject.GetEndTime() + spinner_window * RealTime;

        protected override bool IsSpinner(HitObject hitObject) => hitObject is Spinner;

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
