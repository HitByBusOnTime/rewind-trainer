// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using osu.Framework.Logging;
using osu.Framework.Platform;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: finds out whether a spot missed at the first try sticks better on a later day when the Practice maps bring it back the same day (2026-12-28, "build the thing that gives real proof").
    /// </summary>
    /// <remarks>
    /// In the record, notes met in two or more goes on a day were missed less often on a later day than those met in one (10% against 15%), but that was few of them, and which ones come again is
    /// chosen by how hard they are, so it proves nothing. Here chance chooses: half of the spots come back the same day, the others wait for the next one.
    /// Those that come back are first in the next Practice map, as only 4 in 10 came back by themselves (2026-12-12 to 27), and an answer would take months with that. A spot keeps its half, also when it
    /// grows by a few notes, and all of them are written down, whether they were played again or not, as comparing only those that were would make coming back look better or worse than it is.
    /// It stays on this computer.
    /// </remarks>
    public class SameDayTrial
    {
        public const string FILENAME = "practice-sameday.jsonl";

        private readonly Storage storage;
        private readonly object drawLock = new object();

        /// <summary>
        /// The spots that have their half, by ruleset and map.
        /// </summary>
        private Dictionary<(string ruleset, string map), List<Place>>? known;

        private class Place
        {
            public double Start;
            public double End;
            public bool Again;

            /// <summary>
            /// The last day it was written down as missed.
            /// </summary>
            public string? Missed;
        }

        public SameDayTrial(Storage storage)
        {
            this.storage = storage;
        }

        /// <summary>
        /// Gives each spot its half (<see cref="PracticeSpots.Spot.SameDay"/>), says which are due, and writes down which of them were missed at the first try today.
        /// </summary>
        /// <param name="ruleset">The ruleset's short name.</param>
        /// <param name="today">The day the maps are for (<see cref="PracticeHistory.DayOf"/>).</param>
        /// <param name="spots">What the player has to learn.</param>
        public IReadOnlyList<PracticeSpots.Spot> Draw(string ruleset, DateTime today, IReadOnlyList<PracticeSpots.Spot> spots)
        {
            lock (drawLock)
            {
                var places = read();
                var lines = new List<string>();
                string day = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var result = new List<PracticeSpots.Spot>(spots.Count);

                foreach (var spot in spots)
                {
                    var place = placeOf(ruleset, spot.Map, spot.Start, spot.End);

                    if (place == null)
                    {
                        place = new Place { Start = spot.Start, End = spot.End, Again = halfOf(spot.Map, spot.Start) };
                        listOf(places, ruleset, spot.Map).Add(place);
                        lines.Add(JsonConvert.SerializeObject(new { t = "place", v = 1, ruleset, map = spot.Map, start = spot.Start, end = spot.End, again = place.Again }));
                    }

                    // One that was met again already had its turn: from then on it's as all the others.
                    var drawn = spot with { SameDay = place.Again, Due = place.Again && spot.WasMissedOn(today) && spot.TimesOnLastDay <= 1 };
                    result.Add(drawn);

                    if (drawn.WasMissedOn(today) && place.Missed != day)
                    {
                        place.Missed = day;
                        lines.Add(JsonConvert.SerializeObject(new { t = "missed", v = 1, day, at = DateTimeOffset.UtcNow, ruleset, map = spot.Map, start = place.Start, end = place.End, tries = spot.Tries, passed = spot.Passed, again = place.Again }));
                    }
                }

                write(lines);
                return result;
            }
        }

        /// <summary>
        /// Whether a part of a Practice map comes back the same day if it's missed.
        /// </summary>
        public bool ComesAgain(string ruleset, string map, double start, double end)
        {
            lock (drawLock)
                return placeOf(ruleset, map, start, end)?.Again ?? halfOf(map, start);
        }

        private static bool halfOf(string map, double start) => PracticeHalves.Has("sameday", mapOf(map), start);

        // A mode's share of a map played in every mode is named "<map>-<mode>".
        private static string mapOf(string map) => map.Split('-')[0];

        private Place? placeOf(string ruleset, string map, double start, double end)
        {
            return read().GetValueOrDefault((ruleset, mapOf(map)))?.Where(p => shared(p) >= Math.Min(p.End - p.Start, end - start) / 2).MaxBy(shared);

            double shared(Place place) => Math.Min(place.End, end) - Math.Max(place.Start, start);
        }

        private static List<Place> listOf(Dictionary<(string ruleset, string map), List<Place>> places, string ruleset, string map)
        {
            var key = (ruleset, mapOf(map));
            return places.TryGetValue(key, out var list) ? list : places[key] = new List<Place>();
        }

        private void write(IReadOnlyCollection<string> lines)
        {
            if (lines.Count == 0)
                return;

            try
            {
                using (var stream = storage.GetStream(FILENAME, FileAccess.Write, FileMode.Append))
                using (var writer = new StreamWriter(stream))
                    writer.Write(string.Concat(lines.Select(l => l + "\n")));
            }
            catch (Exception e)
            {
                // The maps are worth more than knowing this.
                Logger.Log($"[practice] couldn't write down what comes back the same day: {e.Message}");
            }
        }

        private Dictionary<(string ruleset, string map), List<Place>> read()
        {
            if (known != null)
                return known;

            known = new Dictionary<(string ruleset, string map), List<Place>>();

            try
            {
                if (!storage.Exists(FILENAME))
                    return known;

                using (var stream = storage.GetStream(FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    while (reader.ReadLine() is string text)
                    {
                        // A line can be cut off if the computer went down while it was written.
                        if (PracticeHistory.Parse(text) is not JObject line || (string?)line["ruleset"] is not string ruleset || (string?)line["map"] is not string map
                            || (double?)line["start"] is not double start || (double?)line["end"] is not double end || (bool?)line["again"] is not bool again)
                            continue;

                        var list = listOf(known, ruleset, map);
                        var place = list.FirstOrDefault(p => p.Start == start && p.End == end);

                        if (place == null)
                            list.Add(place = new Place { Start = start, End = end, Again = again });

                        if ((string?)line["t"] == "missed")
                            place.Missed = (string?)line["day"];
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log($"[practice] couldn't read what comes back the same day: {e.Message}");
            }

            return known;
        }
    }
}
