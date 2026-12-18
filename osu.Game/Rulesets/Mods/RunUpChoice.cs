// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Development;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Chooses how many notes a rewind goes back for each place that's missed: as many as teach this player the most in the time they take.
    /// </summary>
    /// <remarks>
    /// What counts is whether a place goes right the first time in the next play of the map. The record couldn't tell which run-up is best at that: 2,600 rewinds showed that a short one is got through
    /// more often, but not that any of them made the next play go better, and the player never chose between them for the same kind of place. So each place gets one of a few, more often the ones that
    /// look better, and what happens there the next time says how good it was. While nothing is clear they all get a chance, and once something is, the best one is nearly always used.
    /// </remarks>
    public class RunUpChoice
    {
        /// <summary>
        /// How many notes it can go back, far enough apart to show a difference.
        /// </summary>
        public static readonly IReadOnlyList<int> OPTIONS = new[] { 2, 4, 8 };

        /// <summary>
        /// Always this many, so tests know where a rewind lands.
        /// </summary>
        public static int? AlwaysInTests { get; set; } = DebugUtils.IsNUnitRunning ? 4 : null;

        /// <summary>
        /// Misses this close together (in the song's time) are of the same place, which keeps its run-up for the rest of the play.
        /// </summary>
        private const double same_place = 1000;

        /// <summary>
        /// How many places (and tries) the average of all options counts for, until there's more to go by for one of them.
        /// </summary>
        private const double like_the_others = 10;

        /// <summary>
        /// What to expect without any record, from the plays this was made from.
        /// </summary>
        private const double usually_right_next_time = 0.85;

        private const double usually_got_through = 0.65;

        /// <summary>
        /// How often a missed place would go right the next time without practising it. The map plays at the speed where some notes are missed by chance, so many of them aren't hard at all.
        /// There's no way to measure it, as every miss is practised. It's surely no less than this, and only what's on top of it was learnt.
        /// </summary>
        private const double right_anyway = 0.5;

        private readonly Dictionary<int, Count> nextPlay = OPTIONS.ToDictionary(o => o, _ => new Count());
        private readonly Dictionary<int, Count> tries = OPTIONS.ToDictionary(o => o, _ => new Count());
        private readonly List<(double time, int notes)> chosen = new List<(double time, int notes)>();

        private readonly double lostPerRewind;
        private readonly int notesBetweenMisses;
        private readonly Random random;

        private class Count
        {
            public double Good;
            public double All;
        }

        /// <param name="lostPerRewind">How long a rewind takes before the run-up starts, in real time.</param>
        /// <param name="notesBetweenMisses">How many notes there are between two misses of the map. Playing those is needed to get to the next place to learn.</param>
        /// <param name="random">Where the chances come from.</param>
        public RunUpChoice(double lostPerRewind, int notesBetweenMisses, Random? random = null)
        {
            this.lostPerRewind = lostPerRewind;
            this.notesBetweenMisses = notesBetweenMisses;
            this.random = random ?? Random.Shared;
        }

        /// <summary>
        /// The option closest to a run-up that was played.
        /// </summary>
        public static int OptionFor(int notes) => OPTIONS.OrderBy(o => Math.Abs(Math.Log((double)Math.Max(1, notes) / o))).First();

        /// <summary>
        /// Adds how a place went in the next play, after it was practised with a run-up in this one.
        /// </summary>
        /// <param name="notes">One of the <see cref="OPTIONS"/>.</param>
        /// <param name="right">Whether it was hit at the first try.</param>
        /// <param name="weight">How much it says about the run-up.</param>
        public void NextPlayWent(int notes, bool right, double weight = 1) => add(nextPlay[notes], right, weight);

        /// <summary>
        /// Adds whether the player got through the missed note on the next try after a rewind. Each time they don't takes another one.
        /// </summary>
        /// <inheritdoc cref="NextPlayWent"/>
        public void TryWent(int notes, bool through, double weight = 1) => add(tries[notes], through, weight);

        private static void add(Count count, bool good, double weight)
        {
            count.All += weight;

            if (good)
                count.Good += weight;
        }

        /// <summary>
        /// What was chosen for a place in this play, or null if nothing was yet.
        /// </summary>
        public int? ChosenFor(double missed)
        {
            foreach (var c in chosen.OrderBy(c => Math.Abs(c.time - missed)))
                return Math.Abs(c.time - missed) <= same_place ? c.notes : null;

            return null;
        }

        /// <summary>
        /// How many notes to go back for something that was missed.
        /// </summary>
        /// <param name="missed">When it starts.</param>
        /// <param name="landing">Where it lands for a number of notes.</param>
        /// <param name="gap">The usual time between notes there.</param>
        /// <param name="speed">The speed of the music.</param>
        public int NotesFor(double missed, Func<int, double> landing, double gap, double speed)
        {
            if (ChosenFor(missed) is int already)
                return already;

            int best = AlwaysInTests ?? OPTIONS[0];
            double most = double.NegativeInfinity;
            double last = double.NaN;

            foreach (int notes in AlwaysInTests == null ? OPTIONS : Array.Empty<int>())
            {
                double runUp = (missed - landing(notes)) / speed;

                // There may be nothing more to go back to, or no place to start in between.
                if (runUp == last)
                    continue;

                last = runUp;

                // Not the likeliest value but any that's still possible, so an option gets as many chances as it has of being the best.
                double worth = LearntPerMinute(chanceOf(nextPlay[notes], nextPlay, usually_right_next_time), chanceOf(tries[notes], tries, usually_got_through), runUp, gap / speed);

                if (worth <= most)
                    continue;

                best = notes;
                most = worth;
            }

            chosen.Add((missed, best));
            return best;
        }

        /// <summary>
        /// How many more places go right the next time for each minute of playing. A long run-up has to make up for the time it takes away from the places after it.
        /// </summary>
        /// <param name="rightNextTime">The chance that a place goes right at the first try in the next play.</param>
        /// <param name="gotThrough">The chance to get through it with each try.</param>
        /// <param name="runUp">How long the run-up is, in real time.</param>
        /// <param name="gap">The usual time between notes, in real time.</param>
        public double LearntPerMinute(double rightNextTime, double gotThrough, double runUp, double gap)
            => Math.Max(0.01, rightNextTime - right_anyway) / (notesBetweenMisses * gap + (lostPerRewind + runUp) / Math.Max(0.05, gotThrough)) * 60000;

        /// <summary>
        /// What's known about each option, for the game's log.
        /// </summary>
        public string Description => string.Join(", ", OPTIONS.Select(o => $"{o} notes: right next time {mean(nextPlay[o], nextPlay, usually_right_next_time):P0} of {nextPlay[o].All:N0}, "
                                                                           + $"got through {mean(tries[o], tries, usually_got_through):P0} of {tries[o].All:N0}"));

        private static double mean(Count count, Dictionary<int, Count> all, double usually) => (count.Good + like_the_others * average(all, usually)) / (count.All + like_the_others);

        private static double average(Dictionary<int, Count> all, double usually) => (all.Values.Sum(c => c.Good) + like_the_others * usually) / (all.Values.Sum(c => c.All) + like_the_others);

        /// <summary>
        /// A random value of what the chance can be, from what's known.
        /// </summary>
        private double chanceOf(Count count, Dictionary<int, Count> all, double usually)
        {
            double usual = average(all, usually);

            double good = gamma(count.Good + like_the_others * usual);
            double bad = gamma(count.All - count.Good + like_the_others * (1 - usual));

            return good / (good + bad);
        }

        /// <summary>
        /// A random value from the gamma distribution (Marsaglia and Tsang's method). Two of them make one of a beta distribution, which is what a chance can be after some tries.
        /// </summary>
        private double gamma(double shape)
        {
            if (shape < 1)
                return gamma(shape + 1) * Math.Pow(1 - random.NextDouble(), 1 / Math.Max(0.01, shape));

            double d = shape - 1 / 3d;
            double c = 1 / Math.Sqrt(9 * d);

            while (true)
            {
                double x = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                double v = Math.Pow(1 + c * x, 3);

                if (v > 0 && Math.Log(1 - random.NextDouble()) < 0.5 * x * x + d - d * v + d * Math.Log(v))
                    return d * v;
            }
        }
    }
}
