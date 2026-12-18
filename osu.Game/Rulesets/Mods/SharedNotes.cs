// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// The notes a map has in common with another one of the same song: a copy with only a section of it, or the whole map it was cut from.
    /// What the player did there in one of them says as much about the other.
    /// </summary>
    /// <remarks>
    /// Cutting a map leaves the rest of it where it was, so it's the same notes at the same times, many of them in a row. Other difficulties of a song only have a few here and there,
    /// and where they do have a whole passage in common, it's as good as the same too.
    /// </remarks>
    public class SharedNotes
    {
        /// <summary>
        /// How many notes in a row have to be the same. Of 1,300 pairs of different osu! difficulties, less than 1% had as many by accident.
        /// </summary>
        private const int least_in_a_row = 8;

        private readonly (double start, double end)[] sections;

        /// <param name="sections">Where the maps are the same, from the first note to the last one.</param>
        public SharedNotes(IEnumerable<(double start, double end)> sections) => this.sections = sections.ToArray();

        /// <summary>
        /// Whether the maps are the same at a time.
        /// </summary>
        public bool Contains(double time) => sections.Any(s => time >= s.start - 1 && time <= s.end + 1);

        /// <summary>
        /// The part of a spot that's in both maps, or null if there's none.
        /// </summary>
        public (double start, double end)? Within(double start, double end)
        {
            (double start, double end)? best = null;

            foreach (var section in sections)
            {
                // A spot ends just after the start of its last note.
                var part = (start: Math.Max(start, section.start), end: Math.Min(end, section.end + 2));

                if (part.end > part.start && (best == null || part.end - part.start > best.Value.end - best.Value.start))
                    best = part;
            }

            return best;
        }

        /// <summary>
        /// Finds where two maps are the same, from the first note of each such section to its last.
        /// </summary>
        /// <param name="here">A map, as it was made: not converted to another mode, and without mods.</param>
        /// <param name="there">Another map.</param>
        public static IReadOnlyList<(double start, double end)> SectionsOf(IBeatmap here, IBeatmap there)
        {
            var places = new Dictionary<(int, float, float, bool, string), int>();
            var others = inOrder(there);

            for (int i = 0; i < others.Count; i++)
                places.TryAdd(describe(others[i], there), i);

            var result = new List<(double start, double end)>();
            HitObject? first = null;
            HitObject? last = null;
            int lastPlace = -1;
            int inARow = 0;

            foreach (var hitObject in inOrder(here))
            {
                bool found = places.TryGetValue(describe(hitObject, here), out int place);

                if (!found || inARow == 0 || place != lastPlace + 1)
                {
                    finish();

                    if (!found)
                        continue;

                    first = hitObject;
                }

                last = hitObject;
                lastPlace = place;
                inARow++;
            }

            finish();
            return result;

            void finish()
            {
                if (inARow >= least_in_a_row)
                    result.Add((first!.StartTime, last!.StartTime));

                inARow = 0;
            }

            static List<HitObject> inOrder(IBeatmap beatmap)
                => beatmap.HitObjects.OrderBy(o => o.StartTime).ThenBy(o => (o as IHasXPosition)?.X ?? 0).ThenBy(o => (o as IHasYPosition)?.Y ?? 0).ToList();

            // Only the sounds tell taiko's notes apart.
            static (int, float, float, bool, string) describe(HitObject o, IBeatmap beatmap)
                => ((int)Math.Round(o.StartTime), (o as IHasXPosition)?.X ?? 0, (o as IHasYPosition)?.Y ?? 0, o.GetEndTime() > o.StartTime,
                    beatmap.BeatmapInfo.Ruleset.OnlineID == 1 ? string.Join(',', o.Samples.Select(s => s.Name).Order()) : string.Empty);
        }
    }
}
