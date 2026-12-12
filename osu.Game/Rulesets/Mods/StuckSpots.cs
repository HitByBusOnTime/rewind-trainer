// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps.Timing;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Notices when a play keeps rewinding at the same spot, and has that spot repeated: slowly at first, faster after each clean pass,
    /// then at full speed until it's been clean a few times in a row. The rest of the map is never slowed down.
    /// </summary>
    public class StuckSpots
    {
        /// <summary>
        /// Misses this close together are at the same spot.
        /// </summary>
        private const double same_spot = 1000;

        /// <summary>
        /// How long to keep playing after the last thing missed at the spot, so leaving it is practised too.
        /// </summary>
        private const double follow_through = 500;

        /// <summary>
        /// How late after the end of an object anything in it can still be judged, at the least.
        /// </summary>
        private const double least_late_margin = 250;

        /// <summary>
        /// The furthest a rewind into a learnt spot is moved back to the spot's start.
        /// </summary>
        private const double most_moved_back = 1500;

        private const double speed_step = 0.1;

        /// <summary>
        /// A spot which stays too hard gets slower still, but never slower than this.
        /// </summary>
        public const double SLOWEST_SPEED = 0.5;

        /// <summary>
        /// Close enough to full speed to just play it at full speed.
        /// </summary>
        private const double nearly_full_speed = 0.97;

        /// <summary>
        /// At full speed, a miss only slows the spot down again when a clean pass has become less likely than this. Otherwise it's tried again.
        /// </summary>
        private const double chance_to_stay_at_full_speed = 0.3;

        /// <summary>
        /// How much slower a measured speed gets at the least after being stuck at it.
        /// </summary>
        private const double least_slower = 0.05;

        private readonly IReadOnlyList<HitObject> objects;
        private readonly IReadOnlyList<BreakPeriod> breaks;
        private readonly double rewindBy;
        private readonly int rewindsBeforeSlowing;
        private readonly double slowSpeed;
        private readonly int cleanPassesNeeded;
        private readonly bool measureSpeed;

        /// <summary>
        /// What the player has shown they can do at the spot being repeated. Kept for the practice record even when the speed goes in fixed steps.
        /// </summary>
        private MeasuredSpeed? measured;

        private double measuredSpeed;

        /// <summary>
        /// Every miss that could turn out to be at a spot, with where the try started.
        /// </summary>
        private readonly List<(double from, double missed)> tries = new List<(double from, double missed)>();

        private double landed = double.NegativeInfinity;

        private readonly List<double> misses = new List<double>();
        private readonly List<(double start, double end)> learnt = new List<(double start, double end)>();

        /// <summary>
        /// Speed steps above the first slow speed. Below zero for a spot that was still too hard at that speed.
        /// </summary>
        private int step;

        private int missesAtThisSpeed;

        private double start;
        private double end;

        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="breaks">The beatmap's breaks.</param>
        /// <param name="rewindBy">The rewind distance.</param>
        /// <param name="rewindsBeforeSlowing">How many rewinds at one spot make it slow down.</param>
        /// <param name="slowSpeed">The speed a spot slows down to at first, where 1 is full speed.</param>
        /// <param name="cleanPassesNeeded">How many clean passes in a row at full speed let the map go on.</param>
        /// <param name="measureSpeed">Whether to work out the speed from the player's tries instead of using <paramref name="slowSpeed"/> and fixed steps.</param>
        public StuckSpots(IReadOnlyList<HitObject> objects, IReadOnlyList<BreakPeriod> breaks, double rewindBy, int rewindsBeforeSlowing, double slowSpeed, int cleanPassesNeeded,
                          bool measureSpeed = false)
        {
            this.measureSpeed = measureSpeed;
            this.objects = objects;
            this.breaks = breaks;
            this.rewindBy = rewindBy;
            this.rewindsBeforeSlowing = rewindsBeforeSlowing;
            this.slowSpeed = slowSpeed;
            this.cleanPassesNeeded = cleanPassesNeeded;
        }

        /// <summary>
        /// Whether a spot is being repeated.
        /// </summary>
        public bool Repeating { get; private set; }

        /// <summary>
        /// The speed to play at now, where 1 is full speed.
        /// </summary>
        public double Speed => !Repeating ? 1 : measureSpeed ? measuredSpeed : speedAt(step);

        /// <summary>
        /// The spot being repeated, from where each pass starts to where it ends.
        /// </summary>
        public (double start, double end) Spot => (start, end);

        /// <summary>
        /// The speed at which the player would now play the spot clean about half the time, by what they've done there. Null when nothing is being repeated.
        /// </summary>
        public double? HalfCleanSpeed => measured?.HalfCleanSpeed;

        /// <summary>
        /// How many clean passes in a row the spot has had at full speed.
        /// </summary>
        public int CleanPasses { get; private set; }

        /// <summary>
        /// What to tell the player before the next pass.
        /// </summary>
        public string Description => !Repeating ? string.Empty : Speed < 1 ? $"{Math.Round(Speed * 100)}%" : $"100%  {CleanPasses + 1}/{cleanPassesNeeded}";

        /// <summary>
        /// A miss soon after a learnt spot can rewind into the middle of it, which isn't how it was practised.
        /// That made learnt spots go wrong again straight away, so start those where every pass did.
        /// </summary>
        public double FromStartOfLearnt(double landing)
        {
            foreach (var spot in learnt)
            {
                if (landing > spot.start && landing < spot.end && landing - spot.start <= most_moved_back)
                    return spot.start;
            }

            return landing;
        }

        /// <summary>
        /// Call with where each rewind after a miss goes to, which is where the next try starts.
        /// </summary>
        public void Landed(double time) => landed = time;

        /// <summary>
        /// Call for each miss, with the time of what was missed.
        /// </summary>
        /// <returns>Where to rewind to, or null for the usual place.</returns>
        public double? Missed(double time)
        {
            time = ModRewind.StartOfContaining(objects, time);

            if (Repeating)
            {
                CleanPasses = 0;

                if (time < start)
                    start = ModRewind.GetRewindTarget(objects, time, rewindBy);

                measured?.Missed(Speed, notesBetween(start, time));

                if (measured != null && measureSpeed)
                {
                    if (measuredSpeed < 1 || measured.ChanceAt(1) < chance_to_stay_at_full_speed)
                        measuredSpeed = Math.Min(measuredSpeed, orFullSpeed(measured.Best(SLOWEST_SPEED)));

                    // Someone who gets nearly to the end every time measures as just unlucky, however often it happens.
                    if (++missesAtThisSpeed >= rewindsBeforeSlowing)
                    {
                        missesAtThisSpeed = 0;
                        measuredSpeed = Math.Max(SLOWEST_SPEED, Math.Round(measuredSpeed - least_slower, 2));
                    }
                }
                else if (++missesAtThisSpeed >= rewindsBeforeSlowing)
                {
                    missesAtThisSpeed = 0;

                    if (speedAt(step) > SLOWEST_SPEED)
                        step--;
                }

                return start;
            }

            misses.Add(time);
            tries.Add((landed, time));

            var here = misses.Where(m => Math.Abs(m - time) <= same_spot).ToList();

            if (here.Count < rewindsBeforeSlowing)
                return null;

            Repeating = true;
            step = 0;
            missesAtThisSpeed = 0;
            CleanPasses = 0;
            start = FromStartOfLearnt(ModRewind.GetRewindTarget(objects, here.Min(), rewindBy));
            end = endOfSpot(here.Max());

            measured = new MeasuredSpeed(notesBetween(start, end));

            foreach (var (from, missed) in tries.Where(t => Math.Abs(t.missed - time) <= same_spot))
                measured.Missed(1, notesBetween(Math.Max(from, start), missed));

            measuredSpeed = orFullSpeed(measured.Best(SLOWEST_SPEED));

            return start;
        }

        /// <summary>
        /// Call as the map plays, with how far it has got. Reaching the end of the spot means a pass without a miss.
        /// </summary>
        /// <returns>Where to rewind to for the next pass, or null to play on.</returns>
        public double? Played(double time)
        {
            if (!Repeating || time < end)
                return null;

            missesAtThisSpeed = 0;
            measured?.Passed(Speed);

            if (Speed < 1)
            {
                // At least halfway up to full speed, and further if the player has shown they can.
                if (measured != null && measureSpeed)
                    measuredSpeed = orFullSpeed(Math.Max(measured.Best(SLOWEST_SPEED), Math.Round((measuredSpeed + 1) / 2, 2)));
                else
                    step++;

                return start;
            }

            if (++CleanPasses < cleanPassesNeeded)
                return start;

            // Learnt. Getting stuck here again takes as many rewinds as it did the first time.
            Repeating = false;
            measured = null;
            learnt.Add((start, end));
            misses.RemoveAll(m => m >= start && m <= end);
            tries.RemoveAll(t => t.missed >= start && t.missed <= end);
            return null;
        }

        private int notesBetween(double from, double to) => objects.Count(o => o.StartTime >= from && o.StartTime < to);

        private static double orFullSpeed(double speed) => speed >= nearly_full_speed ? 1 : speed;

        private double speedAt(int step)
        {
            double speed = Math.Round(slowSpeed + step * speed_step, 2);

            return Math.Clamp(speed, SLOWEST_SPEED, 1);
        }

        /// <summary>
        /// A little after the last thing missed, but not into a break or past the end of the map:
        /// the game skips breaks and shows the results by itself.
        /// </summary>
        private double endOfSpot(double lastMiss)
        {
            var missed = objects.Where(o => o.StartTime <= lastMiss && o.GetEndTime() >= lastMiss).ToList();

            double missedEnd = missed.Select(o => o.GetEndTime()).DefaultIfEmpty(lastMiss).Max();
            double judged = missed.Select(judgedBy).DefaultIfEmpty(lastMiss).Max();

            double latest = missedEnd + follow_through;

            foreach (var breakPeriod in breaks)
            {
                if (breakPeriod.StartTime >= missedEnd)
                    latest = Math.Min(latest, breakPeriod.StartTime);
            }

            latest = Math.Min(latest, objects.Max(judgedBy));

            return Math.Max(latest, judged);
        }

        private static double judgedBy(HitObject hitObject) => hitObject.GetEndTime() + Math.Max(least_late_margin, ModRewind.LateHitMargin(hitObject));
    }
}
