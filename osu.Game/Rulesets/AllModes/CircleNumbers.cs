// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Legacy;

namespace osu.Game.Rulesets.AllModes
{
    /// <summary>
    /// Where the numbers on the circles start again at 1 in a map made for taiko or mania. Those modes have no numbers, so their maps don't say, and in osu! they went on counting
    /// through the whole song (2026-12-23: "the auto made maps for osu show circles that are 100, 37 which is not normal map behavior").
    /// </summary>
    /// <remarks>
    /// As in the 411 osu! maps the player has: a new combo comes on the first beat of a measure (66% of them), once a measure more often than anything else, with 4 circles in the middle map
    /// and not more than 8 in 95% of its combos. All 262 mania maps there and 84 of 88 taiko maps would count to more than 30.
    /// </remarks>
    internal static class CircleNumbers
    {
        /// <summary>
        /// A measure with fewer notes goes on in the next one, or a slow map would be 1, 1, 1.
        /// </summary>
        private const int fewest = 3;

        /// <summary>
        /// A measure with more notes is split at its beats.
        /// </summary>
        private const int most = 8;

        /// <summary>
        /// Notes are saved at whole milliseconds, so one on a beat can be just before it.
        /// </summary>
        private const double rounding = 3;

        /// <summary>
        /// The same notes, numbered. They're copies, as the map's own notes are used in the other modes too.
        /// </summary>
        public static IReadOnlyList<HitObject> For(IEnumerable<HitObject> objects, ControlPointInfo timing)
        {
            var sorted = objects.OrderBy(h => h.StartTime).ToList();
            bool[] first = FirstOfCombo(sorted.Select(h => h.StartTime).ToList(), timing);
            return sorted.Select((h, i) => copyOf(h, first[i])).ToList();
        }

        /// <summary>
        /// Which notes are a 1.
        /// </summary>
        /// <param name="starts">When the notes start, in order.</param>
        /// <param name="timing">The map's timing.</param>
        public static bool[] FirstOfCombo(IReadOnlyList<double> starts, ControlPointInfo timing)
        {
            bool[] result = new bool[starts.Count];
            int inCombo = 0;

            for (int from = 0; from < starts.Count;)
            {
                var point = timing.TimingPointAt(starts[from] + rounding);
                int beats = Math.Max(1, point.TimeSignature.Numerator);
                double length = lengthOf(point.BeatLength * beats);

                double measures(int note) => (starts[note] - point.Time + rounding) / length;
                double measure = Math.Floor(measures(from));

                int to = from + 1;
                while (to < starts.Count && timing.TimingPointAt(starts[to] + rounding) == point && Math.Floor(measures(to)) == measure)
                    to++;

                int pieceOf(int note, int pieces) => (int)((measures(note) - measure) * pieces);

                // Whole, then in halves, then by the beat, as far as it takes.
                int pieces = Enumerable.Range(1, beats).Where(p => beats % p == 0)
                                       .FirstOrDefault(p => Enumerable.Range(from, to - from).GroupBy(note => pieceOf(note, p)).All(g => g.Count() <= most), beats);

                for (int note = from; note < to; note++)
                {
                    bool newPiece = note == from || pieceOf(note, pieces) != pieceOf(note - 1, pieces);
                    bool afterRest = note == 0 || starts[note] - starts[note - 1] > length + rounding;

                    if (afterRest || (newPiece && inCombo >= fewest))
                    {
                        result[note] = true;
                        inCombo = 0;
                    }

                    inCombo++;
                }

                from = to;
            }

            return result;
        }

        /// <summary>
        /// Some maps set a tempo many times too fast or too slow, to change how fast the notes scroll.
        /// </summary>
        private static double lengthOf(double measure)
        {
            while (measure < 1000)
                measure *= 2;

            while (measure > 4000)
                measure /= 2;

            return measure;
        }

        private static HitObject copyOf(HitObject hitObject, bool newCombo) => hitObject switch
        {
            ConvertHitCircle circle => new ConvertHitCircle
            {
                StartTime = circle.StartTime,
                Position = circle.Position,
                LegacyType = circle.LegacyType,
                Samples = circle.Samples,
                NewCombo = newCombo,
            },
            ConvertSlider slider => new ConvertSlider
            {
                StartTime = slider.StartTime,
                Position = slider.Position,
                LegacyType = slider.LegacyType,
                Samples = slider.Samples,
                Path = slider.Path,
                RepeatCount = slider.RepeatCount,
                NodeSamples = slider.NodeSamples,
                SliderVelocityMultiplier = slider.SliderVelocityMultiplier,
                GenerateTicks = slider.GenerateTicks,
                Velocity = slider.Velocity,
                NewCombo = newCombo,
            },
            // A spinner has no number.
            _ => hitObject,
        };
    }
}
