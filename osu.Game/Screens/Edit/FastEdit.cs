// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Utils;

namespace osu.Game.Screens.Edit
{
    /// <summary>
    /// The "Fast edit" shortcut: from the middle of a map, a new difficulty to edit that's an exact copy of the one being played
    /// (in the mode being played, so a convert becomes that mode's notes), starting a little before the current point, with the
    /// editor opened there.
    /// </summary>
    public static class FastEdit
    {
        /// <summary>
        /// How much of the map before the current point is kept, as a share of its whole length, so there's a run-up to edit from.
        /// </summary>
        public const double KEEP_BEFORE = 0.02;

        /// <summary>
        /// The new difficulty, not yet added to the map: everything from <see cref="KEEP_BEFORE"/> of the map before
        /// <paramref name="atTime"/> on, as played in <paramref name="ruleset"/>, with the editor set to open at <paramref name="atTime"/>.
        /// </summary>
        public static IBeatmap MakePracticeCopy(WorkingBeatmap working, RulesetInfo ruleset, double atTime, IEnumerable<string> existingDifficultyNames)
        {
            var source = working.BeatmapInfo;
            bool convert = !ruleset.Equals(source.Ruleset);

            // A fresh conversion every time, so removing objects from it doesn't touch the map being played.
            var copy = working.GetPlayableBeatmap(ruleset).Clone();

            var objects = copy.HitObjects;

            if (objects.Count > 0)
            {
                double start = objects.Min(h => h.StartTime);
                double end = objects.Max(h => h.GetEndTime());
                double keepFrom = atTime - KEEP_BEFORE * (end - start);

                var list = (IList)objects;

                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (((HitObject)list[i]!).StartTime < keepFrom)
                        list.RemoveAt(i);
                }
            }

            var info = source.Clone();
            info.ID = Guid.NewGuid();
            info.Ruleset = ruleset;
            info.Hash = string.Empty;
            info.ResetOnlineInfo();
            info.DifficultyName = NamingUtils.GetNextBestName(existingDifficultyNames, $"{source.DifficultyName} (fast edit)");
            info.EditorTimestamp = atTime;

            // Clone() shares these with the map being played; the copy gets its own.
            info.Difficulty = info.Difficulty.Clone();
            copy.Difficulty = copy.Difficulty.Clone();

            if (convert)
            {
                // A mania convert is saved with its key count, which is what places its notes in their columns. The count depends on
                // how many objects the map has and how many are long; the conversion counts its actual objects, so do the same here
                // rather than trust the numbers stored on the map.
                var counted = source.Clone();
                counted.TotalObjectCount = working.Beatmap.HitObjects.Count;
                counted.EndTimeObjectCount = working.Beatmap.HitObjects.Count(h => h is IHasDuration);

                int variant = ruleset.CreateInstance().GetVariantForBeatmap(counted, Array.Empty<Mod>());

                if (variant > 0 && variant <= 18)
                {
                    info.Difficulty.CircleSize = variant;
                    copy.Difficulty.CircleSize = variant;
                }
            }

            copy.BeatmapInfo = info;
            return copy;
        }

        /// <summary>
        /// Makes the copy and adds it to the map's set, ready for the editor.
        /// </summary>
        public static WorkingBeatmap CreatePracticeDifficulty(BeatmapManager beatmaps, WorkingBeatmap working, RulesetInfo ruleset, double atTime)
        {
            var set = beatmaps.QueryBeatmap(b => b.ID == working.BeatmapInfo.ID)?.BeatmapSet
                      ?? throw new InvalidOperationException("The map being played isn't in the library, so it can't be edited.");

            var copy = MakePracticeCopy(working, ruleset, atTime, set.Beatmaps.Select(b => b.DifficultyName));
            return beatmaps.AddDifficulty(set, copy, working);
        }
    }
}
