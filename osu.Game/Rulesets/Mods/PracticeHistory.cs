// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Beatmaps;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// What <see cref="PracticeLog"/> says about earlier plays of a map.
    /// </summary>
    public static class PracticeHistory
    {
        /// <summary>
        /// The hour a new day starts, as in Anki: a play after a night's sleep is on a later day.
        /// </summary>
        public const int NEW_DAY_HOUR = 4;

        /// <summary>
        /// The day a play counts for. Whether something stuck only shows on a later one: the same day, what was just practised is still fresh.
        /// In the record (2026-12-18) a map started the next day 12% slower than it had ended the day before, and 3% slower once warmed up.
        /// </summary>
        /// <returns>Default when the time isn't known.</returns>
        public static DateTime DayOf(DateTime at) => at < DateTime.MinValue.AddDays(2) ? default : at.ToLocalTime().AddHours(-NEW_DAY_HOUR).Date;

        /// <summary>
        /// Whether a play is on a later day than another. When either time isn't known it's taken to be, as it was before plays had one.
        /// </summary>
        public static bool IsLaterDay(DateTime later, DateTime earlier) => later == default || earlier == default || DayOf(later) > DayOf(earlier);

        /// <summary>
        /// Mods which don't change what there is to play: the two that only give things other colours, and No Fail. With and without them is the same map.
        /// So is Rewind Random: it only moves notes that were tried already, and everything here is about first tries. Continuous Play only plays the map again.
        /// </summary>
        private static readonly string[] same_play = { "CC", "OC", "NF", ModRewindRandom.ACRONYM, ModContinuousPlay.ACRONYM };

        /// <summary>
        /// Everything recorded about plays of some maps, in order.
        /// </summary>
        /// <param name="storage">Where the record is.</param>
        /// <param name="maps">The hashes of the maps.</param>
        public static IReadOnlyList<string> LinesOf(Storage storage, params string[] maps) => LinesOf(AllLines(storage), maps);

        /// <param name="lines">Everything recorded.</param>
        /// <param name="maps">The hashes of the maps.</param>
        /// <inheritdoc cref="LinesOf(Storage, string[])"/>
        public static IReadOnlyList<string> LinesOf(IEnumerable<string> lines, params string[] maps)
        {
            var plays = new HashSet<string>();
            var result = new List<string>();

            foreach (string line in lines)
            {
                string id = IdOf(line);

                // Most lines are of other maps. Leave those out before doing any real work.
                if (line.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal) && maps.Any(m => line.Contains($"\"map\":\"{m}\"", StringComparison.Ordinal)))
                    plays.Add(id);

                if (plays.Contains(id))
                    result.Add(line);
            }

            return result;
        }

        /// <summary>
        /// Everything recorded, in order.
        /// </summary>
        public static IReadOnlyList<string> AllLines(Storage storage)
        {
            var lines = new List<string>();

            try
            {
                if (!storage.Exists(PracticeLog.FILENAME))
                    return lines;

                using (var stream = storage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    // What happened where only perfect would do says nothing about what the player misses, how fast they are or where they get stuck.
                    while (reader.ReadLine() is string line)
                    {
                        if (!line.Contains(PracticeLog.FOR_SS, StringComparison.Ordinal))
                            lines.Add(line);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log($"Couldn't read earlier practice: {e.Message}");
            }

            try
            {
                if (!storage.Exists(PracticeLog.NOTES_FILENAME))
                    return lines;

                var notes = new List<string>();

                using (var stream = storage.GetStream(PracticeLog.NOTES_FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    while (reader.ReadLine() is string line)
                    {
                        if (line.Contains("\"ruleset\":\"mania\"", StringComparison.Ordinal))
                            notes.Add(line);
                    }
                }

                return MarkOldRules(lines, notes);
            }
            catch (Exception e)
            {
                Logger.Log($"Couldn't read how earlier notes went: {e.Message}");
                return lines;
            }
        }

        /// <summary>
        /// How far from its note a rewind for a rule about how keys are pressed is judged at most: it comes with a hit. Letting go of a long note too early comes when it ends,
        /// and a key held too long when that's found out, so those stay misses.
        /// </summary>
        private const double judged_with_the_note = 250;

        /// <summary>
        /// Marks rewinds and slips of older plays that were for a rule about how keys are pressed the way newer plays mark them (see <see cref="ModRewind.BrokeARule"/>): they
        /// didn't say, and those rules had slowed mania maps down to 60% (2026-12-20: "it still gives me to easy stuff in mania for all modes practice").
        /// The end of such a play says its top speed was held down by them.
        /// </summary>
        /// <remarks>
        /// Only first tries in mania with a rewind mod on misses, where the notes say how each one went: where a rule was broken, the note was hit.
        /// Repeated tries stay as they were, as only first tries are in the notes. The record itself isn't changed.
        /// </remarks>
        /// <param name="lines">Everything recorded.</param>
        /// <param name="notes">The lines of <see cref="PracticeLog.NOTES_FILENAME"/>.</param>
        public static IReadOnlyList<string> MarkOldRules(IReadOnlyList<string> lines, IEnumerable<string> notes)
        {
            var onMiss = new HashSet<string>();

            foreach (string line in lines)
            {
                if (line.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal) && line.Contains("\"ruleset\":\"mania\"", StringComparison.Ordinal) && Parse(line) is JObject play
                    && (string?)play["mod"] is "RW" or "RO")
                    onMiss.Add(IdOf(line));
            }

            var missedAt = new Dictionary<string, HashSet<long>>();

            foreach (string line in notes)
            {
                string id = IdOf(line);

                if (!onMiss.Contains(id) || !line.StartsWith("{\"t\":\"notes\"", StringComparison.Ordinal) || Parse(line)?["tries"] is not JArray tries)
                    continue;

                missedAt[id] = tries.OfType<JArray>().Where(t => t.Count > 2 && (int?)t[2] == 1 && (double?)t[0] != null).Select(t => (long)Math.Round((double)t[0]!)).ToHashSet();
            }

            if (missedAt.Count == 0)
                return lines;

            var result = new List<string>(lines.Count);
            var heldDown = new HashSet<string>();

            foreach (string line in lines)
            {
                if ((line.StartsWith("{\"t\":\"rewind\"", StringComparison.Ordinal) || line.StartsWith("{\"t\":\"slip\"", StringComparison.Ordinal))
                    && !line.Contains("\"rule\":", StringComparison.Ordinal) && missedAt.TryGetValue(IdOf(line), out var missed) && Parse(line) is JObject parsed
                    && (bool?)parsed["first"] == true && (double?)parsed["missed"] is double at && (double?)parsed["from"] is double from && Math.Abs(from - at) <= judged_with_the_note
                    && !Enumerable.Range(-1, 3).Any(d => missed.Contains((long)Math.Round(at) + d)))
                {
                    heldDown.Add(IdOf(line));
                    result.Add(line.TrimEnd()[..^1] + ",\"rule\":true}");
                }
                else
                    result.Add(line);
            }

            for (int i = 0; i < result.Count; i++)
            {
                if (result[i].StartsWith("{\"t\":\"end\"", StringComparison.Ordinal) && heldDown.Contains(IdOf(result[i])))
                    result[i] = result[i].TrimEnd()[..^1] + ",\"rulesHeldDown\":true}";
            }

            return result;
        }

        /// <summary>
        /// The other maps of a song that were played with mods that can be compared, the latest first.
        /// </summary>
        /// <param name="lines">Everything recorded.</param>
        /// <param name="map">The hash of the map to find others for.</param>
        /// <param name="song">The artist and title of the song.</param>
        /// <param name="ruleset">The short name of the ruleset.</param>
        /// <param name="mods">The mods of the next play.</param>
        public static IReadOnlyList<string> OtherMapsOf(IEnumerable<string> lines, string map, string song, string ruleset, IEnumerable<string> mods)
        {
            string[] wantedMods = thatMatter(mods);
            var result = new List<string>();

            foreach (string line in lines)
            {
                if (!isPlayOf(line, ruleset) || Parse(line) is not JObject play || (string?)play["map"] is not string other || other == map)
                    continue;

                if ((string?)play["title"] is not string title || !title.StartsWith($"{song} [", StringComparison.Ordinal) || compareMods(wantedMods, modsOf(play)) == null)
                    continue;

                result.Remove(other);
                result.Insert(0, other);
            }

            return result;
        }

        private static bool isPlayOf(string line, string ruleset) => line.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal) && line.Contains($"\"ruleset\":\"{ruleset}\"", StringComparison.Ordinal);

        private static bool isType(string line, string type) => line.StartsWith($"{{\"t\":\"{type}\"", StringComparison.Ordinal);

        /// <summary>
        /// The mods of a recorded play that change what there is to play, in alphabetical order.
        /// </summary>
        private static string[] modsOf(JObject play) => thatMatter((play["mods"] as JArray ?? new JArray()).Select(m => (string?)m["acronym"] ?? string.Empty));

        private static string[] thatMatter(IEnumerable<string> mods) => mods.Except(same_play).Order().ToArray();

        /// <summary>
        /// A play that was finished, to find the score it belongs to.
        /// </summary>
        /// <param name="Started">When the first result came.</param>
        /// <param name="Map">The hash of the map.</param>
        /// <param name="Ruleset">The short name of the ruleset.</param>
        /// <param name="Mods">The acronyms of the mods, in alphabetical order.</param>
        /// <param name="Rewinds">How many times it rewound.</param>
        /// <param name="TopSpeed">The fastest speed the player kept up.</param>
        public record FinishedPlay(DateTimeOffset Started, string Map, string Ruleset, string Mods, int Rewinds, double TopSpeed);

        /// <summary>
        /// Every finished play whose speed is known, for scores from before the speed was saved with them.
        /// </summary>
        public static IReadOnlyList<FinishedPlay> FinishedPlays(Storage storage)
        {
            var result = new List<FinishedPlay>();

            try
            {
                if (!storage.Exists(PracticeLog.FILENAME))
                    return result;

                var plays = new Dictionary<string, JObject>();
                var fastest = new Dictionary<string, double>();

                using (var stream = storage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    while (reader.ReadLine() is string text)
                    {
                        string id = IdOf(text);

                        if (text.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal) && Parse(text) is JObject play)
                            plays[id] = play;
                        else if (text.StartsWith("{\"t\":\"speed\"", StringComparison.Ordinal) && (double?)Parse(text)?["speed"] is double speed)
                            fastest[id] = Math.Max(fastest.GetValueOrDefault(id), speed);
                        else if (text.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal) && plays.TryGetValue(id, out var played) && Parse(text) is JObject end && finishedPlay(played, end, fastest.GetValueOrDefault(id, 1)) is FinishedPlay finished)
                            result.Add(finished);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log($"Couldn't read earlier practice: {e.Message}");
            }

            return result;
        }

        private static FinishedPlay? finishedPlay(JObject play, JObject end, double fastest)
        {
            if ((bool?)end["finished"] != true || (int?)end["rewinds"] is not int rewinds || play["at"] is not JToken at || (string?)play["map"] is not string map || (string?)play["ruleset"] is not string ruleset)
                return null;

            // What was recorded can be from the play before, or count hard places as if they had been played at full speed. It never was faster than it played.
            double? topSpeed = (bool?)play["speedsUp"] == true ? Math.Min((double?)end["topSpeed"] ?? double.NaN, fastest) : null;

            if (topSpeed == null || double.IsNaN(topSpeed.Value))
                return null;

            return new FinishedPlay(new DateTimeOffset(((DateTime)at).ToUniversalTime()), map, ruleset, acronyms((play["mods"] as JArray ?? new JArray()).Select(m => (string?)m["acronym"] ?? string.Empty)), rewinds, Math.Round(topSpeed.Value, 2));
        }

        private static string acronyms(IEnumerable<string> mods) => string.Join(',', mods.Order(StringComparer.Ordinal));

        /// <summary>
        /// The play a score is from: the last one of the map started before the score was set, with the same mods and as many rewinds. Null if that isn't clear.
        /// </summary>
        /// <param name="plays">The finished plays.</param>
        /// <param name="map">The hash of the map.</param>
        /// <param name="ruleset">The short name of the ruleset.</param>
        /// <param name="mods">The acronyms of the score's mods.</param>
        /// <param name="rewinds">How many times it rewound.</param>
        /// <param name="date">When the score was set.</param>
        public static FinishedPlay? PlayOf(IEnumerable<FinishedPlay> plays, string map, string ruleset, IEnumerable<string> mods, int rewinds, DateTimeOffset date)
        {
            string wanted = acronyms(mods);

            return plays.LastOrDefault(p => p.Map == map && p.Ruleset == ruleset && p.Started <= date) is FinishedPlay play
                   && play.Mods == wanted && play.Rewinds == rewinds && date - play.Started < TimeSpan.FromHours(3)
                ? play
                : null;
        }

        internal static string IdOf(string line)
        {
            const string before = "\"id\":\"";

            int start = line.IndexOf(before, StringComparison.Ordinal);

            if (start < 0)
                return string.Empty;

            start += before.Length;
            int end = line.IndexOf('"', start);

            return end < 0 ? string.Empty : line.Substring(start, end - start);
        }

        /// <summary>
        /// The fastest the player kept up in the last play of a map that got far enough, or null if there's none (see <see cref="MeasuredMapSpeed.KeptUp"/>).
        /// </summary>
        /// <param name="lines">What was recorded.</param>
        /// <param name="map">The hash of the map.</param>
        /// <param name="ruleset">The short name of the ruleset.</param>
        /// <param name="mods">The mods of the next play. Only plays with the same ones count: without a miss is easier than without anything short of perfect.</param>
        /// <param name="notesBetweenMisses">How many notes there should be between misses in the next play. It isn't as fast with more of them.</param>
        /// <remarks>
        /// Parts of it that were played since, in a map made of many, can only raise that. A few short ones show less of what the player can keep up than all of the map.
        /// </remarks>
        public static double? LastKeptUp(IEnumerable<string> lines, string map, string ruleset, IEnumerable<string> mods, int notesBetweenMisses = used_to_be)
        {
            double? last = null;

            foreach (var play in playsOf(lines, map, ruleset, mods).Where(p => p.Mods == ModsAre.Same))
            {
                // Its top speed was held down by rules about how keys are pressed, which slowed the map (see MarkOldRules).
                if (endOf(play.Lines) is not JObject end || (bool?)end["rulesHeldDown"] == true)
                    continue;

                if (play.Views == null)
                {
                    if (gotFar(play.Start, end) && (double?)end["topSpeed"] is double speed)
                        last = speed * SpeedPrediction.FasterAt(notesBetweenMisses, betweenMissesIn(play.Start));
                }
                else if (last != null && (end["maps"] as JArray)?.OfType<JObject>().FirstOrDefault(m => (string?)m["map"] == map) is JObject here && (double?)here["topSpeed"] is double inParts)
                    last = Math.Max(last.Value, inParts * SpeedPrediction.FasterAt(notesBetweenMisses, (int?)here["between"] ?? betweenMissesIn(play.Start)));
            }

            return last;
        }

        /// <summary>
        /// How many notes there should have been between misses in plays from before it was recorded.
        /// </summary>
        private const int used_to_be = 30;

        private static int betweenMissesIn(JObject play) => (int?)play["between"] ?? used_to_be;

        private static JObject? endOf(IEnumerable<string> lines) => lines.Where(l => l.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal)).Select(Parse).LastOrDefault(l => l != null);

        /// <summary>
        /// How many of the latest plays say what to expect on another map.
        /// </summary>
        private const int plays_to_expect_from = 30;

        /// <summary>
        /// How much a play counts next to the one after it, as the player gets better.
        /// </summary>
        private const double older_play = 0.9;

        /// <summary>
        /// How far apart (as a logarithm) the efforts of two maps can be while one still says a lot about the other, and how much any map says at least.
        /// </summary>
        private const double alike = 0.6;

        private const double least_alike = 0.1;

        /// <summary>
        /// How many plays normal speed counts for, so one or two on quite different maps don't decide everything.
        /// </summary>
        private const double nothing_known = 1;

        /// <summary>
        /// The speed to expect on a map that wasn't played before, from how fast the player could play other maps, and how much more or less effort they take.
        /// </summary>
        /// <remarks>
        /// It's the same rule as for the parts of a map (see <see cref="PartDifficulty"/>), and it held between maps as well: for 10 maps of the player it was made from, what it expected
        /// by the other maps was off by about 18%, where normal speed was off by 28%. Star ratings did worse than normal speed, so plays from before the effort was recorded don't count.
        /// </remarks>
        /// <param name="lines">What was recorded about all maps.</param>
        /// <param name="ruleset">The short name of the ruleset.</param>
        /// <param name="mod">The acronym of the rewind mod. With another one, there's more or less to miss.</param>
        /// <param name="effort">The <see cref="MeasuredMapSpeed.Effort"/> of the map.</param>
        /// <param name="rate">How fast the mods play it when the speed is 1.</param>
        /// <param name="notesBetweenMisses">How many notes there should be between misses in the next play. It can be played faster with fewer.</param>
        /// <returns>The speed, or null if nothing is known.</returns>
        public static double? ExpectedSpeed(IEnumerable<string> lines, string ruleset, string mod, double effort, double rate = 1, int notesBetweenMisses = used_to_be)
        {
            var plays = new List<JObject>();
            var others = new Dictionary<string, (JObject? end, JObject? demands)>();

            foreach (string text in lines)
            {
                string id = IdOf(text);

                if (text.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal))
                {
                    if (Parse(text) is JObject play && (string?)play["ruleset"] == ruleset && (string?)play["mod"] == mod && (bool?)play["speedsUp"] == true)
                    {
                        plays.Add(play);
                        others[id] = (null, null);
                    }
                }
                else if (others.TryGetValue(id, out var known))
                {
                    if (text.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal))
                        others[id] = (Parse(text), known.demands);
                    else if (text.StartsWith("{\"t\":\"demands\"", StringComparison.Ordinal))
                        others[id] = (known.end, Parse(text));
                }
            }

            double sum = 0;
            double all = 0;
            double worth = 1;
            int count = 0;

            foreach (var play in Enumerable.Reverse(plays))
            {
                var (end, demands) = others[(string?)play["id"] ?? string.Empty];

                if (end == null || (double?)demands?["effort"] is not double takes || !gotFar(play, end) || ((double?)end["usualSpeed"] ?? (double?)end["mapSpeed"]) is not (> 0 and double usual))
                    continue;

                double more = takes - effort;
                double weight = worth * (least_alike + Math.Exp(-0.5 * more * more / (alike * alike)));

                // The mods play all of a map faster, which is the same as playing it at a higher speed.
                sum += weight * (Math.Log(usual * SpeedPrediction.FasterAt(notesBetweenMisses, betweenMissesIn(play)) * ((double?)demands["rate"] ?? 1)) + PartDifficulty.STRENGTH * more);
                all += weight;
                worth *= older_play;

                if (++count == plays_to_expect_from)
                    break;
            }

            return count == 0 ? null : Math.Exp(sum / (all + nothing_known)) / rate;
        }

        /// <summary>
        /// How steady the player's timing was, as a standard deviation in real milliseconds, and how many hits that's from. Null if none were recorded.
        /// </summary>
        /// <param name="lines">What was recorded.</param>
        /// <param name="ruleset">The short name of the ruleset.</param>
        /// <param name="map">The map to look at, or null for all of them.</param>
        public static (double spread, double hits)? TimingOf(IEnumerable<string> lines, string ruleset, string? map = null)
        {
            var plays = new HashSet<string>();
            double squares = 0;
            double hits = 0;

            foreach (string text in lines)
            {
                if (text.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal))
                {
                    if (Parse(text) is JObject play && (string?)play["ruleset"] == ruleset && (map == null || (string?)play["map"] == map))
                        plays.Add(IdOf(text));
                }
                else if (text.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal) && plays.Contains(IdOf(text)) && Parse(text)?["parts"] is JArray parts)
                {
                    foreach (var part in parts)
                    {
                        if ((double?)part["timing"] is not double timing || (double?)part["timed"] is not (> 1 and double timed))
                            continue;

                        squares += timing * timing * (timed - 1);
                        hits += timed - 1;
                    }
                }
            }

            return hits == 0 ? null : (Math.Sqrt(squares / hits), hits);
        }

        /// <summary>
        /// Everything recorded about the plays of a ruleset that says how fast the player could play (see <see cref="ExpectedSpeed"/>).
        /// </summary>
        public static IReadOnlyList<string> SpeedLinesOf(IEnumerable<string> lines, string ruleset)
        {
            var plays = new HashSet<string>();
            var result = new List<string>();

            foreach (string line in lines)
            {
                if (isPlayOf(line, ruleset))
                    plays.Add(IdOf(line));
                else if (!(isType(line, "end") || isType(line, "demands")) || !plays.Contains(IdOf(line)))
                    continue;

                result.Add(line);
            }

            return result;
        }

        /// <summary>
        /// What happened in the latest plays of a map, oldest first. Ones left early count as far as they got.
        /// </summary>
        /// <remarks>
        /// Also those with other mods which leave the notes much the same, as they say how fast the player is too (see <see cref="EarlierPlay.OtherMods"/>).
        /// </remarks>
        /// <param name="lines">What was recorded.</param>
        /// <param name="map">The hash of the map.</param>
        /// <param name="ruleset">The short name of the ruleset.</param>
        /// <param name="mods">The mods of the next play.</param>
        /// <param name="shared">Other maps that have a part in common with it, by their hash. What happened there counts too.</param>
        /// <param name="parts">The maps it's made of, if it is. What happened in those counts too.</param>
        /// <param name="all">Whether to look at all plays, and not only the latest ones.</param>
        /// <param name="anyMods">Whether plays with any mods count, also without a rewind mod, as long as the notes are the same (<see cref="ModsAre.Other"/>).</param>
        public static IReadOnlyList<EarlierPlay> LastPlays(IEnumerable<string> lines, string map, string ruleset, IEnumerable<string> mods, IReadOnlyDictionary<string, SharedNotes>? shared = null,
                                                           IReadOnlyList<PracticePart>? parts = null, bool all = false, bool anyMods = false)
        {
            var result = new List<EarlierPlay>();
            var plays = playsOf(lines, map, ruleset, mods, shared, parts, anyMods).ToList();

            // Enough of each map, as many plays of a short one say nothing about the rest of this one. Maps made of parts are another map after each change.
            var latest = plays.GroupBy(p => (partsOf(p.Start).Count > 0 ? "parts" : (string?)p.Start["map"], p.Mods >= ModsAre.Alike))
                              .SelectMany(p => all ? p : p.TakeLast(HardPlaces.PLAYS)).ToHashSet();

            foreach (var play in plays.Where(latest.Contains))
            {
                var (others, part) = (play.Lines, play.Part);

                try
                {
                    // Whether the spot being repeated is none of this map's.
                    bool elsewhere = false;

                    var earlier = new EarlierPlay { OtherMods = play.Mods >= ModsAre.Alike, At = ((DateTime?)play.Start["at"])?.ToUniversalTime() ?? default, PlacementAt = placementsOf(play) };

                    if (play.Views != null)
                    {
                        addViews(earlier, others.Select(Parse).OfType<JObject>().ToList(), play.Views);
                        result.Add(earlier);
                        continue;
                    }

                    foreach (var line in others.Select(Parse).OfType<JObject>())
                    {
                        switch ((string?)line["t"])
                        {
                            case "speed":
                                earlier.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Speed, (double)line["at"]!, (double)line["speed"]!));
                                break;

                            // The map played on, and the pass went on if a spot was being repeated, so that still counts.
                            case "slip" when (bool?)line["repeating"] == true:
                                break;

                            case "rewind" when isOnlyFirstNote(line):
                            case "slip" or "rewind" when isARule(line):
                                break;

                            case "slip" when part?.Contains((double)line["missed"]!) != false:
                            case "rewind" when part?.Contains((double)line["missed"]!) != false:
                                earlier.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Miss, (double)line["missed"]!, (double)line["speed"]!));
                                break;

                            case "section":
                                var spot = spotIn(part, (double)line["start"]!, (double)line["end"]!);
                                elsewhere = spot == null;

                                if (spot != null)
                                    earlier.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Spot, spot.Value.start, End: spot.Value.end));
                                break;

                            case "clean" when elsewhere:
                                // The map goes on at the speed it was learnt at.
                                if ((double?)line["next"] == null)
                                {
                                    earlier.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Speed, (double)line["from"]!, (double)line["speed"]!));
                                    elsewhere = false;
                                }

                                break;

                            case "clean":
                                earlier.Events.Add(new EarlierPlay.Event((double?)line["next"] == null ? EarlierPlay.EventType.Learnt : EarlierPlay.EventType.Clean, (double)line["from"]!, (double)line["speed"]!));
                                break;

                            case "end" when (double?)line["reached"] is double reached:
                                earlier.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.End, reached));
                                break;
                        }
                    }

                    if (part != null)
                        earlier.Has = part.Contains;

                    result.Add(earlier);
                }
                catch (Exception e)
                {
                    // From another version, or damaged. The others still count.
                    Logger.Log($"Couldn't read an earlier play: {e.Message}");
                }
            }

            return result;
        }

        /// <summary>
        /// Adds what happened in the parts of a play that this map has too, where they are in this one.
        /// </summary>
        private static void addViews(EarlierPlay earlier, IReadOnlyList<JObject> lines, IReadOnlyList<View> views)
        {
            double reached = lines.Where(l => (string?)l["t"] == "end").Select(l => (double?)l["reached"]).LastOrDefault()
                             // The game was closed in the middle of it.
                             ?? lines.Where(l => (string?)l["t"] is "rewind" or "slip").Select(l => (double?)l["missed"]).DefaultIfEmpty(null).Max() ?? double.NegativeInfinity;

            var played = new List<(double start, double end)>();

            foreach (var view in views)
            {
                double start = view.Start;
                double end = Math.Min(view.End, reached + view.Shift);

                if (end < start)
                    continue;

                played.Add((start, end));

                double speed = 1;
                bool started = false;
                bool inSpot = false;

                foreach (var line in lines)
                {
                    double? at(string name) => (double?)line[name] + view.Shift;

                    switch ((string?)line["t"])
                    {
                        case "speed" when at("at") is double time:
                            speed = (double)line["speed"]!;

                            if (time > start && time <= end)
                                add(EarlierPlay.EventType.Speed, time, speed);
                            break;

                        case "slip" when (bool?)line["repeating"] == true:
                        case "rewind" when isOnlyFirstNote(line):
                        case "slip" or "rewind" when isARule(line):
                            break;

                        case "slip" or "rewind" when at("missed") is double missed && missed >= start - 1 && missed <= end + 1:
                            add(EarlierPlay.EventType.Miss, missed, (double)line["speed"]!);
                            break;

                        case "section" when at("start") is double from && at("end") is double to:
                            inSpot = to > start && from < end;

                            if (inSpot)
                                add(EarlierPlay.EventType.Spot, Math.Max(from, start), 1, Math.Min(to, end + 2));
                            break;

                        case "clean" when at("from") is double from:
                            bool learnt = (double?)line["next"] == null;

                            if (learnt)
                                speed = (double)line["speed"]!;

                            if (inSpot)
                                add(learnt ? EarlierPlay.EventType.Learnt : EarlierPlay.EventType.Clean, Math.Max(from, start), (double)line["speed"]!);

                            if (learnt)
                                inSpot = false;
                            break;
                    }

                    void add(EarlierPlay.EventType type, double time, double at, double until = 0)
                    {
                        // What it was played at when it got here.
                        if (!started)
                            earlier.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Speed, start - 1, speedAt(start)));

                        started = true;
                        earlier.Events.Add(new EarlierPlay.Event(type, time, at, until));
                    }
                }

                if (!started)
                    earlier.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.Speed, start - 1, speedAt(start)));

                if (!inSpot)
                    earlier.Events.Add(new EarlierPlay.Event(EarlierPlay.EventType.End, end));

                // The speed goes with the notes, so the last change before a time is the one it's played at.
                double speedAt(double time) => lines.Where(l => (string?)l["t"] == "speed" && (double?)l["at"] + view.Shift <= time + 1).Select(l => (double)l["speed"]!).DefaultIfEmpty(1).Last();
            }

            earlier.Has = time => played.Any(p => time >= p.start - 1 && time <= p.end + 1);
        }

        /// <summary>
        /// Whether a rewind was only for the first note after the one before it, so it doesn't make the place a hard one. Older plays only say how many notes had been hit by then.
        /// </summary>
        /// <summary>
        /// Whether a rewind or slip was for a rule about how keys are pressed, not a note missed: it says nothing about the player's speed (see <see cref="ModRewind.BrokeARule"/>).
        /// </summary>
        private static bool isARule(JObject line) => (bool?)line["rule"] == true;

        private static bool isOnlyFirstNote(JObject line) => (bool?)line["onlyFirstNote"] ?? ((bool?)line["repeating"] == true && (int?)line["hit"] == 0);

        /// <summary>
        /// How long the pause after a rewind was at the end of the last play of any map, in milliseconds (see <see cref="GetReadyPause"/>).
        /// </summary>
        public static double? LastPause(IEnumerable<string> lines, string ruleset)
        {
            var plays = new HashSet<string>();
            double? pause = null;

            foreach (string line in lines)
            {
                if (isPlayOf(line, ruleset))
                    plays.Add(IdOf(line));
                else if (isType(line, "end") && plays.Contains(IdOf(line)))
                    pause = (double?)Parse(line)?["hold"] ?? pause;
            }

            return pause;
        }

        /// <summary>
        /// How many of the latest places and tries say which run-up works best. What's best can change as the player gets better.
        /// </summary>
        private const int run_ups_to_learn_from = 1500;

        /// <summary>
        /// How much a run-up says that wasn't chosen at random. It was as long as it was because of the notes there, which also make the place easier or harder.
        /// </summary>
        private const double not_chosen = 0.25;

        /// <summary>
        /// Tells a <see cref="RunUpChoice"/> how well each run-up worked so far: whether the missed note was hit on the next try, and at the first try in the next play that got there
        /// on a later day (<see cref="DayOf"/>): what's still fresh the same day doesn't show what stuck.
        /// </summary>
        /// <param name="lines">Everything recorded.</param>
        /// <param name="ruleset">The short name of the ruleset.</param>
        /// <param name="mod">The acronym of the rewind mod. With another one, there's more or less to miss.</param>
        /// <param name="choice">What to tell.</param>
        public static void LearnRunUps(IEnumerable<string> lines, string ruleset, string? mod, RunUpChoice choice)
        {
            try
            {
                var plays = playedPlaces(lines, ruleset, mod, "rewind", "slip", "clean", "end");
                var tries = new List<(int notes, bool good, double weight)>();
                var places = new List<(int notes, bool good, double weight)>();

                for (int i = 0; i < plays.Length; i++)
                {
                    var practised = new List<double>();

                    for (int j = 0; j < plays[i].Lines.Count; j++)
                    {
                        var line = plays[i].Lines[j];

                        if ((string?)line["t"] != "rewind" || (bool?)line["repeating"] == true || isOnlyFirstNote(line) || (double?)line["missed"] is not double missed || (int?)line["run"] is not (> 0 and int run))
                            continue;

                        int? aim = (int?)line["aim"];
                        int notes = RunUpChoice.OptionFor(aim ?? run);
                        double weight = aim == null ? not_chosen : 1;

                        if (plays[i].Lines.Skip(j + 1).FirstOrDefault(l => (string?)l["t"] != "slip") is JObject next)
                            tries.Add((notes, (string?)next["t"] == "clean" || ((double?)next["missed"] ?? (double?)next["reached"]) > missed + 2, weight));

                        if ((bool?)line["first"] != true || practised.Any(p => Math.Abs(p - missed) <= 1000))
                            continue;

                        practised.Add(missed);

                        // As far as the note before it is just as well the same place, as it's often that one when this one is missed by playing too early or late.
                        double near = Math.Clamp((double?)line["gap"] ?? 0, 30, 300) + 2;

                        if (plays[i].PlaceOf(missed) is (string map, double time)
                            && plays.Skip(i + 1).Where(p => p.Mods == plays[i].Mods && IsLaterDay(p.At, plays[i].At)).Select(p => p.WentRight(map, time, near)).FirstOrDefault(r => r != null) is bool right)
                            places.Add((notes, right, weight));
                    }
                }

                foreach (var (notes, good, weight) in tries.TakeLast(run_ups_to_learn_from))
                    choice.TryWent(notes, good, weight);

                foreach (var (notes, good, weight) in places.TakeLast(run_ups_to_learn_from))
                    choice.NextPlayWent(notes, good, weight);
            }
            catch (Exception e)
            {
                Logger.Log($"Couldn't read earlier run-ups: {e.Message}");
            }
        }

        /// <summary>
        /// All plays with a rewind mod, and their lines of some types.
        /// </summary>
        private static PlayedPlaces[] playedPlaces(IEnumerable<string> lines, string ruleset, string? mod, params string[] types)
        {
            var byId = new Dictionary<string, PlayedPlaces>();

            foreach (string text in lines)
            {
                if (isPlayOf(text, ruleset))
                {
                    if (Parse(text) is JObject play && (string?)play["mod"] == mod && (string?)play["map"] is string map)
                        byId[IdOf(text)] = new PlayedPlaces(map, partsOf(play), string.Join(',', modsOf(play)), ((DateTime?)play["at"])?.ToUniversalTime() ?? default);
                }
                else if (types.Any(t => isType(text, t)) && byId.TryGetValue(IdOf(text), out var known) && Parse(text) is JObject line)
                    known.Lines.Add(line);
            }

            return byId.Values.ToArray();
        }

        /// <summary>
        /// Tells a <see cref="CleanPassChoice"/> how many clean passes each spot had so far, and whether it went right at the first try in the next play that got there on a later day.
        /// </summary>
        /// <inheritdoc cref="LearnRunUps"/>
        public static void LearnCleanPasses(IEnumerable<string> lines, string ruleset, string? mod, CleanPassChoice choice)
        {
            try
            {
                var plays = playedPlaces(lines, ruleset, mod, "rewind", "slip", "section", "clean", "left", "back", "end");

                for (int i = 0; i < plays.Length; i++)
                {
                    var play = plays[i].Lines;
                    var spots = play.Where(l => (string?)l["t"] == "section").ToArray();

                    if (spots.Length == 0)
                        continue;

                    choice.Played(play.Max(l => (double?)l["real"] ?? 0) * 1000, spots.Length);

                    foreach (var spot in spots)
                    {
                        // What's practised after the map isn't counted there, so it would look as if no more passes had been enough.
                        if (passesAt(play, spot) is not (int passes, int misses, double chance) || play.Any(l => (string?)l["t"] == "back" && (double?)l["start"] == (double?)spot["start"]))
                            continue;

                        // It goes on for a while after the last note that was missed.
                        double last = (double)spot["end"]! - StuckSpots.FOLLOW_THROUGH;

                        if (plays[i].PlaceOf(last) is (string map, double time)
                            && plays.Skip(i + 1).Where(p => p.Mods == plays[i].Mods && IsLaterDay(p.At, plays[i].At))
                                    .Select(p => p.WentRight(map, time, 1, time - last + (double)spot["start"]!)).FirstOrDefault(r => r != null) is bool right)
                            choice.NextPlayWent(passes, misses, chance, right);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log($"Couldn't read earlier clean passes: {e.Message}");
            }
        }

        /// <summary>
        /// How many clean passes in a row a spot had at full speed when the map went on, how many missed ones, and how likely a clean one was before. Null if the play ended there.
        /// </summary>
        private static (int passes, int misses, double chance)? passesAt(IReadOnlyList<JObject> play, JObject spot)
        {
            int inARow = 0, misses = 0;
            double full = (double?)spot["full"] ?? 1;
            double? halfClean = (double?)spot["halfClean"];
            double chance = 0.5;

            for (int i = play.TakeWhile(l => l != spot).Count() + 1; i < play.Count; i++)
            {
                var line = play[i];

                switch ((string?)line["t"])
                {
                    case "rewind" when !isOnlyFirstNote(line) && !isARule(line):
                        misses++;
                        inARow = 0;
                        halfClean = (double?)line["halfClean"] ?? halfClean;
                        break;

                    case "clean":
                        double speed = (double)line["speed"]!;
                        double? next = (double?)line["next"];
                        bool wasLeft = next == null && i + 1 < play.Count && (string?)play[i + 1]["t"] == "left";

                        if (inARow == 0)
                            chance = MeasuredSpeed.ChanceFor(speed / full, (halfClean ?? speed) / full);

                        // Older plays don't say. It only stays at the same speed once that's full speed.
                        inARow = (int?)line["inARow"] ?? ((next == null ? !wasLeft || inARow > 0 : Math.Abs(next.Value - speed) < 0.004) ? inARow + 1 : 0);

                        if (next == null)
                            return (inARow, misses, (double?)line["chance"] ?? chance);

                        halfClean = (double?)line["halfClean"] ?? halfClean;
                        break;

                    case "section" or "end":
                        return null;
                }
            }

            return null;
        }

        /// <summary>
        /// The places that were missed in a play, to look up in another one.
        /// </summary>
        /// <param name="At">When it started, in UTC. Default if the record doesn't say.</param>
        internal record PlayedPlaces(string Map, IReadOnlyList<PracticePart> Parts, string Mods, DateTime At)
        {
            public readonly List<JObject> Lines = new List<JObject>();

            private double? reached;
            private double[]? missed;

            /// <summary>
            /// The map a time is from, and when that is there.
            /// </summary>
            public (string map, double time)? PlaceOf(double time) => Parts.Count == 0 ? (Map, time) : Parts.PartAt(time) is PracticePart part ? (part.Map, time - part.Shift) : null;

            /// <summary>
            /// Whether a place of a map was hit at the first try. Null if the play didn't get there.
            /// </summary>
            /// <param name="map">The map.</param>
            /// <param name="time">When it is there.</param>
            /// <param name="near">How far around it counts.</param>
            /// <param name="from">When it starts, if that's earlier.</param>
            public bool? WentRight(string map, double time, double near, double? from = null)
            {
                double before = Math.Max(near, time - from ?? 0);
                double here = time;

                if (Parts.Count > 0)
                {
                    if (Parts.FirstOrDefault(p => p.Map == map && time >= p.Start - 1 && time <= p.End + 1) is not PracticePart part)
                        return null;

                    here += part.Shift;
                }
                else if (Map != map)
                    return null;

                reached ??= Lines.Select(l => (double?)l["reached"] ?? (double?)l["missed"] ?? double.NegativeInfinity).DefaultIfEmpty(double.NegativeInfinity).Max();

                if (here + near > reached)
                    return null;

                missed ??= Lines.Where(l => (bool?)l["first"] == true && (bool?)l["repeating"] != true && !isOnlyFirstNote(l)).Select(l => (double?)l["missed"] ?? double.NaN).ToArray();

                return !missed.Any(m => m >= here - before && m <= here + near);
            }
        }

        /// <summary>
        /// A play, for finding out in which order the player does best.
        /// </summary>
        /// <param name="Id">The play's id.</param>
        /// <param name="At">When it started, in UTC.</param>
        /// <param name="Seconds">How long it took. Zero if the game was closed before its end.</param>
        /// <param name="IsThisMode">Whether it was in the mode asked for. If not, nothing else is known about it.</param>
        /// <param name="Stars">How hard the map is.</param>
        /// <param name="Speed">The speed the player held.</param>
        /// <param name="GotFar">Whether they played enough of it to tell anything.</param>
        /// <param name="Places">Where they were, and what they missed.</param>
        internal record PlayInOrder(string Id, DateTime At, double Seconds, bool IsThisMode, double Stars, double? Speed, bool GotFar, PlayedPlaces Places);

        /// <summary>
        /// All plays with a rewind mod, in any mode, oldest first.
        /// </summary>
        /// <param name="lines">What was recorded about all maps.</param>
        /// <param name="ruleset">The short name of the ruleset to tell more about.</param>
        internal static IReadOnlyList<PlayInOrder> PlaysInOrder(IEnumerable<string> lines, string ruleset)
        {
            var byId = new Dictionary<string, (JObject start, PlayedPlaces places, bool here)>();
            var ends = new Dictionary<string, JObject>();

            foreach (string text in lines)
            {
                if (isType(text, "play"))
                {
                    if (Parse(text) is JObject play && (string?)play["map"] is string map && ((DateTime?)play["at"])?.ToUniversalTime() is DateTime at)
                        byId[IdOf(text)] = (play, new PlayedPlaces(map, partsOf(play), string.Empty, at), (string?)play["ruleset"] == ruleset);
                }
                else if (byId.TryGetValue(IdOf(text), out var known))
                {
                    if (isType(text, "end"))
                    {
                        if (Parse(text) is not JObject end)
                            continue;

                        ends[IdOf(text)] = end;
                        known.places.Lines.Add(end);
                    }
                    else if (known.here && (isType(text, "rewind") || isType(text, "slip")) && Parse(text) is JObject line)
                        known.places.Lines.Add(line);
                }
            }

            return byId.Select(p =>
            {
                var end = ends.GetValueOrDefault(p.Key);
                var (start, places, here) = p.Value;

                return new PlayInOrder(p.Key, places.At, (double?)end?["real"] ?? 0, here, (double?)start["stars"] ?? 0,
                    ((double?)end?["usualSpeed"] ?? (double?)end?["mapSpeed"]) is > 0 and double speed ? speed : null, end != null && gotFar(start, end), places);
            }).OrderBy(p => p.At).ToArray();
        }

        /// <summary>
        /// Every spot that was practised in earlier plays of a map, oldest first, and whether it was come back to after the map. Not those from before that was decided for each.
        /// </summary>
        /// <inheritdoc cref="LastPlays"/>
        public static IReadOnlyList<(double start, double end, bool later)> SpotsOf(IEnumerable<string> lines, string map, string ruleset, IEnumerable<string> mods,
                                                                                   IReadOnlyDictionary<string, SharedNotes>? shared = null, IReadOnlyList<PracticePart>? parts = null)
        {
            var result = new List<(double start, double end, bool later)>();

            foreach (var play in playsOf(lines, map, ruleset, mods, shared, parts).Where(p => p.Mods == ModsAre.Same))
            {
                foreach (var line in play.Lines.Where(l => l.StartsWith("{\"t\":\"section\"", StringComparison.Ordinal)).Select(Parse).OfType<JObject>())
                {
                    if ((double?)line["start"] is double start && (double?)line["end"] is double end && (bool?)line["later"] is bool later && spotIn(play, start, end) is (double from, double to))
                        result.Add((from, to, later));
                }
            }

            return result;
        }

        /// <summary>
        /// The spots that were left early in the last play that got there, and still not learnt after the map.
        /// </summary>
        /// <inheritdoc cref="LastPlays"/>
        public static IReadOnlyList<(double start, double end)> UnfinishedSpots(IEnumerable<string> lines, string map, string ruleset, IEnumerable<string> mods,
                                                                                IReadOnlyDictionary<string, SharedNotes>? shared = null, IReadOnlyList<PracticePart>? parts = null)
        {
            var result = new List<(double start, double end)>();

            foreach (var play in playsOf(lines, map, ruleset, mods, shared, parts).Where(p => p.Mods == ModsAre.Same))
            {
                var inThisPlay = new List<(double start, double end)>();

                foreach (var line in play.Lines.Select(Parse).OfType<JObject>())
                {
                    if ((string?)line["t"] == "end" && (double?)line["reached"] is double reached)
                        result.RemoveAll(s => wasPlayed(play, s.start, s.end, reached));

                    if ((double?)line["start"] is not double from || (double?)line["end"] is not double to || spotIn(play, from, to) is not (double start, double end))
                        continue;

                    if ((string?)line["t"] == "left")
                        inThisPlay.Add((start, end));

                    if ((string?)line["t"] == "backDone" && (bool?)line["learnt"] == true)
                        inThisPlay.RemoveAll(s => s.start < end && s.end > start);
                }

                result.AddRange(inThisPlay);
            }

            return result;
        }

        /// <summary>
        /// The spots that were learnt in an earlier play, and that no play since got back to: the next one is the first return to them. Each only once, however often it was learnt after that.
        /// </summary>
        /// <returns>Where they are, and the speed each was learnt at.</returns>
        /// <inheritdoc cref="LastPlays"/>
        public static IReadOnlyList<(double start, double end, double speed)> FirstReturns(IEnumerable<string> lines, string map, string ruleset, IEnumerable<string> mods,
                                                                                          IReadOnlyDictionary<string, SharedNotes>? shared = null, IReadOnlyList<PracticePart>? parts = null)
        {
            var learnt = new List<(double start, double end, double speed)>();
            var returned = new List<(double start, double end)>();

            foreach (var play in playsOf(lines, map, ruleset, mods, shared, parts).Where(p => p.Mods == ModsAre.Same))
            {
                (double start, double end)? spot = null;
                (double start, double end, double speed)? last = null;
                var inThisPlay = new List<(double start, double end, double speed)>();
                double reached = double.NegativeInfinity;

                // Most lines are misses, and only say how far it got when it doesn't have its last line.
                bool ended = play.Lines.Any(l => l.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal));
                string[] kinds = ended ? new[] { "section", "clean", "left", "end" } : new[] { "section", "clean", "left", "rewind", "slip" };

                foreach (var line in play.Lines.Where(l => kinds.Any(k => l.StartsWith($"{{\"t\":\"{k}\"", StringComparison.Ordinal))).Select(Parse).OfType<JObject>())
                {
                    switch ((string?)line["t"])
                    {
                        case "section":
                            add();
                            spot = (double?)line["start"] is double from && (double?)line["end"] is double to ? spotIn(play, from, to) : null;
                            break;

                        case "clean" when line["next"] == null || line["next"]!.Type == JTokenType.Null:
                            last = spot is var (start, end) && (double?)line["speed"] is double speed ? (start, end, speed) : null;
                            spot = null;
                            break;

                        // Not learnt: only enough for then.
                        case "left":
                            last = null;
                            break;

                        case "rewind" or "slip":
                            reached = Math.Max(reached, (double?)line["missed"] ?? reached);
                            break;

                        case "end":
                            reached = Math.Max(reached, (double?)line["reached"] ?? reached);
                            break;
                    }
                }

                add();
                returned.AddRange(learnt.Where(s => wasPlayed(play, s.start, s.end, reached)).Select(s => (s.start, s.end)));
                learnt.RemoveAll(s => wasPlayed(play, s.start, s.end, reached));
                learnt.AddRange(inThisPlay.Where(s => !returned.Any(r => r.start < s.end && r.end > s.start) && !learnt.Any(r => r.start < s.end && r.end > s.start)));

                void add()
                {
                    if (last is var (start, end, speed))
                    {
                        inThisPlay.RemoveAll(s => s.start < end && s.end > start);
                        inThisPlay.Add((start, end, speed));
                    }

                    last = null;
                }
            }

            return learnt;
        }

        /// <summary>
        /// The part of a spot that this map has too, or null if there's none. All of it if this map was played.
        /// </summary>
        private static (double start, double end)? spotIn(SharedNotes? part, double start, double end) => part == null ? (start, end) : part.Within(start, end);

        private static (double start, double end)? spotIn(Play play, double start, double end)
        {
            if (play.Views == null)
                return spotIn(play.Part, start, end);

            foreach (var view in play.Views)
            {
                // A spot ends just after the start of its last note.
                var here = (start: Math.Max(start + view.Shift, view.Start), end: Math.Min(end + view.Shift, view.End + 2));

                if (here.end > here.start)
                    return here;
            }

            return null;
        }

        /// <summary>
        /// Whether a play got to a spot of this map.
        /// </summary>
        private static bool wasPlayed(Play play, double start, double end, double reached)
            => play.Views?.Any(v => start < v.End + 2 && end > v.Start && start - v.Shift <= reached) ?? (start <= reached && spotIn(play.Part, start, end) != null);

        /// <param name="Start">The line it starts with.</param>
        /// <param name="Lines">What was recorded about it after that.</param>
        /// <param name="Part">What the map it was on has in common with this one, or null if it was this one.</param>
        /// <param name="Mods">How its mods compare with those of the next play.</param>
        /// <param name="Views">Where it has the same notes at another time, as one of the two is made of parts of other maps. Null if neither is.</param>
        private record Play(JObject Start, List<string> Lines, SharedNotes? Part, ModsAre Mods, IReadOnlyList<View>? Views = null);

        /// <param name="Start">When the first note they have in common starts in this map.</param>
        /// <param name="End">When the last one starts in this map.</param>
        /// <param name="Shift">How much later it is here than it was in the play.</param>
        /// <param name="Random">Where the notes were in the play, if that was somewhere else than in the map they're from.</param>
        private record View(double Start, double End, double Shift, RandomPlacement? Random);

        private static Func<double, RandomPlacement?> placementsOf(Play play)
        {
            // The mod leaves parts which are already random as they are. Where it put the others can't be told later, as the map changes.
            if (partsOf(play.Start).Count > 0)
                return time => play.Views?.FirstOrDefault(v => time >= v.Start - 1 && time <= v.End + 1)?.Random;

            var all = RandomPlacement.Of(play.Start);
            return _ => all;
        }

        /// <summary>
        /// The parts of other maps that a recorded play was on, if it was on a map made of some.
        /// </summary>
        private static IReadOnlyList<PracticePart> partsOf(JObject play)
            => play["parts"] is JArray parts
                ? parts.OfType<JObject>().Select(p => new PracticePart((string)p["map"]!, (double)p["start"]!, (double)p["end"]!, (double)p["at"]!, new BeatmapDifficulty(), Random: randomOf(p))).ToArray()
                : Array.Empty<PracticePart>();

        private static RandomPlacement? randomOf(JObject part)
            => part["random"] is JObject random && (string?)random["map"] is string map && random["settings"] is JObject settings ? new RandomPlacement(map, settings.ToString(Formatting.None)) : null;

        /// <summary>
        /// Where a map has the same notes as one that was played, when at least one of the two is made of parts of other maps.
        /// </summary>
        private static List<View> viewsOf(string map, IReadOnlyList<PracticePart> parts, string played, IReadOnlyList<PracticePart> playedParts)
        {
            var everything = new BeatmapDifficulty();

            if (parts.Count == 0)
                parts = new[] { new PracticePart(map, double.NegativeInfinity, double.PositiveInfinity, double.NegativeInfinity, everything) };

            if (playedParts.Count == 0)
                playedParts = new[] { new PracticePart(played, double.NegativeInfinity, double.PositiveInfinity, double.NegativeInfinity, everything) };

            var views = new List<View>();

            foreach (var here in parts)
            {
                foreach (var there in playedParts.Where(p => p.Map == here.Map))
                {
                    double start = Math.Max(here.Start, there.Start);
                    double end = Math.Min(here.End, there.End);

                    if (end >= start)
                        views.Add(new View(start + shiftOf(here), end + shiftOf(here), shiftOf(here) - shiftOf(there), there.Random));
                }
            }

            return views.OrderBy(v => v.Start).ToList();

            static double shiftOf(PracticePart part) => double.IsInfinity(part.Start) ? 0 : part.Shift;
        }

        private enum ModsAre
        {
            Same,

            /// <summary>
            /// The same misses and the same notes, but rewound another way.
            /// </summary>
            SameNotes,

            /// <summary>
            /// The same misses, with the notes somewhere else or harder to read. For the player's speed on a map, that made less of a difference than which map it is.
            /// </summary>
            Alike,

            /// <summary>
            /// Any other mods on the same notes, also without a rewind mod: only where every play is asked for (the places the Practice map is made of).
            /// </summary>
            Other,
        }

        /// <summary>
        /// The mania mods that play a map with another number of keys: its notes are others then.
        /// </summary>
        private static string? keysOf(IEnumerable<string> mods)
            => mods.FirstOrDefault(m => m == "DS" || m.Length is 2 or 3 && m[^1] == 'K' && m[..^1].All(char.IsAsciiDigit));

        /// <summary>
        /// Mods which leave the rhythm and the speed of a map as they are.
        /// </summary>
        private static readonly string[] same_rhythm = { "RD", "MR", "HD", "ST", "TC", "SO" };

        /// <summary>
        /// How two plays' mods compare, or null if one says nothing about the other.
        /// </summary>
        private static ModsAre? compareMods(string[] mods, string[] others, bool anyMods = false)
        {
            if (mods.SequenceEqual(others))
                return ModsAre.Same;

            // What counts as a miss is all that matters of how it's rewound.
            string[] notes = mods.Select(missesOf).Order().ToArray();
            string[] otherNotes = others.Select(missesOf).Order().ToArray();

            if (notes.SequenceEqual(otherNotes))
                return ModsAre.SameNotes;

            if (notes.Except(same_rhythm).SequenceEqual(otherNotes.Except(same_rhythm)))
                return ModsAre.Alike;

            return anyMods && keysOf(mods) == keysOf(others) ? ModsAre.Other : null;

            static string missesOf(string mod) => mod == "RW" ? "RO" : mod == "RS" ? "OS" : mod;
        }

        /// <summary>
        /// The plays of a map with mods that can be compared, oldest first. Also those of the maps which have a part in common with it.
        /// </summary>
        private static IEnumerable<Play> playsOf(IEnumerable<string> lines, string map, string ruleset, IEnumerable<string> mods, IReadOnlyDictionary<string, SharedNotes>? shared = null,
                                                 IReadOnlyList<PracticePart>? parts = null, bool anyMods = false)
        {
            string[] wantedMods = thatMatter(mods);
            var plays = new Dictionary<string, Play>();

            foreach (string text in lines)
            {
                string id = IdOf(text);

                if (!text.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal))
                {
                    if (plays.TryGetValue(id, out var play))
                        play.Lines.Add(text);

                    continue;
                }

                if (Parse(text) is not JObject line || (string?)line["ruleset"] != ruleset || (string?)line["map"] is not string played)
                    continue;

                SharedNotes? part = null;
                List<View>? views = null;

                if (played != map && shared?.TryGetValue(played, out part) != true)
                {
                    var playedParts = partsOf(line);

                    if (playedParts.Count == 0 && !(parts?.Count > 0))
                        continue;

                    views = viewsOf(map, parts ?? Array.Empty<PracticePart>(), played, playedParts);

                    if (views.Count == 0)
                        continue;
                }

                if (compareMods(wantedMods, modsOf(line), anyMods) is ModsAre compared)
                    plays[id] = new Play(line, new List<string>(), part, compared, views);
            }

            return plays.Values;
        }

        internal static JObject? Parse(string line)
        {
            try
            {
                return JObject.Parse(line);
            }
            catch
            {
                // Cut off halfway, for example when the computer lost power.
                return null;
            }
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
