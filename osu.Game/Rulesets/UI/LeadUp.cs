// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osuTK;

namespace osu.Game.Rulesets.UI
{
    /// <summary>
    /// Rewind Trainer: what came before a miss (2026-12-22, "do you have something to see the events that lead to my miss not just the miss itself"): how early or late the notes before
    /// it were hit, and the way of the cursor or the catcher up to it. In the player's record the four notes before a miss were later than others nearby (osu! 9 ms, mania 17 ms).
    /// </summary>
    /// <param name="Notes">The last notes hit before it, and by how much each was too early (below 0) or too late, in the song's milliseconds.</param>
    /// <param name="Way">Where the cursor or the catcher was and when, in the playfield's units. Empty in modes without one.</param>
    /// <param name="ShownFrom">From when <paramref name="Way"/> is worth showing: the second note before the miss, so the turn before the last movement can be seen too.</param>
    /// <param name="Causes">What tells where it all is on the screen.</param>
    public sealed record LeadUp(IReadOnlyList<(HitObject note, double offBy)> Notes, IReadOnlyList<(double time, Vector2 at)> Way, double ShownFrom, MissCauses Causes)
    {
        /// <summary>
        /// How many notes before a miss are looked at.
        /// </summary>
        public const int NOTES = 4;

        /// <summary>
        /// The same on the notes as they are now, after they went somewhere else.
        /// </summary>
        /// <param name="moved">Where they went.</param>
        /// <param name="mark">The mark of the miss it leads up to.</param>
        public LeadUp Moved(NotesMoved moved, MissMark mark)
        {
            if (moved.Way is not MovedWay now)
                return this;

            (HitObject note, double time)? click = mark is { Note: HitObject note, PressedAt: double pressed } ? (note, pressed) : null;

            return this with
            {
                Way = Way.Select(w => (w.time, now.At(w.time, w.at, click))).ToArray(),
                // Nobody moved like that through what leads up to it now.
                ShownFrom = Math.Max(ShownFrom, moved.SameFrom ?? double.NegativeInfinity),
            };
        }

        /// <summary>
        /// Without the notes that aren't played again, where they'd have to be seen to know what a sign is about: on the lane there's nothing where it is (2026-12-25: "on taiko sometimes the
        /// late to soon wrong color apears and there its no circle there"). In osu! the sign draws the circle itself.
        /// </summary>
        /// <param name="landing">Where the rewind goes back to.</param>
        public LeadUp From(double landing) => this with { Notes = Notes.Where(n => n.note.StartTime >= landing - 1 || Causes.PressOnScreen(n.note, n.note.StartTime) == null).ToArray() };

        /// <summary>
        /// Where the cursor or the catcher was at a time, or null if that isn't known.
        /// </summary>
        public Vector2? WayAt(double time)
        {
            if (Way.Count == 0 || time < Way[0].time || time > Way[^1].time)
                return null;

            for (int i = 1; i < Way.Count; i++)
            {
                if (Way[i].time < time)
                    continue;

                double length = Way[i].time - Way[i - 1].time;
                return length <= 0 ? Way[i].at : Vector2.Lerp(Way[i - 1].at, Way[i].at, (float)((time - Way[i - 1].time) / length));
            }

            return Way[^1].at;
        }
    }
}
