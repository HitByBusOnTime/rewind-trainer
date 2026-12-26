// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Input;
using osu.Framework.Input.Events;
using osu.Framework.Input.StateChanges;
using osu.Framework.Logging;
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
    /// A slider broken by leaving it is aim, by letting go timing; a spinner not spun out is spin. A circle missed because the next one was clicked first is none.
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

        public override (HitObject before, Vector2 from, float area, Vector2 to, float radius)? JumpTo(double noteTime)
        {
            var objects = ruleset.Beatmap.HitObjects;
            starts ??= objects.Select(o => o.StartTime).ToArray();

            int own = Array.BinarySearch(starts, noteTime - 0.5);
            own = own < 0 ? ~own : own;

            if (own < 1 || own >= objects.Count || Math.Abs(starts[own] - noteTime) > 1)
                return null;

            OsuHitObject note = objects[own], before = objects[own - 1];
            float radius = (float)note.Radius;

            // Circles that touch don't have to be left.
            if (note is Spinner || before is Spinner || Vector2.Distance(before.StackedEndPosition, note.StackedPosition) < 2 * radius)
                return null;

            // A slider is followed from further away.
            return (before, before.StackedEndPosition, before is Slider ? radius * DrawableSliderBall.FOLLOW_AREA : radius, note.StackedPosition, radius);
        }

        public override (Vector2 at, float radius)? EndOnScreen(HitObject note)
        {
            if (note is not OsuHitObject circle)
                return null;

            Vector2 at = PointerOnScreen(circle.StackedEndPosition, 0);
            return (at, (PointerOnScreen(circle.StackedEndPosition + new Vector2((float)circle.Radius, 0), 0) - at).Length);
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
                // What has faded out with Hidden covers nothing.
                if (drawable.HitObject is not OsuHitObject note || note is Spinner || drawable.Alpha == 0)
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

            // Relax clicks by itself as soon as the cursor is there.
            return new MissMark(target, radius, target) { NotPressed = true, Reason = relax ? "not reached" : null, Note = circle };
        }

        public override MissMark Moved(MissMark mark, NotesMoved moved)
        {
            // Spinners stay in the middle.
            if (moved.Way is not MovedWay way || (mark.Note == null && mark.PressedAt == null))
                return mark;

            // A click for nothing was somewhere on the way from one note to another.
            Vector2 now(Vector2 onScreen)
            {
                Vector2 at = PositionOf(onScreen);
                return PointerOnScreen(mark.Note is HitObject note ? way.Near(note, at) : way.At(mark.PressedAt!.Value, at), 0);
            }

            return mark with
            {
                Target = now(mark.Target),
                Pressed = now(mark.Pressed),
                Missed = mark.Missed is var (missed, radius) ? (now(missed), radius) : null,
                BallPath = mark.BallPath?.Select(now).ToArray(),
                HeldPath = mark.HeldPath?.Select(now).ToArray(),
            };
        }

        private bool relax => ruleset.Mods.Any(m => m is ModRelax);

        public override string? CauseOf(JudgementResult result)
        {
            // The same note has the same result again after a rewind.
            lastMark = null;

            switch (result.HitObject)
            {
                case Spinner:
                case SpinnerTick:
                    return SPIN;

                case SliderEndCircle:
                case SliderTick:
                case Slider:
                    if (result.IsHit)
                        return TIMING;

                    // It can also be let go of with the other button still down from before, which doesn't count for this slider.
                    bool letGo = !relax && (!anyHeld() || isFollowing(result.HitObject));
                    rememberSlider(result, letGo);
                    return letGo ? TIMING : AIM;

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

            double now = Time.Current;

            // Clicked on it too early: the game takes that click and misses it there and then.
            if (result.TimeOffset < -hit)
            {
                rememberClick(circle, result, now, cursor);
                return TIMING;
            }

            // Missed before its time ran out: the next one was clicked, and the game misses all before that. A click nearer to the time of this one was meant for it, and
            // went to the wrong place (below), also if the cursor took until now to get there.
            if (clickedFor?.note != circle && result.TimeOffset <= hit && now - start > nextStart(start) - now)
            {
                var place = onScreen(circle, cursor);
                lastMark = (result, place with { Reason = "skipped" });
                return NONE;
            }

            double earliest = start - MissWindowOf(circle);
            bool onItInTime = false, elsewhereInTime = false, onItOutOfTime = false;
            Vector2 elsewhere = default, onItAt = default;
            double elsewhereAt = 0, onItTime = double.NaN;

            for (int ago = 0; ago < PressCount; ago++)
            {
                ref var press = ref PressAt(ago);

                if (press.Time < earliest)
                    break;

                // A click that hit another circle was for that one.
                if (press.Used || press.Time > now)
                    continue;

                bool onIt = isOn(circle, press.Position);

                if (onIt && (double.IsNaN(onItTime) || Math.Abs(press.Time - start) < Math.Abs(onItTime - start)))
                {
                    onItTime = press.Time;
                    onItAt = press.Position;
                }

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
                remember(result, aimAt(circle, elsewhere), false, elsewhereAt);
                return AIM;
            }

            // The game didn't take that click: the circle before this one still had to be clicked.
            if (onItInTime || onItOutOfTime)
            {
                rememberClick(circle, result, onItTime, onItAt);
                return TIMING;
            }

            // The cursor is on it as its time to be hit runs out: the click comes too late.
            if (!relax && isOn(circle, cursor))
            {
                lastMark = (result, onScreen(circle, cursor) with { Reason = "not clicked in time", OnIt = true });
                return TIMING;
            }

            return NONE;
        }

        private Vector2 cursor => PositionOf(ruleset.KeyBindingInputManager.CurrentState.Mouse.Position);

        /// <summary>
        /// When the first object after a time is, or never.
        /// </summary>
        private double nextStart(double time)
        {
            starts ??= ruleset.Beatmap.HitObjects.Select(o => o.StartTime).ToArray();

            int next = Array.BinarySearch(starts, time + 1);
            next = next < 0 ? ~next : next;
            return next < starts.Length ? starts[next] : double.PositiveInfinity;
        }

        /// <summary>
        /// A circle, and where the cursor was.
        /// </summary>
        private MissMark onScreen(HitCircle circle, Vector2 at)
        {
            var (target, radius) = CircleOnScreen(circle)!.Value;
            return new MissMark(target, radius, PointerOnScreen(at, 0)) { Note = circle };
        }

        private void rememberClick(HitCircle circle, JudgementResult result, double time, Vector2 at) => lastMark = (result, markOfClick(circle, time, at));

        /// <summary>
        /// A click on a circle that came too early or too late. Too early shows how big the closing ring still was, as that's what tells the time in osu!.
        /// </summary>
        private MissMark markOfClick(HitCircle circle, double time, Vector2 at)
        {
            var mark = onScreen(circle, at);
            double early = circle.StartTime - time;

            return mark with
            {
                OffBy = -early,
                OnIt = true,
                PressedAt = time,
                // It closes from four times the size of the circle.
                ClosingRadius = early > 0 && !ruleset.Mods.Any(m => m is IHidesApproachCircles or IRequiresApproachCircles)
                    ? mark.Radius * (1 + 3 * (float)Math.Min(1, early / circle.TimePreempt))
                    : null,
            };
        }

        /// <summary>
        /// Also a second one on the same circle and the other button on a slider that's held (2026-12-24: "i press x and z ... and it dosent count as a miss"). At first those were
        /// fine, as they aren't outside of anything: the player had 19 of them in 640 notes, and nothing told them.
        /// </summary>
        public override bool ClickedForNothing
        {
            get
            {
                if (PressCount == 0 || PressAt(0).Used || relax)
                    return false;

                double time = PressAt(0).Time;
                Vector2 at = PressAt(0).Position;

                // In time on a circle, but one before it still has to be clicked, so the game didn't take it. Whichever of them is missed for that says more.
                if (circlesSeen().Any(c => Math.Abs(c.HitObject.StartTime - time) <= HitWindowOf(c.HitObject) && isClickedOn(c, at)))
                    return false;

                // A slider can be held on with the other button.
                return otherButtonDown
                       || !ruleset.Playfield.HitObjectContainer.AliveObjects.Select(d => d.HitObject).OfType<Slider>()
                                  .Any(s => time >= s.StartTime && time <= s.EndTime && Vector2.Distance(at, ballAt(s, time)) <= s.Radius * DrawableSliderBall.FOLLOW_AREA);
            }
        }

        /// <summary>
        /// Whether the other button was down already at the last click.
        /// </summary>
        private bool otherButtonDown;

        /// <summary>
        /// Whether a click was on a circle that can still be hit.
        /// </summary>
        private bool isClickedOn(DrawableHitCircle circle, Vector2 at) => !circle.Judged && circle.HitArea.ReceivePositionalInputAt(PointerOnScreen(at, 0));

        private IEnumerable<DrawableHitCircle> circlesSeen()
        {
            foreach (var drawable in ruleset.Playfield.HitObjectContainer.AliveObjects)
            {
                if (drawable is DrawableHitCircle circle)
                    yield return circle;
                else if (drawable is DrawableSlider { HeadCircle: DrawableSliderHead head })
                    yield return head;
            }
        }

        /// <summary>
        /// The circle that a click next to it was in time for, and when that was. It can't be hit any more, and is missed once it's known what was wrong.
        /// </summary>
        private (DrawableHitCircle drawable, HitCircle note, double at)? clickedFor;

        public override bool MissClickedFor()
        {
            double time = PressAt(0).Time;

            if (meantFor(time) is not { HitObject: HitCircle note } circle || note is SliderHeadCircle { ClassicSliderBehaviour: true })
                return false;

            clickedFor = (circle, note, time);
            Logger.Log($"[click] at {time:N0}, next to the circle at {note.StartTime:N0}: it can't be hit any more");

            // Short of it, the cursor may still get there: whether it does tells if the click or the cursor was too soon or too late.
            if (aimAt(note, PressAt(0).Position).Kind != AimMiss.SHORT)
                missNow();

            return true;
        }

        /// <summary>
        /// The circle a click at a time was meant for: the one nearest to it that can be hit then. None if it's nearer to when another one was hit, as with both buttons on one circle: then it's one
        /// click too many there, and says nothing about the next one.
        /// </summary>
        private DrawableHitCircle? meantFor(double time)
        {
            var nearest = circlesSeen().Where(c => c.Judged ? c.Result.IsHit : Math.Abs(c.HitObject.StartTime - time) <= HitWindowOf(c.HitObject))
                                       .MinBy(c => Math.Abs((c.Judged ? c.Result.TimeAbsolute : c.HitObject.StartTime) - time));

            return nearest?.Judged == true ? null : nearest;
        }

        private void missNow()
        {
            if (clickedFor is not var (drawable, note, _))
                return;

            // Another one can use it by now, and it can have been missed by itself.
            if (drawable.HitObject == note && !drawable.Judged)
                drawable.MissForcefully();

            clickedFor = null;
        }

        public override bool OnPressed(KeyBindingPressEvent<OsuAction> e)
        {
            // Another try at it doesn't count.
            if (!e.Repeat && Counts(e.Action))
            {
                missNow();
                otherButtonDown = ruleset.KeyBindingInputManager.PressedActions.Any(a => a != e.Action && Counts(a));
            }

            return base.OnPressed(e);
        }

        protected override void Update()
        {
            base.Update();

            if (clickedFor is not var (_, note, at) || Time.Elapsed == 0)
                return;

            // Another mistake may have taken the game back before the click.
            if (Time.Current < at)
                clickedFor = null;
            else if (isOn(note, cursor) || Time.Current > note.StartTime + HitWindowOf(note))
                missNow();
        }

        public override MissMark? MarkOfStrayPress(int lane, double time)
        {
            Vector2 at = PressAt(0).Position;

            // Only the start of a slider that isn't missed by itself.
            if (meantFor(time)?.HitObject is HitCircle circle)
                return onScreen(circle, at) with { Aim = aimAt(circle, at), PressedAt = time, NoteTime = circle.StartTime };

            // On one that can't be hit yet.
            if (circlesSeen().Where(c => c.HitObject.StartTime > time && isClickedOn(c, at)).MinBy(c => c.HitObject.StartTime)?.HitObject is HitCircle later)
                return markOfClick(later, time, at) with { NoteTime = later.StartTime };

            Vector2 place = PointerOnScreen(at, 0);
            return new MissMark(place, 0, place) { NothingThere = true, Reason = "extra click", PressedAt = time };
        }

        private AimMiss aimAt(HitCircle circle, Vector2 clicked) => new AimMiss(clicked, circle.StackedPosition, (float)circle.Radius, comingFrom(circle));

        private (JudgementResult result, MissMark mark)? lastMark;

        public override MissMark? MarkOf(JudgementResult result)
        {
            if (result.HitObject is Spinner && result is OsuSpinnerJudgementResult spinner)
            {
                Vector2 middle = PointerOnScreen(OsuPlayfield.BASE_SIZE / 2, 0);
                float size = (PointerOnScreen(OsuPlayfield.BASE_SIZE / 2 + new Vector2(spinner_mark_radius, 0), 0) - middle).Length;

                return new MissMark(middle, size, middle)
                {
                    NotPressed = true,
                    Reason = "not spun enough",
                    Finished = spinner.Spinner.SpinsRequired > 0 ? spinner.TotalRotation / 360 / spinner.Spinner.SpinsRequired : 1,
                };
            }

            // Where only the best hits are good enough. Before the last miss's: after a rewind it can be the same result that's a hit now.
            if (result.IsHit)
                return result.HitObject is HitCircle circle && IsPressedFor(circle) ? markOfClick(circle, result.TimeAbsolute, (result as OsuHitCircleJudgementResult)?.CursorPositionAtHit ?? cursor) : null;

            return lastMark is { } last && last.result == result ? last.mark : null;
        }

        private const float spinner_mark_radius = 80;

        private void remember(JudgementResult result, AimMiss miss, bool slider, double? pressedAt = null)
        {
            var toScreen = ruleset.Playfield.GamefieldToScreenSpace;
            Vector2 target = toScreen(miss.Target);
            float radius = (toScreen(miss.Target + new Vector2(miss.Radius, 0)) - target).Length;

            lastMark = (result, new MissMark(target, radius, toScreen(miss.Clicked)) { Aim = miss, Slider = slider, PressedAt = pressedAt, Note = slider ? sliderOf(result.HitObject) : result.HitObject });
        }

        /// <summary>
        /// Whether the cursor is where a slider is followed from. With strict tracking it's missed the moment that stops, else the cursor may have left it and come back
        /// near it, but on the ball it would be followed again.
        /// </summary>
        private bool isFollowing(HitObject partOfSlider) => sliderOf(partOfSlider) is Slider slider
                                                            && Vector2.Distance(cursor, ballAt(slider, Math.Clamp(Time.Current, slider.StartTime, slider.EndTime)))
                                                            <= (float)slider.Radius * (ruleset.Mods.Any(m => m is OsuModStrictTracking) ? DrawableSliderBall.FOLLOW_AREA : 1);

        /// <summary>
        /// A slider left with a button held: where the ball was and where the cursor was, the way being the ball's (behind it is short, ahead past).
        /// One that was let go of (2026-12-24: 89 of the player's last 304 rewinds in osu!, and nothing was shown for them): where it was when the button went up.
        /// </summary>
        private void rememberSlider(JudgementResult result, bool letGo)
        {
            if (sliderOf(result.HitObject) is not Slider slider)
                return;

            double time = Math.Clamp(Time.Current, slider.StartTime, slider.EndTime);

            // The game may only notice at the slider's next tick.
            if (letGo && !anyHeld() && LastRelease is var (released, _) && released >= slider.StartTime && released <= time)
                time = released;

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

            remember(result, new AimMiss(letGo ? ball : cursor, ball, follow, ball - way * follow * 2), true);

            // The ring alone, as big as the follow circle, said nothing about what happened (2026-12-21). It's the ball now, on the whole slider from its start: a piece of the
            // way with a ring in the middle of it didn't look like a slider (2026-12-22: "why its not the circle where the slider begins").
            if (lastMark is { } last && last.result == result)
            {
                var toScreen = ruleset.Playfield.GamefieldToScreenSpace;
                float circle = (toScreen(ball + new Vector2((float)slider.Radius, 0)) - toScreen(ball)).Length;
                var path = Enumerable.Range(0, 49).Select(i => toScreen(slider.StackedPosition + slider.Path.PositionAt(i / 48.0))).ToArray();

                lastMark = (result, last.mark with
                {
                    Radius = circle,
                    FollowRadius = letGo ? null : last.mark.Radius,
                    HeldPath = letGo ? Enumerable.Range(0, 49).Select(i => toScreen(ballAt(slider, slider.StartTime + (time - slider.StartTime) * i / 48))).ToArray() : null,
                    BallPath = path,
                    Aim = letGo ? null : last.mark.Aim,
                    Reason = letGo ? "let go too early" : null,
                });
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
