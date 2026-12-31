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
    /// Rewind Trainer: writes down which spots were practised so often that others teach more in today's Practice maps, and which of them rest (<see cref="PracticeSpots.WithRests"/>).
    /// </summary>
    /// <remarks>
    /// Both halves, as only those tell whether resting helps, and those that are back from it. It stays on this computer.
    /// </remarks>
    public class WornRecord
    {
        public const string FILENAME = "practice-worn.jsonl";

        private readonly Storage storage;

        /// <summary>
        /// What's written already, so every spot is there once a day, however often the maps are made.
        /// </summary>
        private HashSet<(string day, string ruleset, string map, double start, double end)>? written;

        public WornRecord(Storage storage)
        {
            this.storage = storage;
        }

        /// <param name="ruleset">The ruleset's short name.</param>
        /// <param name="today">The day the maps are for.</param>
        /// <param name="spots">What the player has to learn. Only those that others teach more than are written.</param>
        public void Write(string ruleset, DateTime today, IEnumerable<PracticeSpots.Spot> spots)
        {
            try
            {
                written ??= read();

                string day = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string[] lines = spots.Where(s => s.Rests != null && written.Add((day, ruleset, s.Map, s.Start, s.End)))
                                      .Select(s => JsonConvert.SerializeObject(new
                                      {
                                          t = "worn", v = 1, day, at = DateTimeOffset.UtcNow, ruleset, map = s.Map, start = s.Start, end = s.End, notes = s.Notes, missed = s.Predicted,
                                          tries = s.Tries, passed = s.Passed, last = s.LastDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                          half = PracticeHalves.Has("worn", s.Map, s.Start), rests = s.Rests
                                      }, Formatting.None)).ToArray();

                if (lines.Length == 0)
                    return;

                using (var stream = storage.GetStream(FILENAME, FileAccess.Write, FileMode.Append))
                using (var writer = new StreamWriter(stream))
                    writer.Write(string.Concat(lines.Select(l => l + "\n")));
            }
            catch (Exception e)
            {
                // The maps are worth more than knowing this.
                Logger.Log($"[practice] couldn't write down what rests: {e.Message}");
            }
        }

        private HashSet<(string day, string ruleset, string map, double start, double end)> read()
        {
            var result = new HashSet<(string day, string ruleset, string map, double start, double end)>();

            if (!storage.Exists(FILENAME))
                return result;

            using (var stream = storage.GetStream(FILENAME, FileAccess.Read, FileMode.Open))
            using (var reader = new StreamReader(stream))
            {
                while (reader.ReadLine() is string text)
                {
                    // A line can be cut off if the computer went down while it was written.
                    if (PracticeHistory.Parse(text) is JObject line && (string?)line["day"] is string day && (string?)line["ruleset"] is string ruleset && (string?)line["map"] is string map
                        && (double?)line["start"] is double start && (double?)line["end"] is double end)
                        result.Add((day, ruleset, map, start, end));
                }
            }

            return result;
        }
    }
}
