// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// A note hit so late that the next one was missed for it. When a spot is repeated, the one that was late has to be in time for a pass to be clean: the mistake began there,
    /// and by the note that was missed alone it would be learnt with the mistake in it (2026-12-25: "one late note causes the next mistake", "do all 3").
    /// </summary>
    /// <remarks>
    /// How late that is comes from the player's own record: where it best tells whether the next note is missed. It's a share of the time to the next note, which told as much as milliseconds
    /// did in osu! and more in mania and taiko. In the record this was made on, later than 21% of it the next one was missed 13.6% of the time and 5.0% otherwise in osu!, 17.8% and 2.9% in
    /// mania (from 42%), and 27.8% and 5.8% in taiko (from 27%). Someone whose misses don't come from that never notices any of this.
    /// It's only so at half of the places, so the record can tell whether it teaches anything that's left on another day (<see cref="PracticeHalves"/>).
    /// </remarks>
    public class LateLead
    {
        /// <summary>
        /// How many of the latest plays tell.
        /// </summary>
        private const int plays_recent = 60;

        /// <summary>
        /// How many notes there have to be on each side to tell.
        /// </summary>
        private const int fewest_notes = 30;

        /// <summary>
        /// How much better the misses have to be explained by it (as a logarithm) than by nothing. The best of many places to divide them always looks a little better: by chance alone
        /// as much as this about 1 time in 100.
        /// </summary>
        private const double least_gain = 5;

        /// <summary>
        /// Notes further apart than this aren't played after each other.
        /// </summary>
        private const double after_each_other = 1500;

        /// <summary>
        /// From how late on the next note is missed more often, as a share of the time until that one. Null if the player's misses don't come from that, or there's too little to tell.
        /// </summary>
        public double? LateFrom { get; }

        /// <summary>
        /// How early or late the player usually is, in real milliseconds.
        /// </summary>
        public double Usual { get; }

        /// <summary>
        /// How often the note after a late one was missed, and after the others.
        /// </summary>
        public (double late, double others) Missed { get; }

        /// <summary>
        /// The note that was late and the one that was missed for it, and whether it may not be late again. Null if there's none.
        /// </summary>
        public (double late, double missed, bool strict)? Now { get; private set; }

        /// <param name="pairs">For each note that was hit, how late compared with the usual, as a share of the time until the next one, and whether that one was missed.</param>
        /// <param name="usual">How early or late the player usually is, in real milliseconds.</param>
        public LateLead(IEnumerable<(double lateness, bool nextMissed)> pairs, double usual = 0)
        {
            Usual = usual;

            var latest = pairs.OrderByDescending(p => p.lateness).ToArray();
            int all = latest.Length, allMissed = latest.Count(p => p.nextMissed);
            double none = likelihood(allMissed, all), best = least_gain;

            for (int count = 1, missed = 0; count <= all / 2; count++)
            {
                missed += latest[count - 1].nextMissed ? 1 : 0;

                // Only between two that differ, and only what's late.
                if (count < fewest_notes || latest[count].lateness == latest[count - 1].lateness || latest[count - 1].lateness <= 0)
                    continue;

                double late = missed / (double)count, others = (allMissed - missed) / (double)(all - count);
                double gain = likelihood(missed, count) + likelihood(allMissed - missed, all - count) - none;

                if (late <= others || gain < best)
                    continue;

                best = gain;
                LateFrom = latest[count - 1].lateness;
                Missed = (late, others);
            }

            static double likelihood(int missed, int count)
            {
                if (missed == 0 || missed == count)
                    return 0;

                double share = missed / (double)count;
                return missed * Math.Log(share) + (count - missed) * Math.Log(1 - share);
            }
        }

        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/> of a ruleset.</param>
        public static LateLead Of(IEnumerable<string> notes)
        {
            var pairs = new List<(double lateness, bool nextMissed)>();
            var usual = new List<double>();

            foreach (var play in notes.Where(l => l.StartsWith("{\"t\":\"notes\"", StringComparison.Ordinal)).TakeLast(plays_recent).Select(PracticeHistory.Parse).OfType<JObject>())
            {
                if (play["tries"] is not JArray tries)
                    continue;

                // Notes at the same time are one: as late as the latest, and missed if one was.
                var played = tries.OfType<JArray>().Where(t => t.Count >= 4 && (double?)t[0] != null && (double?)t[3] > 0)
                                  .GroupBy(t => Math.Round((double)t[0]!)).OrderBy(g => g.Key)
                                  .Select(g => (time: g.Key, offset: g.Max(t => (double?)t[1]), missed: g.Any(t => (int?)t[2] == 1), speed: (double)g.First()[3]!)).ToArray();

                double[] offsets = played.Where(p => !p.missed && p.offset != null).Select(p => p.offset!.Value).Order().ToArray();

                if (offsets.Length < fewest_notes)
                    continue;

                double middle = offsets[offsets.Length / 2];
                usual.AddRange(offsets);

                for (int i = 0; i + 1 < played.Length; i++)
                {
                    double wait = (played[i + 1].time - played[i].time) / played[i].speed;

                    if (!played[i].missed && played[i].offset is double offset && wait < after_each_other)
                        pairs.Add(((offset - middle) / wait, played[i + 1].missed));
                }
            }

            return new LateLead(pairs, usual.Count == 0 ? 0 : usual.Order().ElementAt(usual.Count / 2));
        }

        /// <param name="offBy">How late it was hit, in the time of the song.</param>
        /// <param name="wait">How long until the next note, in the time of the song.</param>
        /// <param name="speed">The speed it was played at.</param>
        private bool isLate(double offBy, double wait, double speed) => LateFrom is double from && wait > 0 && wait / speed < after_each_other && (offBy - Usual * speed) / wait >= from;

        /// <summary>
        /// Call when a note is missed. If the one before it was late, that's what has to be right the next time. If it wasn't late this time, that's not what the miss comes from.
        /// </summary>
        /// <param name="missed">The time of the note that was missed.</param>
        /// <param name="before">The time of the note before it and how late that was hit, if it was played just before.</param>
        /// <param name="speed">The speed it was played at.</param>
        /// <param name="strict">Whether the one at a time may not be late again.</param>
        /// <returns>Whether there's another one now than before.</returns>
        public bool NoteMissed(double missed, (double time, double offBy)? before, double speed, Func<double, bool> strict)
        {
            var was = Now;

            if (before is var (time, offBy) && isLate(offBy, missed - time, speed))
                Now = (time, missed, strict(time));
            else if (before != null && Now is var (_, last, _) && Math.Abs(last - missed) < 1)
                Now = null;

            return Now != null && Now != was;
        }

        /// <summary>
        /// Whether a note that was hit is the one that may not be late again, and was.
        /// </summary>
        public bool IsLateAgain(double time, double offBy, double speed) => Now is (var late, var missed, true) && Math.Abs(late - time) < 1 && isLate(offBy, missed - late, speed);

        /// <summary>
        /// Call when a spot is done.
        /// </summary>
        public void Done() => Now = null;

        public string Says => LateFrom is double from ? $"later than {from:P0} of the time to the next note that one is missed {Missed.late:P1} of the time, {Missed.others:P1} otherwise" : "misses don't come from late notes before them";
    }

    /// <summary>
    /// Which half of the places something is tried at, to find out from the record whether it helps. A place always has the same half: it's told by the map and the time alone.
    /// </summary>
    public static class PracticeHalves
    {
        /// <summary>
        /// The half every place is in, in tests.
        /// </summary>
        public static bool? InTests { get; set; }

        /// <param name="tried">What's tried, so each has other halves.</param>
        /// <param name="map">The hash of the map the place is in.</param>
        /// <param name="time">When it is there.</param>
        public static bool Has(string tried, string map, double time)
        {
            if (InTests is bool chosen)
                return chosen;

            // FNV-1a, as string hashes are others each time the game runs.
            uint hash = 2166136261;

            foreach (char c in $"{tried}:{map}:{Math.Round(time)}")
                hash = (hash ^ c) * 16777619;

            // The lowest bits alone hardly mix.
            return ((hash ^ (hash >> 15) ^ (hash >> 23)) & 1) == 0;
        }
    }
}
