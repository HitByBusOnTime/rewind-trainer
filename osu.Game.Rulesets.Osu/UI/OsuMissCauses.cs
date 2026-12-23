// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Input;
using osu.Framework.Input.StateChanges;
using osu.Framework.Platform;
using osu.Game.Input;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Judgements;
using osu.Game.Rulesets.Osu.Mods;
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

        [Resolved]
        private GameHost host { get; set; } = null!;

        [Resolved]
        private Storage? storage { get; set; }

        [Resolved]
        private AimAutoAdjust? autoAdjust { get; set; }

        /// <summary>
        /// The clicks for circles since the last <see cref="saveAim"/>, for <see cref="AimAutoAdjust"/>, and the settings they were made with.
        /// </summary>
        private readonly List<AimClick> aim = new List<AimClick>();

        private AimSettings? aimedWith;

        protected override void OnNewResult(JudgementResult result)
        {
            base.OnNewResult(result);

            if (result.HitObject is not HitCircle circle || !IsPressedFor(circle) || !movesCursor)
                return;

            Vector2? clicked = result.IsHit ? (result as OsuHitCircleJudgementResult)?.CursorPositionAtHit
                : causeAt(circle, result) == AIM && MarkOf(result)?.Aim is AimMiss miss ? miss.Clicked
                : null;

            if (clicked == null)
                return;

            var screen = host.Window?.ClientSize ?? new Size(1366, 768);
            Vector2 middle = new Vector2(screen.Width, screen.Height) / 2;
            float unit = (PointerOnScreen(new Vector2(OsuPlayfield.BASE_SIZE.X, 0), 0) - PointerOnScreen(Vector2.Zero, 0)).Length / OsuPlayfield.BASE_SIZE.X;

            // As it is now, as it can be changed in the middle of a play.
            var settings = AimSettings.Now(host, byPen, unit);

            if (settings == null)
                return;

            if (aimedWith?.SameAs(settings) == false)
                saveAim();

            aimedWith = settings;

            Vector2 onScreen(Vector2 inPlayfield) => (PointerOnScreen(inPlayfield, 0) - middle) / unit;
            aim.Add(new AimClick(onScreen(circle.StackedPosition), onScreen(clicked.Value), onScreen(comingFrom(circle)), (float)circle.Radius));
        }

        /// <summary>
        /// Whether the player moves the cursor over circles that stay where they are.
        /// </summary>
        private bool movesCursor => !ruleset.HasReplayLoaded.Value
                                    && !ruleset.Mods.Any(m => m is ModAutoplay or ModRelax or OsuModAutopilot or OsuModMagnetised or OsuModRepel or OsuModWiggle or OsuModTransform or OsuModTouchDevice);

        private bool byPen
        {
            get
            {
                // Only the outermost of them hears from the device itself.
                IInput? source = null;

                for (Drawable? d = ruleset; d != null; d = d.Parent)
                {
                    if (d is InputManager input)
                        source = input.CurrentState.Mouse.LastSource ?? source;
                }

                return source is MousePositionAbsoluteInputFromPen or MousePositionRelativeInputFromPen or MouseButtonInputFromPen;
            }
        }

        private void saveAim()
        {
            if (aim.Count > 0 && aimedWith != null && storage != null)
            {
                AimRecord.Write(storage, aimedWith, aim);
                autoAdjust?.PlayRecorded(aimedWith);
            }

            aim.Clear();
        }

        protected override void Dispose(bool isDisposing)
        {
            saveAim();
            base.Dispose(isDisposing);
        }

        protected override bool Counts(OsuAction action) => action is OsuAction.LeftButton or OsuAction.RightButton;

        protected override Vector2 PositionOf(Vector2 screenSpacePosition) => ruleset.Playfield.ScreenSpaceToGamefield(screenSpacePosition);

        // The ends of a slider are circles too, but they're followed, not clicked.
        protected override bool IsPressedFor(HitObject hitObject) => hitObject is HitCircle and not SliderEndCircle;

        public override Vector2? Pointer => PositionOf(ruleset.KeyBindingInputManager.CurrentState.Mouse.Position);

        public override Vector2 PointerOnScreen(Vector2 pointer, double time) => ruleset.Playfield.GamefieldToScreenSpace(pointer);

        public override (Vector2 at, float radius)? CircleOnScreen(HitObject note)
        {
            if (note is not HitCircle circle)
                return null;

            Vector2 at = PointerOnScreen(circle.StackedPosition, 0);
            return (at, (PointerOnScreen(circle.StackedPosition + new Vector2((float)circle.Radius, 0), 0) - at).Length);
        }

        public override (bool over, float most, double fade) AnotherNoteOver(MissMark mark, double noteTime)
        {
            var objects = ruleset.Beatmap.HitObjects;
            starts ??= objects.Select(o => o.StartTime).ToArray();

            int own = Array.BinarySearch(starts, noteTime + 1);
            own = own < 0 ? ~own - 1 : own;

            if (own < 0 || objects[own] is not OsuHitObject itsNote)
                return (false, 0, 1);

            // Half as long as circles take to fade in on this map, so it's well on its way as the other one shows.
            double fade = Math.Max(1, itsNote.TimeFadeIn / 2);
            double untilItsNote = itsNote.StartTime - itsNote.TimePreempt - Time.Current;
            return (untilItsNote > 0 && anotherNoteOver(mark, noteTime), (float)Math.Clamp(untilItsNote / fade, 0, 1), fade);
        }

        private bool anotherNoteOver(MissMark mark, double noteTime)
        {
            foreach (var drawable in ruleset.Playfield.HitObjectContainer.AliveObjects)
            {
                if (drawable.HitObject is not OsuHitObject note || note is Spinner)
                    continue;

                double end = note.GetEndTime();

                // Its own, also when a part of a slider was missed.
                if (noteTime >= note.StartTime - 1 && noteTime <= end + 1)
                    continue;

                // Still to be clicked, or a slider that's being followed.
                bool clicked = (drawable is DrawableSlider slider ? slider.HeadCircle : drawable).Judged;

                if (clicked && Time.Current >= end)
                    continue;

                Vector2 at = clicked && note is Slider followed ? ballAt(followed, Time.Current) : note.StackedPosition;
                Vector2 edge = PointerOnScreen(at + new Vector2((float)note.Radius, 0), 0);
                at = PointerOnScreen(at, 0);

                if ((clicked && note is not Slider) || (at - mark.Target).Length >= mark.Radius + (edge - at).Length)
                    continue;

                return true;
            }

            return false;
        }

        public override MissMark? MarkOfNotPressed(JudgementResult result)
        {
            if (result.HitObject is not HitCircle circle)
                return null;

            var (target, radius) = CircleOnScreen(circle)!.Value;
            return new MissMark(target, radius, target) { NotPressed = true };
        }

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
            double elsewhereAt = 0;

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
                        elsewhereAt = press.Time;
                    }
                }
                else if (onIt)
                    onItOutOfTime = true;
            }

            if (elsewhereInTime && !onItInTime)
            {
                remember(result, new AimMiss(elsewhere, circle.StackedPosition, (float)circle.Radius, comingFrom(circle)), false, elsewhereAt);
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

        private void remember(JudgementResult result, AimMiss miss, bool slider, double? pressedAt = null)
        {
            var toScreen = ruleset.Playfield.GamefieldToScreenSpace;
            Vector2 target = toScreen(miss.Target);
            float radius = (toScreen(miss.Target + new Vector2(miss.Radius, 0)) - target).Length;

            lastMark = (result, new MissMark(target, radius, toScreen(miss.Clicked)) { Aim = miss, Slider = slider, PressedAt = pressedAt });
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

            // The ring alone, as big as the follow circle, said nothing about what happened (2026-12-21). It's the ball now, on the whole slider from its start: a piece of the
            // way with a ring in the middle of it didn't look like a slider (2026-12-22: "why its not the circle where the slider begins").
            if (lastMark is { } last && last.result == result)
            {
                var toScreen = ruleset.Playfield.GamefieldToScreenSpace;
                float circle = (toScreen(ball + new Vector2((float)slider.Radius, 0)) - toScreen(ball)).Length;
                var path = Enumerable.Range(0, 49).Select(i => toScreen(slider.StackedPosition + slider.Path.PositionAt(i / 48.0))).ToArray();

                lastMark = (result, last.mark with { Radius = circle, FollowRadius = last.mark.Radius, BallPath = path });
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
