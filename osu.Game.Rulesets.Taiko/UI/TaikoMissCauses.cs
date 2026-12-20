// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Taiko.UI
{
    /// <summary>
    /// Rewind Trainer: why notes are missed in taiko (see <see cref="MissCauses"/>). The right colour near the note but outside its hit window is timing;
    /// the other colour in time is wrong; nothing pressed is none; a drum roll or swell not finished is spin.
    /// </summary>
    public partial class TaikoMissCauses : MissCauses<TaikoAction>
    {
        public TaikoMissCauses(DrawableTaikoRuleset ruleset)
            : base(ruleset)
        {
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

            for (int ago = 0; ago < PressCount; ago++)
            {
                ref var press = ref PressAt(ago);

                if (press.Time < earliest)
                    break;

                // A press that hit another note was for that one.
                if (press.Used || press.Time > now)
                    continue;

                if (colourOf(press.Action) == note.Type)
                    right = true;
                else if (Math.Abs(press.Time - start) <= hit)
                    other = true;
            }

            return right ? TIMING : other ? WRONG : NONE;
        }

        private static HitType colourOf(TaikoAction action) => action is TaikoAction.LeftRim or TaikoAction.RightRim ? HitType.Rim : HitType.Centre;
    }
}
