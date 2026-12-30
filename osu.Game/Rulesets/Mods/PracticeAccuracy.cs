// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// How accurate the player has to be in each part of a Practice map: a hit that's further off counts as a miss there (2026-12-24: "it uses different levels of acuracy to cound a miss based
    /// on something for the sections"). It comes from how far off their hits usually are, and from how likely they get through the part.
    /// </summary>
    /// <remarks>
    /// In the record this was made on, notes that were hit far off were only a little more likely to be missed the next time (osu! 5% against 4%), but they were off again (47 ms against 25). So it's for
    /// the timing itself, and not worth making a part much harder that isn't passed yet. What they can pass gets stricter, until they pass it half of the time, when a try says and teaches the most.
    /// <para>
    /// Where they don't pass it that often, only hits counted as misses that they hardly ever make, so it did nothing in nearly all parts: 2 of 100 rewinds (2026-12-30: "at 7% accuracy i find it that i dont
    /// do no mistakes because of accuracy", "the rule should be to help improvement to the player"). There any hit will do now until something is missed, and then it's <see cref="AfterMiss"/>.
    /// </para>
    /// <para>
    /// There are no steps and no limits (2026-12-29: "why should it not be 11%", up to then it was 10%, 15%, 20%...): it's exactly as far as the player's own hits say. Hits on notes as close to each
    /// other as the part's told no better how far off they'd be there than all of the latest ones.
    /// </para>
    /// </remarks>
    public class PracticeAccuracy
    {
        /// <summary>
        /// As likely to be passed as not.
        /// </summary>
        private const double half = 0.5;

        /// <summary>
        /// How far off the latest hits were, the closest first.
        /// </summary>
        private readonly double[] offs;

        private readonly int notesBetweenMisses;

        /// <summary>
        /// How likely one note is missed.
        /// </summary>
        private readonly double missed;

        /// <summary>
        /// Takes the predicted chance of a miss to how often it was one (see <see cref="PassedAt"/>).
        /// </summary>
        private readonly double correction;

        /// <summary>
        /// The same for parts played with Hidden, on top of the other: they're missed more than they were predicted to be, so they don't get as strict.
        /// </summary>
        private readonly double hiddenCorrection;

        /// <summary>
        /// How far off the worst hit was in each of the latest passes without a miss, the closest first.
        /// </summary>
        private readonly double[] worstInPasses;

        /// <param name="offs">How far off the latest hits were, early or late alike, in what <see cref="Level"/> gets its windows in.</param>
        /// <param name="missed">How likely one note is missed at its first try.</param>
        /// <param name="predictions">The parts that were played: how likely each was predicted to be missed, and whether it was.</param>
        /// <param name="notesBetweenMisses">How many notes there are for each miss at the speed the player practises at.</param>
        /// <param name="hidden">The parts that were played with Hidden, like <paramref name="predictions"/>.</param>
        /// <param name="worstInPasses">How far off the worst hit was in each of the latest passes without a miss over notes that were tried before, without the first one after going back.</param>
        public PracticeAccuracy(IEnumerable<double> offs, double missed, IReadOnlyCollection<(double predicted, bool missed)> predictions, int notesBetweenMisses,
                                IReadOnlyCollection<(double predicted, bool missed)>? hidden = null, IEnumerable<double>? worstInPasses = null)
        {
            this.worstInPasses = (worstInPasses ?? Array.Empty<double>()).Order().ToArray();
            this.offs = offs.Order().ToArray();
            this.missed = Math.Clamp(missed, 0, 1);
            this.notesBetweenMisses = Math.Max(1, notesBetweenMisses);
            correction = correctionOf(predictions);
            hiddenCorrection = correctionOf((hidden ?? Array.Empty<(double, bool)>()).Select(p => (1 - PassedAt(p.predicted, 1), p.missed)).ToList());
        }

        /// <summary>
        /// The power that makes the predicted chances of a miss come true as often as they did, taken towards what was predicted by one part that was missed and one that wasn't.
        /// </summary>
        private static double correctionOf(IReadOnlyCollection<(double predicted, bool missed)> predictions)
        {
            if (predictions.Count == 0)
                return 1;

            double share = (predictions.Count(p => p.missed) + 1) / (predictions.Count + 2d);
            double least = 0.01, most = 10;

            for (int i = 0; i < 40; i++)
            {
                double middle = Math.Sqrt(least * most);

                if (predictions.Average(p => Math.Pow(Math.Clamp(p.predicted, 0, 1), middle)) > share)
                    least = middle;
                else
                    most = middle;
            }

            return Math.Sqrt(least * most);
        }

        /// <summary>
        /// How likely a part is passed at its first try when any hit will do.
        /// </summary>
        /// <param name="predicted">How likely it's predicted to be missed (<see cref="PracticeSpots.Spot.Predicted"/>), or null for one that isn't there for its misses.</param>
        /// <param name="notes">How many notes it has.</param>
        public double PassedAt(double? predicted, int notes) => predicted is double p ? 1 - Math.Pow(Math.Clamp(p, 0, 1), correction) : Math.Pow(1 - missed, notes);

        /// <summary>
        /// Whether a part is one the player doesn't get through half of the time as it is. In one that's here for their timing (<paramref name="predicted"/> is null) that's what it's for all the same.
        /// </summary>
        /// <inheritdoc cref="Level"/>
        public bool IsHard(double? predicted, int notes, bool hidden = false) => predicted != null && passedAt(predicted, notes, hidden) < half;

        private double passedAt(double? predicted, int notes, bool hidden)
        {
            double passed = PassedAt(predicted, notes);
            return hidden ? 1 - Math.Pow(1 - passed, hiddenCorrection) : passed;
        }

        /// <summary>
        /// How accurate the pass has to be that gets the player past what they missed in a hard part (<see cref="AccuratePass"/>): as close as every hit is in half of their passes without a miss.
        /// So half of them are good enough at once. Null if any hit will do.
        /// </summary>
        /// <param name="window">How far off a note there can be hit.</param>
        public double? AfterMiss(double window)
        {
            if (worstInPasses.Length == 0 || window <= 0)
                return null;

            // With one more that was as far off as it can be, so a few don't make it strict yet.
            double[] worst = worstInPasses.Select(w => Math.Min(w, window)).Append(window).ToArray();
            double level = 1 - at(worst, worst.Length * half - 0.5) / window;

            return Shown(level) > 0 ? level : null;
        }

        /// <summary>
        /// What's at a place in a list, also between two of them.
        /// </summary>
        private static double at(double[] list, double place)
        {
            int before = (int)Math.Max(0, place);
            return list[before] + (list[Math.Min(before + 1, list.Length - 1)] - list[before]) * (Math.Max(0, place) - before);
        }

        /// <summary>
        /// How accurate the player has to be in a part: the share of its hit window that doesn't count, from the outside in. Null if any hit will do.
        /// </summary>
        /// <param name="predicted"><inheritdoc cref="PassedAt"/></param>
        /// <param name="notes">How many notes it has that are hit in time.</param>
        /// <param name="window">How far off a note there can be hit.</param>
        /// <param name="hidden">Whether it's played with Hidden.</param>
        public double? Level(double? predicted, int notes, double window, bool hidden = false)
        {
            if (notes == 0 || window <= 0)
                return null;

            if (IsHard(predicted, notes, hidden))
                return null;

            double passed = passedAt(predicted, notes, hidden);

            // As the speed is right when one note in so many is missed, one hit in so many may be too far off, and in a long part no more than one. Fewer if it isn't passed half of the time as it is.
            double tooFar = Math.Min(1, passed / half) / Math.Max(notesBetweenMisses, notes);

            if (passed * Math.Pow(1 - tooFar, notes) > half)
                tooFar = 1 - Math.Pow(half / passed, 1d / notes);

            // Not one that far off yet: that can't be told from so few.
            if (offs.Length * tooFar < 1)
                return null;

            // Between the two hits that share is between.
            double level = 1 - at(offs, offs.Length * (1 - tooFar) - 0.5) / window;

            return Shown(level) > 0 ? level : null;
        }

        /// <summary>
        /// Whether a hit isn't accurate enough.
        /// </summary>
        /// <param name="level">How accurate it has to be, or null if any hit will do.</param>
        /// <param name="off">How far off it was, as a share of how far off it could be.</param>
        public static bool IsTooFarOff(double? level, double? off) => level is double l && off is double o && o > 1 - l + 1e-6;

        /// <summary>
        /// A level in whole percent, as the player reads it.
        /// </summary>
        public static int Shown(double level) => (int)Math.Round(level * 100, MidpointRounding.AwayFromZero);

        /// <summary>
        /// The level in words, as it's said where a part with one starts.
        /// </summary>
        public static string Describe(double level) => $"Accuracy {Shown(level)}%";
    }
}
