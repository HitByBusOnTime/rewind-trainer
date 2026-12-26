// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Which parts of a Practice map are played with the mod Hidden: where there's a sign that the player goes by seeing each note arrive, and doesn't know the part
    /// (2026-12-26: "make it so some parts in the practice maps use the hidden mod when necesary for better improvement if there its a sign that can be more usefull for improvement on some section").
    /// </summary>
    /// <remarks>
    /// The sign is that they press late on two days where there's time enough for the hand. In the record this was made on it was the same places in osu! that were late from day to day (0.57 as
    /// correlation, once how hard they are is taken out; 0.70 among the easy ones), and what this says is late was late again on the next day: 15 ms, where everything else was 10 ms early. Among hard
    /// places late says nothing: there the hand is.
    /// It isn't one that a part was passed on one day and missed on a later one: those were missed the next time 33 to 38% of the time, and the ones passed last 33%. That's only chance.
    /// The record had no play with Hidden, so whether that helps can't be known from it. That's why only half of these places get it, always the same ones (<see cref="PracticeHalves"/>), and why the day
    /// after it they're played as usual: what was learnt has to show without it, and both halves can be compared by that.
    /// The part stays what it was otherwise: one that needs an SS or is stricter needs that with Hidden too (2026-12-26: "make it to be like SS hiden in the practice maps or 10% acuracy hidden when
    /// its needed").
    /// </remarks>
    public class HiddenSigns
    {
        /// <summary>
        /// How late the presses at a place have to be on each day next to how much the player's presses vary: chance alone does as much 1 time in 10, and 1 time in 100 on both.
        /// </summary>
        private const double needed = 1.28;

        /// <summary>
        /// How many days have to say so. Once can be a bad day.
        /// </summary>
        private const int days_needed = 2;

        /// <summary>
        /// Fewer hits than that don't tell where the middle of a play's presses is.
        /// </summary>
        private const int fewest_hits = 20;

        /// <param name="Time">When the note is in its map.</param>
        /// <param name="Late">How much later it was pressed than usual in that play, in real milliseconds.</param>
        /// <param name="Day">The day it was (<see cref="PracticeHistory.DayOf"/>).</param>
        internal record struct Press(string Map, double Time, double Late, DateTime Day);

        /// <param name="Hidden">Whether it was played with Hidden. Otherwise there was a sign too, but it was played as usual.</param>
        internal record struct Shown(string Map, double Start, double End, DateTime Day, bool Hidden);

        private readonly ILookup<string, Press> presses;
        private readonly IReadOnlyList<Shown> shown;

        /// <summary>
        /// How much the player's presses vary, in real milliseconds.
        /// </summary>
        public double Spread { get; }

        /// <param name="presses">The presses for notes that were hit at their first try, oldest first, without those made with Hidden.</param>
        /// <param name="shown">The parts there was a sign for, as they were played.</param>
        internal HiddenSigns(IEnumerable<Press> presses, IEnumerable<Shown> shown)
        {
            // The rest of a day only tells how the practice went.
            var first = presses.GroupBy(p => (p.Map, Math.Round(p.Time), p.Day)).Select(g => g.First()).ToList();

            this.presses = first.ToLookup(p => p.Map);
            this.shown = shown.ToList();

            if (first.Count > 0)
            {
                double middle = first.Average(p => p.Late);
                Spread = Math.Sqrt(first.Average(p => Math.Pow(p.Late - middle, 2)));
            }
        }

        /// <summary>
        /// Whether the player was late at some notes on each of the last days they played them, by more than chance.
        /// </summary>
        /// <param name="map">The map they're in.</param>
        /// <param name="isOne">Which they are, by when they are: only ones there's time enough for, as otherwise it's the hand that's late.</param>
        public bool IsLateAt(string map, Func<double, bool> isOne)
        {
            if (Spread <= 0)
                return false;

            var latest = presses[map].Where(p => isOne(p.Time)).GroupBy(p => p.Day).OrderBy(d => d.Key).TakeLast(days_needed).ToList();

            return latest.Count == days_needed && latest.All(d => d.Average(p => p.Late) / (Spread / Math.Sqrt(d.Count())) >= needed);
        }

        /// <summary>
        /// Whether a part is played with Hidden.
        /// </summary>
        /// <param name="spot">The part.</param>
        /// <param name="sign">Whether there's a sign for it now.</param>
        /// <param name="today">The day it is.</param>
        /// <returns>Null without a sign. False for those that aren't, but are compared with the ones that are: the other half, and the first time one is played after the day it was.</returns>
        internal bool? For(PracticeSpots.Spot spot, bool sign, DateTime today)
        {
            if (!sign)
                return null;

            var before = shown.Where(s => s.Map == spot.Map && s.Start <= spot.End && s.End >= spot.Start).ToList();

            // Once it was in a half it stays there, also when it has other notes at its ends now.
            if (!(before.Count > 0 ? before.Any(s => s.Hidden) : PracticeHalves.Has("hidden", spot.Map, spot.Start)))
                return false;

            var last = before.Where(s => s.Hidden).Select(s => s.Day).DefaultIfEmpty().Max();

            // Until a later day shows what was learnt. If that went wrong as well, it's needed again.
            return last == default || last == today || spot.LastDay > last || before.Any(s => s.Day > last);
        }

        /// <param name="plays">What each play of a ruleset started with, oldest first.</param>
        /// <param name="tries">The first tries in each, by the play's id: when the note is, and how late it was pressed in real milliseconds.</param>
        internal static HiddenSigns Of(IReadOnlyList<JObject> plays, IReadOnlyDictionary<string, IReadOnlyList<(double time, double? late)>> tries)
        {
            var presses = new List<Press>();
            var shown = new List<Shown>();

            foreach (var play in plays)
            {
                if ((string?)play["id"] is not string id || !tries.TryGetValue(id, out var played))
                    continue;

                var day = PracticeHistory.DayOf(((DateTime?)play["at"])?.ToUniversalTime() ?? default);
                var parts = partsOf(play);

                // Those it got to.
                shown.AddRange(parts.Where(p => p.Hidden != null && played.Any(t => p.Has(t.time))).Select(p => new Shown(p.Map, p.Start, p.End, day, p.Hidden!.Value)));

                var hits = played.Where(t => t.late != null).Select(t => (t.time, late: t.late!.Value, part: parts.FirstOrDefault(p => p.Has(t.time)))).Where(t => t.part?.Hidden != true).ToList();

                if (hits.Count < fewest_hits)
                    continue;

                double usual = hits.Select(t => t.late).Order().ElementAt(hits.Count / 2);

                foreach (var (time, late, part) in hits)
                {
                    if (part != null)
                        presses.Add(new Press(part.Map, time - part.At + part.Start, late - usual, day));
                    else if (parts.Count == 0 && (string?)play["map"] is string map)
                        presses.Add(new Press(map, time, late - usual, day));
                }
            }

            return new HiddenSigns(presses, shown);
        }

        /// <summary>
        /// A part of a Practice map, as it's written in the record.
        /// </summary>
        private record Part(string Map, double Start, double End, double At, bool? Hidden)
        {
            public bool Has(double time) => time >= At - 1 && time <= At + End - Start + 1;
        }

        private static IReadOnlyList<Part> partsOf(JObject play)
        {
            var result = new List<Part>();

            foreach (var part in (play["parts"] as JArray ?? new JArray()).OfType<JObject>())
            {
                if ((string?)part["map"] is string map && (double?)part["start"] is double start && (double?)part["end"] is double end && (double?)part["at"] is double at)
                    result.Add(new Part(map, start, end, at, (bool?)part["hidden"]));
            }

            return result;
        }

        /// <summary>
        /// What's said where a part with it starts.
        /// </summary>
        public const string SAYS = "Hidden";
    }
}
