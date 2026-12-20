// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Mania.UI
{
    /// <summary>
    /// Rewind Trainer: why notes are missed in mania (see <see cref="MissCauses"/>). A press in the note's column near it but outside its hit window,
    /// or a long note let go of too early or too late, is timing; a press in another column in time with none in its own is wrong; nothing pressed is none.
    /// </summary>
    public partial class ManiaMissCauses : MissCauses<ManiaAction>
    {
        private readonly DrawableManiaRuleset ruleset;

        public ManiaMissCauses(DrawableManiaRuleset ruleset)
            : base(ruleset)
        {
            this.ruleset = ruleset;
        }

        // The end of a long note is let go of, not pressed.
        protected override bool IsPressedFor(HitObject hitObject) => hitObject is Note and not TailNote;

        protected override bool CanHit(in Press press, HitObject hitObject) => columnOf(press.Action) == (hitObject as ManiaHitObject)?.Column;

        public override string? CauseOf(JudgementResult result)
        {
            if (result.IsHit)
                return TIMING;

            switch (result.HitObject)
            {
                case TailNote:
                case HoldNoteBody:
                case HoldNote:
                    // Only on a miss: the end of a long note that was started was let go of at the wrong time. One that never started went wrong at its start.
                    var hold = result.HitObject as HoldNote ?? ruleset.Beatmap.HitObjects.OfType<HoldNote>().FirstOrDefault(h => h.Tail == result.HitObject || h.Body == result.HitObject);
                    return hold == null || wasStarted(hold) ? TIMING : causeAt(hold.Head, null);

                case Note note:
                    return causeAt(note, result);

                default:
                    return null;
            }
        }

        private string causeAt(Note note, JudgementResult? result)
        {
            double start = note.StartTime;
            double hit = HitWindowOf(note);

            // Pressed in its column too early: the game takes that press and misses it there and then.
            if (result != null && result.TimeOffset < -hit)
                return TIMING;

            double now = Time.Current;
            double earliest = start - MissWindowOf(note);
            bool own = false, other = false;

            for (int ago = 0; ago < PressCount; ago++)
            {
                ref var press = ref PressAt(ago);

                if (press.Time < earliest)
                    break;

                // A press that hit another note was for that one.
                if (press.Used || press.Time > now)
                    continue;

                if (columnOf(press.Action) == note.Column)
                    own = true;
                else if (Math.Abs(press.Time - start) <= hit)
                    other = true;
            }

            return own ? TIMING : other ? WRONG : NONE;
        }

        /// <summary>
        /// The starts of long notes that were hit and not undone by a rewind since.
        /// </summary>
        private readonly HashSet<HitObject> startsHit = new HashSet<HitObject>();

        protected override void OnNewResult(JudgementResult result)
        {
            if (result.HitObject is HeadNote && result.IsHit)
                startsHit.Add(result.HitObject);
        }

        protected override void OnRevertResult(JudgementResult result) => startsHit.Remove(result.HitObject);

        private bool wasStarted(HoldNote hold) => startsHit.Contains(hold.Head);

        private int columnOf(ManiaAction action)
        {
            foreach (var stage in ruleset.Playfield.Stages)
            {
                foreach (var column in stage.Columns)
                {
                    if (column.Action.Value == action)
                        return column.Index;
                }
            }

            return -1;
        }
    }
}
