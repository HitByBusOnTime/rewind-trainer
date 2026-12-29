// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Screens.Select;

namespace osu.Game.Screens.Play
{
    /// <summary>
    /// The maps to play one after the other: with <see cref="Rulesets.Mods.ModContinuousPlay"/> on and song select sorted by <see cref="Select.Filter.SortMode.Practice"/>, the next one of that list
    /// starts when a map ends (2026-12-28: "it goes to the next map not the practice map again for the practice sort").
    /// </summary>
    public class MapsInOrder
    {
        /// <summary>
        /// Where in the list the player is.
        /// </summary>
        public GroupedBeatmap Current { get; private set; }

        /// <summary>
        /// Whether anything comes after it.
        /// </summary>
        public bool HasNext => at < next.Length;

        private readonly GroupedBeatmap[] next;

        /// <summary>
        /// What comes next, in <see cref="next"/>.
        /// </summary>
        private int at;

        private (GroupedBeatmap Current, int At) before;

        private readonly Func<BeatmapInfo, BeatmapInfo?> find;

        /// <param name="current">The map played first.</param>
        /// <param name="next">What comes after it in the list.</param>
        /// <param name="find">Finds a map as it is by now: the Practice map changes all the time. Null if it can't be played any more.</param>
        public MapsInOrder(GroupedBeatmap current, IEnumerable<GroupedBeatmap> next, Func<BeatmapInfo, BeatmapInfo?> find)
        {
            Current = current;
            this.next = next.ToArray();
            this.find = find;
            before = (current, 0);
        }

        /// <summary>
        /// Goes on to the next map that's still there.
        /// </summary>
        /// <returns>The map, or null at the end of the list.</returns>
        public BeatmapInfo? MoveNext()
        {
            before = (Current, at);

            while (HasNext)
            {
                var map = next[at++];

                if (find(map.Beatmap) is not BeatmapInfo found)
                    continue;

                Current = map;
                return found;
            }

            return null;
        }

        /// <summary>
        /// Goes back to where it was before the last <see cref="MoveNext"/>.
        /// </summary>
        public void MoveBack() => (Current, at) = before;
    }
}
