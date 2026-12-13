// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using osu.Framework.Logging;
using osu.Framework.Platform;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// What <see cref="PracticeLog"/> says about earlier plays of a map.
    /// </summary>
    public static class PracticeHistory
    {
        /// <summary>
        /// Mods which don't change what there is to play: the two that only give things other colours, and No Fail. With and without them is the same map.
        /// </summary>
        private static readonly string[] same_play = { "CC", "OC", "NF" };

        /// <summary>
        /// How fast the player could play a map the last time they did (see <see cref="MeasuredMapSpeed.UsualSpeed"/> and <see cref="MeasuredMapSpeed.KeptUp"/>), or null for what isn't known.
        /// </summary>
        /// <param name="storage">Where the record is.</param>
        /// <param name="map">The hash of the map.</param>
        /// <param name="ruleset">The short name of the ruleset.</param>
        /// <param name="mods">The mods of the next play. Only plays with the same ones count: without a miss is easier than without anything short of perfect.</param>
        public static (double? usual, double? keptUp) LastMapSpeed(Storage storage, string map, string ruleset, IEnumerable<Mod> mods)
        {
            try
            {
                if (!storage.Exists(PracticeLog.FILENAME))
                    return (null, null);

                var lines = new List<string>();

                using (var stream = storage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    while (reader.ReadLine() is string line)
                    {
                        // Most lines are of rewinds. Leave those out before doing any real work.
                        if (line.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal) || line.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal))
                            lines.Add(line);
                    }
                }

                return LastMapSpeed(lines, map, ruleset, mods.Select(m => m.Acronym));
            }
            catch (Exception e)
            {
                Logger.Log($"Couldn't read earlier practice: {e.Message}");
                return (null, null);
            }
        }

        public static (double? usual, double? keptUp) LastMapSpeed(IEnumerable<string> lines, string map, string ruleset, IEnumerable<string> mods)
        {
            string[] wantedMods = mods.Except(same_play).Order().ToArray();
            var plays = new Dictionary<string, JObject>();
            double? usual = null;
            double? keptUp = null;

            foreach (string text in lines)
            {
                JObject line;

                try
                {
                    line = JObject.Parse(text);
                }
                catch
                {
                    // Cut off halfway, for example when the computer lost power.
                    continue;
                }

                string id = (string?)line["id"] ?? string.Empty;

                if ((string?)line["t"] == "play")
                {
                    if ((string?)line["map"] != map || (string?)line["ruleset"] != ruleset)
                        continue;

                    var playMods = (line["mods"] as JArray ?? new JArray()).Select(m => (string?)m["acronym"] ?? string.Empty).Except(same_play).Order();

                    if (playMods.SequenceEqual(wantedMods))
                        plays[id] = line;
                }
                else if (plays.TryGetValue(id, out var play) && gotFar(play, line))
                {
                    // Records from before the usual speed was kept only have the estimate at the end.
                    usual = (double?)line["usualSpeed"] ?? (double?)line["mapSpeed"] ?? usual;
                    keptUp = (double?)line["topSpeed"] ?? keptUp;
                }
            }

            return (usual, keptUp);
        }

        /// <summary>
        /// A play left early shows too little to count.
        /// </summary>
        private static bool gotFar(JObject play, JObject end)
        {
            if ((bool?)end["finished"] == true)
                return true;

            double start = (double?)play["start"] ?? 0;
            double last = (double?)play["end"] ?? 0;

            return (double?)end["reached"] - start >= (last - start) / 2;
        }
    }
}
