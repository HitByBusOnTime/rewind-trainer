// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Framework.Graphics;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.Taiko.Objects.Drawables;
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
        /// Hits count in a part for timing, and so do presses so early the game misses the note at once. The other colour is on its note too, and says so.
        /// </summary>
        public override MissMark? MarkOf(JudgementResult result)
        {
            if (result.HitObject is DrumRollTick tick)
                return markOfRoll(tick.Parent);

            if (result.HitObject is not Hit hit)
                return null;

            if (!result.IsHit && lastWrong == result)
                return markAt(() => hit.StartTime) with { Reason = "wrong colour" };

            double? pressed = result.IsHit || result.TimeOffset < -HitWindowOf(hit) ? result.TimeAbsolute
                : lastTiming is { } last && last.result == result ? last.pressed
                : null;

            return pressed == null ? null : TimingMark(playfield.HitObjectContainer, radius, hit.StartTime, pressed.Value);
        }

        private JudgementResult? lastWrong;

        private TaikoPlayfield playfield => (TaikoPlayfield)ruleset.Playfield;

        private float radius => playfield.HitTarget.ScreenSpaceDrawQuad.Height / 2;

        /// <summary>
        /// A ring on the lane at a time, wherever that is now.
        /// </summary>
        private MissMark markAt(Func<double> time)
        {
            MissMark at()
            {
                Vector2 place = playfield.HitObjectContainer.ScreenSpacePositionAtTime(time());
                return new MissMark(place, radius, place) { NotPressed = true };
            }

            return at() with { Follow = at };
        }

        /// <summary>
        /// A drum roll with too few of its ticks hit: on its start, and on the drum while it goes past.
        /// </summary>
        private MissMark markOfRoll(DrumRoll roll)
        {
            var ticks = playfield.HitObjectContainer.AliveObjects.OfType<DrawableDrumRoll>().FirstOrDefault(d => d.HitObject == roll)?.NestedHitObjects.OfType<DrawableDrumRollTick>().ToArray()
                        ?? Array.Empty<DrawableDrumRollTick>();

            return markAt(() => Math.Clamp(Time.Current, roll.StartTime, roll.EndTime)) with
            {
                Reason = "too few hits",
                Finished = ticks.Length == 0 ? null : (double)ticks.Count(t => t.IsHit) / ticks.Length,
            };
        }

        public override MissMark? MarkOfStrayPress(int lane, double time)
        {
            MissMark at()
            {
                Vector2 place = playfield.HitObjectContainer.ScreenSpacePositionAtTime(time);
                return new MissMark(place, radius, place);
            }

            return at() with { Follow = at, NothingThere = true, Reason = "extra press" };
        }

        public override Vector2? PressOnScreen(HitObject note, double time) => ((TaikoPlayfield)ruleset.Playfield).HitObjectContainer.ScreenSpacePositionAtTime(time, note.StartTime);

        // Under the lane.
        public override (Vector2 at, Anchor origin)? WordsAt(MissMark mark)
            => IsSeen(playfield.HitObjectContainer, mark)
                ? (new Vector2(mark.Target.X, Math.Max(playfield.HitObjectContainer.ScreenSpaceDrawQuad.AABBFloat.Bottom, mark.Target.Y + mark.Radius)), Anchor.TopCentre)
                : null;

        // Over the lane, as what was wrong with the one that was missed is under it.
        public override (Vector2 at, Anchor origin)? WordAtPress(Vector2 note, Vector2 press) => (new Vector2(press.X, playfield.HitObjectContainer.ScreenSpaceDrawQuad.AABBFloat.Top), Anchor.BottomCentre);

        public override MissMark? MarkOfNotPressed(JudgementResult result) => result.HitObject is Hit hit ? markAt(() => hit.StartTime) : null;

        protected override bool Counts(TaikoAction action) => action is TaikoAction.LeftCentre or TaikoAction.RightCentre or TaikoAction.LeftRim or TaikoAction.RightRim;

        // The second key of a big note hits its strong part, so it isn't for the next note either.
        protected override bool IsPressedFor(HitObject hitObject) => hitObject is Hit or StrongNestedHitObject;

        protected override bool CanHit(in Press press, HitObject hitObject) => hitObject is not Hit hit || colourOf(press.Action) == hit.Type;

        public override string? CauseOf(JudgementResult result)
        {
            // The same note has the same result again after a rewind.
            lastTiming = null;
            lastWrong = null;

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
            {
                lastWrong = result;
                return WRONG;
            }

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
            else if (other)
                lastWrong = result;

            return right ? TIMING : other ? WRONG : NONE;
        }

        private static HitType colourOf(TaikoAction action) => action is TaikoAction.LeftRim or TaikoAction.RightRim ? HitType.Rim : HitType.Centre;
    }
}
