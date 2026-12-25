// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Primitives;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.Objects.Drawables;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.UI;
using osuTK;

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

        public override Vector2? PressOnScreen(HitObject note, double time)
            => note is ManiaHitObject inColumn && columnAt(inColumn.Column) is Column column ? column.HitObjectContainer.ScreenSpacePositionAtTime(time, note.StartTime) : null;

        public override (Vector2 at, Anchor origin)? WordsAt(MissMark mark)
            => ruleset.Playfield.Stages.Any(s => IsSeen(s, mark)) ? Beside(ruleset.Playfield.Stages.Select(s => s.ScreenSpaceDrawQuad.AABBFloat).Aggregate(RectangleF.Union), mark) : null;

        // In its own column, on the other side of the press than the note.
        public override (Vector2 at, Anchor origin)? WordAtPress(Vector2 note, Vector2 press) => (press, press.Y > note.Y ? Anchor.TopCentre : Anchor.BottomCentre);

        public override MissMark? MarkOfNotPressed(JudgementResult result)
        {
            if (result.HitObject is not ManiaHitObject note || columnAt(note.Column) == null)
                return null;

            // A long note that was never started is missed for its start, wherever that's noticed.
            double time = note is HoldNote or HeadNote or Note and not TailNote ? note.StartTime
                : ruleset.Beatmap.HitObjects.OfType<HoldNote>().FirstOrDefault(h => h.Tail == note || h.Body == note)?.StartTime ?? note.StartTime;

            MissMark at()
            {
                Vector2 place = placeAt(note.Column, time);
                return new MissMark(place, radiusIn(note.Column), place) { NotPressed = true, Note = note };
            }

            return at() with { Follow = at };
        }

        /// <summary>
        /// What's about a note is in the column that is in now anyway. A key pressed for nothing, or for a note in another column, is the one that column's notes went to.
        /// </summary>
        public override MissMark Moved(MissMark mark, NotesMoved moved)
        {
            if (moved.Lane is not { } laneNow || mark.Lane is not int pressed)
                return mark;

            MissMark? now;

            if (mark.Note is ManiaHitObject note)
            {
                int lane = laneNow(note.StartTime, pressed);

                // Only if the note isn't one of those that moved.
                now = markOf(note, lane == note.Column ? pressed : lane, note.StartTime);
            }
            else if (mark.NothingThere)
                now = mark.PressedAt is double at ? markOfNothing(laneNow(at, pressed), at) : null;
            else
                now = mark is { NoteTime: double from, OffBy: double by } ? heldMark(null, laneNow(from, pressed), from, from + by) : null;

            return now is MissMark there ? mark with { Target = there.Target, Pressed = there.Pressed, Follow = there.Follow, WrongBy = there.WrongBy, Lane = there.Lane } : mark;
        }

        /// <summary>
        /// Where something at a time is on the screen now, in a column.
        /// </summary>
        private Vector2 placeAt(int column, double time) => columnAt(column)!.HitObjectContainer.ScreenSpacePositionAtTime(time);

        /// <summary>
        /// Half as wide as a note.
        /// </summary>
        private float radiusIn(int column) => columnAt(column)!.ScreenSpaceDrawQuad.Width / 2;

        public override string? CauseOf(JudgementResult result)
        {
            // The same note has the same result again after a rewind.
            lastMark = null;

            if (result.IsHit)
                return TIMING;

            switch (result.HitObject)
            {
                case TailNote:
                case HoldNoteBody:
                case HoldNote:
                    // Only on a miss: the end of a long note that was started was let go of at the wrong time. One that never started went wrong at its start.
                    var hold = result.HitObject as HoldNote ?? ruleset.Beatmap.HitObjects.OfType<HoldNote>().FirstOrDefault(h => h.Tail == result.HitObject || h.Body == result.HitObject);

                    if (hold == null || wasStarted(hold))
                    {
                        if (hold != null && letGoMark(hold, hold.EndTime, Time.Current) is { } letGo)
                            lastMark = (result, letGo);

                        return TIMING;
                    }

                    return causeAt(hold.Head, result, false);

                case Note note:
                    return causeAt(note, result, true);

                default:
                    return null;
            }
        }

        /// <param name="note">The note.</param>
        /// <param name="result">What was missed.</param>
        /// <param name="isItsOwn">Whether that's the note's own result, and not one of the long note it starts.</param>
        private string causeAt(Note note, JudgementResult result, bool isItsOwn)
        {
            double start = note.StartTime;
            double hit = HitWindowOf(note);

            // Pressed in its column too early: the game takes that press and misses it there and then.
            if (isItsOwn && result.TimeOffset < -hit)
                return TIMING;

            double now = Time.Current;
            double earliest = start - MissWindowOf(note);
            bool own = false, other = false;
            double ownAt = double.NaN;
            ManiaAction wrong = default;
            double wrongOffBy = double.MaxValue;

            for (int ago = 0; ago < PressCount; ago++)
            {
                ref var press = ref PressAt(ago);

                if (press.Time < earliest)
                    break;

                // A press that hit another note was for that one.
                if (press.Used || press.Time > now)
                    continue;

                if (columnOf(press.Action) == note.Column)
                {
                    own = true;

                    if (double.IsNaN(ownAt) || Math.Abs(press.Time - start) < Math.Abs(ownAt - start))
                        ownAt = press.Time;
                }
                else if (Math.Abs(press.Time - start) <= hit)
                {
                    other = true;

                    // The one nearest its time is taken to be the one meant for it.
                    if (Math.Abs(press.Time - start) < wrongOffBy)
                    {
                        wrongOffBy = Math.Abs(press.Time - start);
                        wrong = press.Action;
                    }
                }
            }

            if (!own && other)
                rememberWrong(result, note, columnOf(wrong));

            if (own && timingMark(note, ownAt) is { } mark)
                lastMark = (result, mark);

            return own ? TIMING : other ? WRONG : NONE;
        }

        private (JudgementResult result, MissMark mark)? lastMark;

        public override MissMark? MarkOf(JudgementResult result)
        {
            // Hits count in a part for timing, and in a chord that was split. Before the last miss's: after a rewind it can be the same result that's a hit now.
            if (result.IsHit)
                return result.HitObject is TailNote end ? letGoMark(end, end.StartTime, result.TimeAbsolute) : result.HitObject is Note hit ? timingMark(hit, result.TimeAbsolute) : null;

            if (lastMark is { } last && last.result == result)
                return last.mark;

            // A press so early the game misses the note at once.
            if (result.HitObject is Note note && result.TimeOffset < -HitWindowOf(note))
                return timingMark(note, result.TimeAbsolute);

            return null;
        }

        /// <summary>
        /// A press in the right column that was too early or too late: the ring is on the line, the dot where the note was then (2026-12-21: "can it be added something like that for taiko, mania and catch").
        /// </summary>
        private MissMark? timingMark(Note note, double pressed) => timingMark(note, note.Column, note.StartTime, pressed);

        /// <param name="note">The note it's about, whose column it is in, wherever that goes. Null if it's only about a column.</param>
        /// <param name="lane">The column it is in without a note.</param>
        /// <param name="time">When it had to be.</param>
        /// <param name="pressed">When it was.</param>
        private MissMark? timingMark(ManiaHitObject? note, int lane, double time, double pressed)
        {
            if (columnAt(note?.Column ?? lane) == null)
                return null;

            MissMark at()
            {
                int column = note?.Column ?? lane;
                return new MissMark(placeAt(column, time), radiusIn(column), placeAt(column, pressed)) { OffBy = pressed - time, Note = note };
            }

            return at() with { Follow = at };
        }

        /// <summary>
        /// A long note let go of at the wrong time: the ring is on its end, the dot where it was let go of.
        /// </summary>
        private MissMark? letGoMark(ManiaHitObject note, double end, double letGo) => timingMark(note, note.Column, end, letGo) is MissMark mark
            ? mark with { NoteTime = end, Reason = letGo < end ? "let go too early" : "let go too late" }
            : null;

        /// <summary>
        /// The ring is on what the key was pressed for, or on the end of a long note, and the dot where it was still down.
        /// </summary>
        public override MissMark? MarkOfHeldKey(int lane, double pressed, double until)
        {
            var notes = ruleset.Beatmap.HitObjects.Where(o => o.Column == lane && Math.Abs(o.StartTime - pressed) <= MissWindowOf(o is HoldNote hold ? hold.Head : o)).ToArray();
            var note = notes.MinBy(o => Math.Abs(o.StartTime - pressed));

            return heldMark(note, lane, note?.GetEndTime() ?? pressed, until);
        }

        private MissMark? heldMark(ManiaHitObject? note, int lane, double from, double until) => timingMark(note, lane, from, until) is MissMark mark
            ? mark with { NoteTime = from, Reason = "held too long", Lane = note == null ? lane : null }
            : null;

        public override MissMark? MarkOfStrayPress(int lane, double time)
        {
            Note? meant = null;
            double nearest = double.MaxValue;

            foreach (var drawable in ruleset.Playfield.AllHitObjects)
            {
                // A long note is meant for by its start.
                DrawableHitObject start = drawable is DrawableHoldNote hold ? hold.Head : drawable;

                if (start.HitObject is not Note note || note.Column == lane || start.Judged)
                    continue;

                double off = Math.Abs(note.StartTime - time);

                if (off <= HitWindowOf(note) && off < nearest)
                {
                    nearest = off;
                    meant = note;
                }
            }

            // By its note, not by when it was pressed: that's never the same twice, so the same mistake there wasn't counted (72 wrong keys in the player's record, and not one a second time).
            return meant == null ? markOfNothing(lane, time)
                : markOf(meant, lane, meant.StartTime) is MissMark onNote ? onNote with { NoteTime = meant.StartTime }
                : null;
        }

        private MissMark? markOfNothing(int lane, double time)
        {
            if (columnAt(lane) == null)
                return null;

            MissMark at()
            {
                Vector2 place = placeAt(lane, time);
                return new MissMark(place, radiusIn(lane), place) { Lane = lane };
            }

            return at() with { Follow = at, NothingThere = true, Reason = "extra press", PressedAt = time };
        }

        /// <summary>
        /// A wrong key: the note's column and the one pressed, both at the judgement line.
        /// </summary>
        private void rememberWrong(JudgementResult result, Note note, int pressed)
        {
            if (markOf(note, pressed, note.StartTime) is { } mark)
                lastMark = (result, mark);
        }

        /// <summary>
        /// The ring on the note, wherever it is (it follows it back in a rewind), the dot level with it in the column pressed.
        /// </summary>
        private MissMark? markOf(ManiaHitObject note, int pressed, double time)
        {
            if (columnAt(note.Column) == null || columnAt(pressed) == null)
                return null;

            MissMark at() => new MissMark(placeAt(note.Column, time), radiusIn(note.Column), placeAt(pressed, time)) { WrongBy = pressed - note.Column, Note = note, Lane = pressed };

            return at() with { Follow = at };
        }

        private Column? columnAt(int index)
        {
            foreach (var stage in ruleset.Playfield.Stages)
            {
                foreach (var column in stage.Columns)
                {
                    if (column.Index == index)
                        return column;
                }
            }

            return null;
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
