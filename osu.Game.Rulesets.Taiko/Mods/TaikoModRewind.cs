// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Input.Bindings;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Taiko.Mods
{
    public abstract class TaikoModRewind : ModRewind<TaikoHitObject, TaikoAction>
    {
        [SettingSource("Rewind on stray presses", "Hitting the drum when there's nothing to hit counts as a miss. Both keys on one note, drumrolls and swells are fine.")]
        public BindableBool RewindOnStrayPresses { get; } = new BindableBool(true);

        protected override bool CountStrayPresses => RewindOnStrayPresses.Value;

        /// <summary>
        /// How long after a note was hit the other key can still be for the same note, in real time. The game only counts it within half of that, but that makes it late and not a stray one.
        /// </summary>
        private const double second_key_window = 60;

        /// <summary>
        /// How long before and after a drumroll or a swell hitting the drum is still for that, in real time. It takes a moment to notice that a swell is done.
        /// </summary>
        private const double roll_window = 250;

        // Any key hits the next note, if only to miss it with the wrong one.
        protected override int? LaneOf(TaikoAction action, DrawableRuleset<TaikoHitObject> drawableRuleset) => 0;

        /// <summary>
        /// The drum lights up on game time. A press just before a rewind schedules its "light off" at a moment the song has just gone back past,
        /// so the drum stayed lit, as if pressed, until that moment came round again. This finishes those (the light is a flash, never held).
        /// </summary>
        protected override void OnRewindSettled(DrawableRuleset<TaikoHitObject> drawableRuleset)
        {
            base.OnRewindSettled(drawableRuleset);

            foreach (var drum in drawableRuleset.Playfield.ChildrenOfType<Drawable>().Where(d => d is IKeyBindingHandler<TaikoAction> && d is not DrawableHitObject && d is not Playfield))
                drum.FinishTransforms(true);
        }

        protected override bool IsSpinner(HitObject hitObject) => hitObject is Swell;

        protected override int? LaneOf(HitObject hitObject) => hitObject is TaikoHitObject ? 0 : null;

        protected override bool IsFor(TaikoAction action, double time, HitObject hitObject, JudgementResult? result)
        {
            if (hitObject is DrumRoll or Swell)
                return time >= hitObject.StartTime - roll_window * RealTime && time <= hitObject.GetEndTime() + roll_window * RealTime;

            return hitObject is Hit hit && result?.IsHit == true && Math.Abs(time - result.TimeAbsolute) <= second_key_window * RealTime
                   && hit.Type == (action is TaikoAction.LeftCentre or TaikoAction.RightCentre ? HitType.Centre : HitType.Rim);
        }

        [SettingSource("Drumroll ticks to hit", "A drumroll counts as a miss if you hit less than this percentage of its ticks. 0 turns this off.")]
        public BindableInt DrumRollTicksToHit { get; } = new BindableInt(50)
        {
            MinValue = 0,
            MaxValue = 100,
            Precision = 10,
        };

        private readonly Dictionary<DrumRollTick, bool> tickHits = new Dictionary<DrumRollTick, bool>();
        private readonly HashSet<DrumRoll> decided = new HashSet<DrumRoll>();

        /// <summary>
        /// The game counts drumroll ticks as a bonus, so skipping a whole drumroll is never a miss on its own.
        /// This decides once every tick of a drumroll has been judged. A rewind never lands inside a drumroll,
        /// so each new pass starts from its first tick.
        /// </summary>
        protected bool DrumRollWasSkipped(JudgementResult result)
        {
            if (DrumRollTicksToHit.Value == 0 || result.HitObject is not DrumRollTick tick)
                return false;

            var ticks = tick.Parent.NestedHitObjects.OfType<DrumRollTick>().ToList();

            if (ticks.Count == 0)
                return false;

            if (tick == ticks[0])
            {
                foreach (var t in ticks)
                    tickHits.Remove(t);
                decided.Remove(tick.Parent);
            }

            tickHits[tick] = result.IsHit;

            if (decided.Contains(tick.Parent) || ticks.Any(t => !tickHits.ContainsKey(t)))
                return false;

            decided.Add(tick.Parent);

            int hits = ticks.Count(t => tickHits[t]);
            return hits * 100 < DrumRollTicksToHit.Value * ticks.Count;
        }
    }
}
