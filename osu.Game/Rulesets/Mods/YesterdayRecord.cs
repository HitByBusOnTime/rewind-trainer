// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using osu.Framework.Logging;
using osu.Framework.Platform;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: writes down which spots the player got stuck at the last day they played, and which of them come first in today's Practice maps (<see cref="PracticeSpots.StuckYesterday"/>).
    /// </summary>
    /// <remarks>
    /// The other half isn't always in a map, only what's hard enough. Comparing just those that are would make coming back look better than it is, so it needs all of them.
    /// It stays on this computer.
    /// </remarks>
    public class YesterdayRecord
    {
        public const string FILENAME = "practice-yesterday.jsonl";

        private readonly Storage storage;

        /// <summary>
        /// What's written already of the last days, so every spot is there once a day, however often the maps are made.
        /// </summary>
        private HashSet<string>? written;

        public YesterdayRecord(Storage storage)
        {
            this.storage = storage;
        }

        /// <param name="ruleset">The ruleset's short name.</param>
        /// <param name="today">The day the maps are for.</param>
        /// <param name="spots">What the player has to learn. Only those from the last day are written.</param>
        public void Write(string ruleset, DateTime today, IEnumerable<PracticeSpots.Spot> spots)
        {
            try
            {
                written ??= read();

                string day = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string[] lines = spots.Where(s => s.Yesterday != null)
                                      .Select(s => JsonConvert.SerializeObject(new { t = "yesterday", v = 1, day, ruleset, map = s.Map, start = s.Start, end = s.End, stuckOn = s.LastDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), tries = s.Tries, passed = s.Passed, first = s.Yesterday }, Formatting.None))
                                      .Where(written.Add).ToArray();

                if (lines.Length == 0)
                    return;

                using (var stream = storage.GetStream(FILENAME, FileAccess.Write, FileMode.Append))
                using (var writer = new StreamWriter(stream))
                    writer.Write(string.Concat(lines.Select(l => l + "\n")));
            }
            catch (Exception e)
            {
                // The maps are worth more than knowing this.
                Logger.Log($"[practice] couldn't write down what's from yesterday: {e.Message}");
            }
        }

        private HashSet<string> read()
        {
            if (!storage.Exists(FILENAME))
                return new HashSet<string>();

            using (var stream = storage.GetStream(FILENAME, FileAccess.Read, FileMode.Open))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        }
    }
}
