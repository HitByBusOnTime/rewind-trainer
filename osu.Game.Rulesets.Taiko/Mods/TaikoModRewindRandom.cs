// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Taiko.Mods
{
    /// <summary>
    /// The notes that are played again have other colours, which change about as often as in that part of the map, and as often at each speed. Whether the missed one has another
    /// colour than the one before it stays as it is.
    /// </summary>
    public class TaikoModRewindRandom : ModRewindRandom
    {
        /// <summary>
        /// How many ways to colour them are looked at for one that's different enough. Every other one or so is.
        /// </summary>
        private const int attempts = 50;

        /// <summary>
        /// Up to how much longer a gap between two notes can be and still be the same rhythm. The next longer one there is in music is a third longer.
        /// </summary>
        private const double same_rhythm = 1.15;

        private readonly Random random = new Random();

        /// <summary>
        /// The colours notes that were moved have in the map: every layout is made from those.
        /// </summary>
        private readonly Dictionary<Hit, HitType> inTheMap = new Dictionary<Hit, HitType>();

        public override NotesMoved? Move(DrawableRuleset ruleset, IBeatmap beatmap, double from, double to, double missed, OtherWay? other = null)
        {
            var again = beatmap.HitObjects.OfType<Hit>().Where(o => o.StartTime >= from && o.StartTime <= to).OrderBy(o => o.StartTime).ToArray();

            if (again.Length == 0)
                return null;

            foreach (var hit in again)
                inTheMap.TryAdd(hit, hit.Type);

            var nearby = beatmap.HitObjects.OfType<Hit>().Where(o => o.StartTime < again[0].StartTime && SamePart(beatmap, o.StartTime, to)).OrderBy(o => o.StartTime).TakeLast(NEARBY)
                                .Select(h => (inTheMap.GetValueOrDefault(h, h.Type), h.StartTime)).ToArray();

            int last = LastOfLeadIn(again, missed);
            var colours = Find(again.Select(h => (inTheMap[h], h.Type, h.StartTime)).ToArray(), random, last, nearby);

            string? wayNow = null;

            // Whether the missed one is the other colour than the one before it is all that can be another way.
            if (other != null && last >= 0 && last + 1 < again.Length && again[last + 1].StartTime <= missed + 1)
            {
                for (int i = 0; i <= last; i++)
                    colours[i] = colours[i] == HitType.Centre ? HitType.Rim : HitType.Centre;

                wayNow = colours[last] == colours[last + 1] ? "same colour" : "other colour";
            }

            for (int i = 0; i < again.Length; i++)
                again[i].Type = colours[i];

            return new NotesMoved(again[0], SameFrom: last > 0 ? again[last].StartTime : null, Other: wayNow);
        }

        /// <summary>
        /// Finds other colours for notes that follow each other.
        /// </summary>
        /// <param name="notes">The notes: their colour in the map, the one they have now, and when they are.</param>
        /// <param name="random">What picks the colours.</param>
        /// <param name="last">The last note of the lead-in. After it colours change where they did. Null if there's nothing to keep.</param>
        /// <param name="nearby">Notes the map has before them, which say how it goes there.</param>
        /// <returns>The new colours.</returns>
        public static HitType[] Find((HitType colour, HitType now, double time)[] notes, Random random, int? last = null, (HitType colour, double time)[]? nearby = null)
        {
            var known = Enumerable.Range(1, Math.Max(0, (nearby?.Length ?? 0) - 1))
                                  .Select(n => (gap: nearby![n].time - nearby[n - 1].time, change: nearby[n].colour != nearby[n - 1].colour)).ToArray();

            HitType[] best = notes.Select(n => n.now).ToArray();
            int most = 0;

            // Which notes change colour from the one before, by how long after it they come: a change in a fast stream is harder than one after a rest.
            var byGap = Enumerable.Range(1, notes.Length - 1).Where(n => n <= (last ?? notes.Length)).OrderBy(gapBefore).ToArray();

            // As different as chance makes it: always the opposite of everything would only be one other way to play it.
            for (int i = 0; i < attempts && most * 2 < notes.Length; i++)
            {
                bool[] changes = notes.Select((n, j) => j > 0 && n.colour != notes[j - 1].colour).ToArray();

                for (int start = 0; start < byGap.Length;)
                {
                    int end = start + 1;

                    while (end < byGap.Length && gapBefore(byGap[end]) <= gapBefore(byGap[start]) * same_rhythm)
                        end++;

                    double shortest = gapBefore(byGap[start]), longest = gapBefore(byGap[end - 1]);

                    // With what the map has at that rhythm just before: two notes alone would be the same pattern every time.
                    bool[] here = byGap[start..end].Select(n => notes[n].colour != notes[n - 1].colour)
                                                   .Concat(known.Where(k => k.gap >= shortest / same_rhythm && k.gap <= longest * same_rhythm).Select(k => k.change)).ToArray();
                    random.Shuffle(here);

                    for (int j = start; j < end; j++)
                        changes[byGap[j]] = here[j - start];

                    start = end;
                }

                var colours = new HitType[notes.Length];
                colours[0] = random.Next(2) == 0 ? HitType.Centre : HitType.Rim;

                for (int n = 1; n < notes.Length; n++)
                    colours[n] = changes[n] ? other(colours[n - 1]) : colours[n - 1];

                int different = colours.Where((c, n) => c != notes[n].now).Count();

                if (different > most)
                    (most, best) = (different, colours);
            }

            return best;

            double gapBefore(int n) => notes[n].time - notes[n - 1].time;

            static HitType other(HitType type) => type == HitType.Centre ? HitType.Rim : HitType.Centre;
        }
    }
}
