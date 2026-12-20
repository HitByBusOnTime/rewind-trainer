// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Osu.UI
{
    /// <summary>
    /// Rewind Trainer: why circles, sliders and spinners are missed in osu! (see <see cref="MissCauses"/>).
    /// A circle clicked with the cursor on it but outside its hit window is timing; clicked in time with the cursor elsewhere is aim; not clicked at all is none.
    /// A slider broken by leaving it is aim, by letting go timing; a spinner not spun out is spin.
    /// </summary>
    public partial class OsuMissCauses : MissCauses<OsuAction>
    {
        private readonly DrawableOsuRuleset ruleset;

        public OsuMissCauses(DrawableOsuRuleset ruleset)
            : base(ruleset)
        {
            this.ruleset = ruleset;
        }

        protected override bool Counts(OsuAction action) => action is OsuAction.LeftButton or OsuAction.RightButton;

        protected override Vector2 PositionOf(Vector2 screenSpacePosition) => ruleset.Playfield.ScreenSpaceToGamefield(screenSpacePosition);

        // The ends of a slider are circles too, but they're followed, not clicked.
        protected override bool IsPressedFor(HitObject hitObject) => hitObject is HitCircle and not SliderEndCircle;

        public override string? CauseOf(JudgementResult result)
        {
            switch (result.HitObject)
            {
                case Spinner:
                case SpinnerTick:
                    return SPIN;

                case SliderEndCircle:
                case SliderTick:
                case Slider:
                    return result.IsHit || !anyHeld() ? TIMING : AIM;

                case HitCircle circle:
                    return result.IsHit ? TIMING : causeAt(circle, result);

                default:
                    return null;
            }
        }

        private string causeAt(HitCircle circle, JudgementResult result)
        {
            double start = circle.StartTime;
            double hit = HitWindowOf(circle);

            // Clicked on it too early: the game takes that click and misses it there and then.
            if (result.TimeOffset < -hit)
                return TIMING;

            double now = Time.Current;
            double earliest = start - MissWindowOf(circle);
            bool onItInTime = false, elsewhereInTime = false, onItOutOfTime = false;

            for (int ago = 0; ago < PressCount; ago++)
            {
                ref var press = ref PressAt(ago);

                if (press.Time < earliest)
                    break;

                // A click that hit another circle was for that one.
                if (press.Used || press.Time > now)
                    continue;

                bool onIt = isOn(circle, press.Position);

                if (Math.Abs(press.Time - start) <= hit)
                {
                    if (onIt)
                        onItInTime = true;
                    else
                        elsewhereInTime = true;
                }
                else if (onIt)
                    onItOutOfTime = true;
            }

            if (elsewhereInTime && !onItInTime)
                return AIM;

            if (onItInTime || onItOutOfTime)
                return TIMING;

            // The cursor is on it as its time to be hit runs out: the click comes too late.
            if (isOn(circle, PositionOf(ruleset.KeyBindingInputManager.CurrentState.Mouse.Position)))
                return TIMING;

            return NONE;
        }

        private static bool isOn(OsuHitObject hitObject, Vector2 position) => Vector2.Distance(position, hitObject.StackedPosition) <= hitObject.Radius;

        private bool anyHeld()
        {
            foreach (var action in ruleset.KeyBindingInputManager.PressedActions)
            {
                if (Counts(action))
                    return true;
            }

            return false;
        }
    }
}
