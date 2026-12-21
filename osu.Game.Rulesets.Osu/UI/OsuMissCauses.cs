// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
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
                    if (result.IsHit || !anyHeld())
                        return TIMING;

                    rememberSliderLeft(result);
                    return AIM;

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
            Vector2 elsewhere = default;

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
                    else if (!elsewhereInTime)
                    {
                        // The latest of them, as it's looked at from the latest back.
                        elsewhereInTime = true;
                        elsewhere = press.Position;
                    }
                }
                else if (onIt)
                    onItOutOfTime = true;
            }

            if (elsewhereInTime && !onItInTime)
            {
                remember(result, new AimMiss(elsewhere, circle.StackedPosition, (float)circle.Radius, comingFrom(circle)), false);
                return AIM;
            }

            if (onItInTime || onItOutOfTime)
                return TIMING;

            // The cursor is on it as its time to be hit runs out: the click comes too late.
            if (isOn(circle, PositionOf(ruleset.KeyBindingInputManager.CurrentState.Mouse.Position)))
                return TIMING;

            return NONE;
        }

        private (JudgementResult result, MissMark mark)? lastMark;

        public override MissMark? MarkOf(JudgementResult result) => lastMark is { } last && last.result == result ? last.mark : null;

        private void remember(JudgementResult result, AimMiss miss, bool slider)
        {
            var toScreen = ruleset.Playfield.GamefieldToScreenSpace;
            Vector2 target = toScreen(miss.Target);
            float radius = (toScreen(miss.Target + new Vector2(miss.Radius, 0)) - target).Length;

            lastMark = (result, new MissMark(target, radius, toScreen(miss.Clicked)) { Aim = miss, Slider = slider });
        }

        /// <summary>
        /// A slider let go of by leaving it with a button held: where the ball was and where the cursor was, the way being the ball's (behind it is short, ahead past).
        /// </summary>
        private void rememberSliderLeft(JudgementResult result)
        {
            if (sliderOf(result.HitObject) is not Slider slider)
                return;

            double time = Math.Clamp(Time.Current, slider.StartTime, slider.EndTime);
            Vector2 ball = ballAt(slider, time);
            float follow = (float)slider.Radius * DrawableSliderBall.FOLLOW_AREA;

            // Where the ball came from, a little before; further back if it barely moved.
            Vector2 way = Vector2.Zero;

            foreach (double back in new[] { 60.0, 250.0 })
            {
                Vector2 moved = ball - ballAt(slider, Math.Max(slider.StartTime, time - back));

                if (moved.Length > 1)
                {
                    way = Vector2.Normalize(moved);
                    break;
                }
            }

            Vector2 cursor = PositionOf(ruleset.KeyBindingInputManager.CurrentState.Mouse.Position);
            remember(result, new AimMiss(cursor, ball, follow, ball - way * follow * 2), true);

            // The ring alone, as big as the follow circle, said nothing about what happened (2026-12-21). It's the ball now, with the way the ball went:
            // a third of a second before, as long as there's the slider, and a little after. Whether the cursor fell behind, went ahead or cut the curve shows against it.
            if (lastMark is { } last && last.result == result)
            {
                var toScreen = ruleset.Playfield.GamefieldToScreenSpace;
                double from = Math.Max(slider.StartTime, time - 330), to = Math.Min(slider.EndTime, time + 150);
                float circle = (toScreen(ball + new Vector2((float)slider.Radius, 0)) - toScreen(ball)).Length;
                var path = Enumerable.Range(0, 25).Select(i => toScreen(ballAt(slider, from + (to - from) * i / 24))).ToArray();

                lastMark = (result, last.mark with { Radius = circle, BallPath = path });
            }
        }

        private static Vector2 ballAt(Slider slider, double time) => slider.StackedPositionAt(slider.Duration > 0 ? Math.Clamp((time - slider.StartTime) / slider.Duration, 0, 1) : 0);

        private Slider? sliderOf(HitObject hitObject)
        {
            if (hitObject is Slider slider)
                return slider;

            var objects = ruleset.Beatmap.HitObjects;
            starts ??= objects.Select(o => o.StartTime).ToArray();

            int at = Array.BinarySearch(starts, hitObject.StartTime + 0.5);
            if (at < 0)
                at = ~at;

            // Objects can start while a slider still goes on: look back a few.
            for (int i = at - 1; i >= 0 && i >= at - 8; i--)
            {
                if (objects[i] is Slider s && s.NestedHitObjects.Contains(hitObject))
                    return s;
            }

            return null;
        }

        private double[]? starts;

        /// <summary>
        /// Where the cursor comes from to a circle: the end of the object before it (a slider's head counts as its slider).
        /// </summary>
        private Vector2 comingFrom(HitCircle circle)
        {
            var objects = ruleset.Beatmap.HitObjects;
            starts ??= objects.Select(o => o.StartTime).ToArray();

            // The circle's own object (a slider for its head) is the first that starts at its time; the one before that is where the cursor comes from.
            int own = Array.BinarySearch(starts, circle.StartTime - 0.5);
            if (own < 0)
                own = ~own;

            int before = own - 1;

            while (before >= 0 && objects[before] is Spinner)
                before--;

            return before >= 0 ? objects[before].StackedEndPosition : circle.StackedPosition;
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
