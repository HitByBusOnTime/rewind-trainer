// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Taiko.UI
{
    /// <summary>
    /// Rewind Trainer: why notes are missed in taiko (see <see cref="MissCauses"/>). The right colour near the note but outside its hit window is timing;
    /// the other colour in time is wrong; nothing pressed is none; a drum roll or swell not finished is spin.
    /// </summary>
    public partial class TaikoMissCauses : MissCauses<TaikoAction>
    {
        private readonly DrawableTaikoRuleset ruleset;

        public TaikoMissCauses(DrawableTaikoRuleset ruleset)
            : base(ruleset)
        {
            this.ruleset = ruleset;
        }

        private (JudgementResult result, double pressed)? lastTiming;

        /// <summary>
        /// A press of the right colour that was too early or too late: the ring is on the drum, the dot where the note was then (2026-12-21: "can it be added something like that for taiko, mania and catch").
        /// Hits count in a part for timing, and so do presses so early the game misses the note at once.
        /// </summary>
        public override MissMark? MarkOf(JudgementResult result)
        {
            if (result.HitObject is not Hit hit)
                return null;

            double? pressed = result.IsHit || result.TimeOffset < -HitWindowOf(hit) ? result.TimeAbsolute
                : lastTiming is { } last && last.result == result ? last.pressed
                : null;

            if (pressed == null)
                return null;

            var playfield = (TaikoPlayfield)ruleset.Playfield;
            var drum = playfield.HitTarget.ScreenSpaceDrawQuad;
            return TimingMark(playfield.HitObjectContainer, drum.Height / 2, hit.StartTime, pressed.Value);
        }

        public override Vector2? PressOnScreen(HitObject note, double time) => ((TaikoPlayfield)ruleset.Playfield).HitObjectContainer.ScreenSpacePositionAtTime(time);

        public override MissMark? MarkOfNotPressed(JudgementResult result)
        {
            if (result.HitObject is not Hit hit)
                return null;

            var playfield = (TaikoPlayfield)ruleset.Playfield;
            float radius = playfield.HitTarget.ScreenSpaceDrawQuad.Height / 2;

            MissMark at()
            {
                Vector2 place = playfield.HitObjectContainer.ScreenSpacePositionAtTime(hit.StartTime);
                return new MissMark(place, radius, place) { NotPressed = true };
            }

            return at() with { Follow = at };
        }

        protected override bool Counts(TaikoAction action) => action is TaikoAction.LeftCentre or TaikoAction.RightCentre or TaikoAction.LeftRim or TaikoAction.RightRim;

        // The second key of a big note hits its strong part, so it isn't for the next note either.
        protected override bool IsPressedFor(HitObject hitObject) => hitObject is Hit or StrongNestedHitObject;

        protected override bool CanHit(in Press press, HitObject hitObject) => hitObject is not Hit hit || colourOf(press.Action) == hit.Type;

        public override string? CauseOf(JudgementResult result)
        {
            switch (result.HitObject)
            {
                case DrumRoll:
                case DrumRollTick:
                case Swell:
                case SwellTick:
                    return SPIN;

                case Hit hit:
                    return result.IsHit ? TIMING : causeAt(hit, result);

                default:
                    return null;
            }
        }

        private string causeAt(Hit note, JudgementResult result)
        {
            double start = note.StartTime;
            double hit = HitWindowOf(note);

            // Pressed too early, whichever colour: the game takes that press and misses it there and then.
            if (result.TimeOffset < -hit)
                return TIMING;

            // A miss in time comes from a press of the other colour, which the game misses it for there and then.
            if (Math.Abs(result.TimeOffset) <= hit)
                return WRONG;

            double now = Time.Current;
            double earliest = start - MissWindowOf(note);
            bool right = false, other = false;
            double rightAt = double.NaN;

            for (int ago = 0; ago < PressCount; ago++)
            {
                ref var press = ref PressAt(ago);

                if (press.Time < earliest)
                    break;

                // A press that hit another note was for that one.
                if (press.Used || press.Time > now)
                    continue;

                if (colourOf(press.Action) == note.Type)
                {
                    right = true;

                    if (double.IsNaN(rightAt) || Math.Abs(press.Time - start) < Math.Abs(rightAt - start))
                        rightAt = press.Time;
                }
                else if (Math.Abs(press.Time - start) <= hit)
                    other = true;
            }

            if (right)
                lastTiming = (result, rightAt);

            return right ? TIMING : other ? WRONG : NONE;
        }

        private static HitType colourOf(TaikoAction action) => action is TaikoAction.LeftRim or TaikoAction.RightRim ? HitType.Rim : HitType.Centre;
    }
}
