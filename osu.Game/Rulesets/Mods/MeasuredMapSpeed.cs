// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Works out how fast the player can play the map they're playing: the speed at which they'd miss about once in a chosen number of notes,
    /// from how many notes they hit between misses, how fast, and how steady their timing is. The map follows that speed a little at a time, up and down,
    /// but not above the fastest speed they've shown they can keep up. Normal speed is nothing special: it's only where a map never played before starts.
    /// Single spots which are too hard at that speed are for <see cref="StuckSpots"/>.
    /// </summary>
    /// <remarks>
    /// Works like <see cref="MeasuredSpeed"/>, for the map as it goes on instead of one spot: keeps how likely each possible speed is, and updates that
    /// with every note. Older notes count for less, as parts of a map differ. Speeds are compared by their ratio: 200% is as far from 100% as 50% is.
    /// </remarks>
    public class MeasuredMapSpeed
    {
        // The range only says which answers are looked at. Nobody plays ten times as fast.
        private const double lowest = 0.25;
        private const double highest = 10;
        private const double grid = 0.01;

        /// <summary>
        /// Before any notes: normal speed, give or take a lot.
        /// </summary>
        private const double expected_spread = 0.25;

        /// <summary>
        /// When an earlier play of the same map already showed a speed.
        /// </summary>
        private const double known_spread = 0.15;

        /// <summary>
        /// How much faster (as a ratio) makes misses e times as common.
        /// </summary>
        private const double steepness = 0.12;

        /// <summary>
        /// How much the right speed may change from one note to the next, and around a miss, which often means a harder part.
        /// </summary>
        private const double spread_per_note = 0.02;

        private const double spread_per_miss = 0.05;

        /// <summary>
        /// The most the speed changes by with a single note, up or down, so the music doesn't lurch. Too small a change to hear.
        /// </summary>
        private const double most_per_note = 0.01;

        /// <summary>
        /// The most a miss slows the map down by. The music has stopped then, so it may be more.
        /// </summary>
        private const double most_slower_per_miss = 0.05;

        /// <summary>
        /// A hit further off than this many times the player's usual unsteadiness is a shaky one. Timing gets less steady before notes are missed.
        /// </summary>
        private const double shaky = 2;

        /// <summary>
        /// The share of hits which are that far off when nothing is wrong, until there are enough of the player's own to tell.
        /// </summary>
        private const double expected_shaky_share = 0.05;

        /// <summary>
        /// How much of a miss a shaky hit is.
        /// </summary>
        private const double shaky_worth = 0.3;

        /// <summary>
        /// How many hits it takes to know the player's usual timing.
        /// </summary>
        private const int hits_to_know_timing = 20;

        /// <summary>
        /// How far the map may go over what the player kept up in an earlier play, so they can get faster from one play to the next.
        /// </summary>
        private const double most_over_earlier = 1.1;

        /// <summary>
        /// How many notes have to be missed, after keeping up a speed, before that's the top speed. A single miss may be bad luck.
        /// </summary>
        private const int misses_at_top = 2;

        /// <summary>
        /// How many times the chosen number of notes have to be hit in a row at the top speed before that goes up, and by how much.
        /// </summary>
        private const int clean_runs_to_raise = 3;

        private const double raise_by = 1.05;

        /// <summary>
        /// Misses closer together than this are at one hard spot, which is for <see cref="StuckSpots"/>. It says no more about the rest of the map than a single miss.
        /// </summary>
        private const double same_spot = 1000;

        private readonly int notesBetweenMisses;
        private readonly Dictionary<double, double> weights = new Dictionary<double, double>();

        private double[] likelihood;
        private double exactSpeed = 1;
        private double furthest = double.NegativeInfinity;

        private readonly Queue<(double speed, double weight)> run = new Queue<(double speed, double weight)>();
        private double lastSpot = double.NegativeInfinity;
        private int missesSinceKept;
        private double cleanAtTopSpeed;

        /// <summary>
        /// The speed which the map doesn't go over, or null while there's nothing to tell it from.
        /// </summary>
        private double? limit;

        private readonly List<double> playedAt = new List<double>();

        // The player's usual timing, in real milliseconds.
        private int timed;
        private int shakyHits;
        private double averageOffset;
        private double squaredOffsets;
        private double furthestTimed = double.NegativeInfinity;

        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="notesBetweenMisses">How many notes there should be between misses, on average.</param>
        /// <param name="earlierSpeed">The <see cref="UsualSpeed"/> of the last play, if there was one. The map starts at this speed.</param>
        /// <param name="earlierKeptUp">The <see cref="KeptUp"/> of the last play, if there was one.</param>
        public MeasuredMapSpeed(IEnumerable<HitObject> objects, int notesBetweenMisses, double? earlierSpeed = null, double? earlierKeptUp = null)
        {
            this.notesBetweenMisses = notesBetweenMisses;

            earlierSpeed ??= earlierKeptUp;
            KeptUp = earlierKeptUp;

            if (earlierKeptUp != null)
                limit = playable(earlierKeptUp.Value * most_over_earlier);

            // What the player could do last time doesn't have to be found out again.
            exactSpeed = Math.Min(playable(earlierSpeed ?? 1), playable(earlierKeptUp ?? highest));

            double expected = Math.Log(exactSpeed);
            double spread = earlierSpeed == null ? expected_spread : known_spread;

            likelihood = Enumerable.Range(0, (int)Math.Round((Math.Log(highest) - Math.Log(lowest)) / grid) + 1).Select(i => bell(logSpeedAt(i) - expected, spread)).ToArray();
            normalise(likelihood);

            double[] starts = objects.Select(o => o.StartTime).Distinct().Order().ToArray();
            Interval = MedianInterval(starts);

            // A note after a long wait says little about how fast the player is.
            for (int i = 0; i < starts.Length; i++)
                weights[starts[i]] = i == 0 || Interval == null ? 1 : Math.Min(1, Interval.Value / (starts[i] - starts[i - 1]));
        }

        /// <summary>
        /// The time between notes in the middle of all of them, at normal speed.
        /// </summary>
        public double? Interval { get; }

        /// <summary>
        /// The speed to play at now, in whole percents, where 1 is normal speed.
        /// </summary>
        public double Speed => Math.Round(exactSpeed, 2);

        /// <summary>
        /// The speed at which the player would miss once in the chosen number of notes, by what they've done so far.
        /// </summary>
        public double Estimate => Math.Exp(likelihood.Select((l, i) => l * logSpeedAt(i)).Sum());

        /// <summary>
        /// The fastest speed the player has kept up: the average over the chosen number of notes hit in a row. The last play's until there's one in this play,
        /// or null if there's none at all. Nobody keeps getting faster forever, so from the second note missed after it, the map doesn't go over this any more,
        /// unless the player goes on at it for long without a miss.
        /// </summary>
        public double? KeptUp { get; private set; }

        /// <summary>
        /// The speed the map played at on average, once it had found the player's speed: over the later half of the notes hit. Null after only a few.
        /// </summary>
        public double? UsualSpeed => playedAt.Count < hits_to_know_timing ? null : playedAt.Skip(playedAt.Count / 2).Average();

        /// <summary>
        /// Whether the map plays as fast as it may.
        /// </summary>
        public bool AtTopSpeed => Speed >= limit;

        private bool keptUpInThisPlay;

        /// <summary>
        /// Call for each note hit, with its time. Notes hit together count as one, and ones already hit before a rewind don't count again.
        /// </summary>
        public void Hit(double time)
        {
            if (time <= furthest)
                return;

            furthest = time;

            double weight = weights.GetValueOrDefault(time, 1);
            keepUp(Speed, weight);
            playedAt.Add(Speed);
            playOnAtTopSpeed(weight);

            // Nothing at a spot that was missed counts after that, not only the misses. Otherwise the hits there would make the player look better than they are.
            if (time > lastSpot + same_spot)
                update(misses => Math.Exp(-weight * misses), spread_per_note);

            followEstimate(1 - most_per_note);
        }

        /// <summary>
        /// Call for each hit that was timed, with the time of the note and how far off it was in real milliseconds. Shakier timing than usual for the player slows
        /// the map down before they miss, and steady timing lets it get faster. Notes hit together count as one, and only the starts of the beatmap's objects count.
        /// </summary>
        public void Timed(double time, double offset)
        {
            if (time <= furthestTimed || !weights.ContainsKey(time))
                return;

            furthestTimed = time;

            if (timed >= hits_to_know_timing)
            {
                bool isShaky = Math.Abs(offset - averageOffset) > shaky * Math.Sqrt(squaredOffsets / (timed - 1));
                double usualShare = (shakyHits + expected_shaky_share * hits_to_know_timing) / timed;

                update(misses => Math.Exp(-misses * notesBetweenMisses * usualShare * shaky_worth) * (isShaky ? Math.Pow(misses, shaky_worth) : 1), 0);

                if (isShaky)
                    shakyHits++;
            }

            timed++;
            double difference = offset - averageOffset;
            averageOffset += difference / timed;
            squaredOffsets += difference * (offset - averageOffset);
        }

        /// <summary>
        /// The top speed may be from a part that was harder than the rest. Going on for long without a miss at it shows that, as it's very unlikely at the player's real limit.
        /// </summary>
        private void playOnAtTopSpeed(double weight)
        {
            cleanAtTopSpeed = AtTopSpeed ? cleanAtTopSpeed + weight : 0;

            if (cleanAtTopSpeed < clean_runs_to_raise * notesBetweenMisses)
                return;

            limit = playable(limit!.Value * raise_by);
            cleanAtTopSpeed = 0;
        }

        private void followEstimate(double mostSlower)
        {
            double wanted = playable(Math.Min(Estimate, limit ?? highest), false);

            exactSpeed = Math.Clamp(wanted, exactSpeed * mostSlower, exactSpeed * (1 + most_per_note));
        }

        /// <summary>
        /// Call for each miss, with the time of what was missed.
        /// </summary>
        public void Missed(double time)
        {
            run.Clear();
            cleanAtTopSpeed = 0;

            // Missing the same spot again, or something hit before, says nothing new about the map.
            if (time <= Math.Max(furthest, lastSpot + same_spot))
                return;

            lastSpot = time;
            update(misses => 1 - Math.Exp(-misses), spread_per_miss);

            if (keptUpInThisPlay && ++missesSinceKept == misses_at_top)
                limit = playable(KeptUp!.Value);

            // Never faster after a miss.
            double before = exactSpeed;
            followEstimate(1 - most_slower_per_miss);
            exactSpeed = Math.Min(exactSpeed, before);
        }

        /// <summary>
        /// Call when a spot that was repeated is learnt, with the speed it was played clean at and how many notes it has. The map goes on at that speed.
        /// </summary>
        public void Learnt(double speed, int notes)
        {
            exactSpeed = Math.Min(playable(speed), limit ?? highest);

            for (int i = 0; i < notes; i++)
                update(misses => Math.Exp(-misses), spread_per_note);
        }

        /// <param name="speed">Any speed.</param>
        /// <param name="rounded">In whole percents, like <see cref="Speed"/>.</param>
        private static double playable(double speed, bool rounded = true) => Math.Clamp(rounded ? Math.Round(speed, 2) : speed, StuckSpots.SLOWEST_SPEED, highest);

        private void keepUp(double speed, double weight)
        {
            run.Enqueue((speed, weight));

            while (run.Sum(n => n.weight) - run.Peek().weight >= notesBetweenMisses)
                run.Dequeue();

            double notes = run.Sum(n => n.weight);

            if (notes < notesBetweenMisses)
                return;

            double average = run.Sum(n => n.speed * n.weight) / notes;

            KeptUp = keptUpInThisPlay ? Math.Max(KeptUp!.Value, average) : average;
            keptUpInThisPlay = true;
        }

        public static double? MedianInterval(IReadOnlyList<double> starts)
        {
            var intervals = starts.Zip(starts.Skip(1), (a, b) => b - a).Order().ToList();

            return intervals.Count == 0 ? null : intervals[intervals.Count / 2];
        }

        /// <param name="probability">How likely what happened is, given how many misses a note has on average at a possible speed.</param>
        /// <param name="spread">How much the right speed may have changed since.</param>
        private void update(Func<double, double> probability, double spread)
        {
            double played = Math.Log(Speed);

            int reach = (int)Math.Ceiling(spread * 4 / grid);
            double[] drift = reach == 0 ? new[] { 1d } : Enumerable.Range(-reach, reach * 2 + 1).Select(d => bell(d * grid, spread)).ToArray();
            normalise(drift);

            double[] updated = new double[likelihood.Length];

            for (int i = 0; i < likelihood.Length; i++)
            {
                double misses = Math.Min(Math.Exp((played - logSpeedAt(i)) / steepness) / notesBetweenMisses, 50);
                double l = likelihood[i] * probability(misses);

                for (int d = 0; d < drift.Length; d++)
                    updated[Math.Clamp(i + d - reach, 0, updated.Length - 1)] += l * drift[d];
            }

            normalise(updated);
            likelihood = updated;
        }

        private static double logSpeedAt(int index) => Math.Log(lowest) + index * grid;

        private static double bell(double distance, double spread) => Math.Exp(-0.5 * distance * distance / (spread * spread));

        private static void normalise(double[] values)
        {
            double sum = values.Sum();

            for (int i = 0; i < values.Length; i++)
                values[i] /= sum;
        }
    }
}
