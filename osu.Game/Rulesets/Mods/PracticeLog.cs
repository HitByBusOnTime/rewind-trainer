// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Online.API;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Records how each play with a rewind mod went, in a file on this computer, so the mods can be compared by how fast they help.
    /// <see cref="PracticeHistory"/> reads a map's last speed from it.
    /// Every mod records the same things. What matters most is the first try at each object in a play: whatever happens
    /// after a rewind, the first try shows what was already learnt before.
    /// </summary>
    /// <remarks>
    /// One line per event, written as it happens so closing the game in the middle of a play loses nothing before the last rewind.
    /// </remarks>
    public class PracticeLog
    {
        public const string FILENAME = "practice-log.jsonl";

        /// <summary>
        /// Lines still to be written. Something else reading the file can refuse a write, which then waits for the next one.
        /// </summary>
        private readonly List<string> unwritten = new List<string>();

        private static readonly object write_lock = new object();

        private readonly Storage storage;
        private readonly IBeatmap beatmap;
        private readonly string id = Guid.NewGuid().ToString("N").Substring(0, 12);

        private readonly HashSet<HitObject> tried = new HashSet<HitObject>();

        /// <summary>
        /// Objects tried for the first time at full speed, and how many of those were missed.
        /// </summary>
        private int firstTries;

        private int firstMisses;
        private int rewinds;
        private double furthest = double.NegativeInfinity;
        private double seconds;
        private bool ended;

        /// <summary>
        /// What came of the first tries in each ten seconds of the map. A part can then be compared with itself in another play, as some are harder and slower than others.
        /// The timing is for easy maps: there's nothing to miss, but it can still get steadier.
        /// </summary>
        private readonly SortedDictionary<int, Part> parts = new SortedDictionary<int, Part>();

        private const double part_length = 10000;

        private class Part
        {
            public double Speeds;
            public int Tried;
            public int Missed;

            /// <summary>
            /// How far off each hit was, in real milliseconds.
            /// </summary>
            public readonly List<double> Offsets = new List<double>();
        }

        private Part partAt(double time)
        {
            // The first object can be pressed too early, before its own time.
            int index = Math.Max(0, (int)Math.Floor((time - starts.FirstOrDefault()) / part_length));

            if (!parts.TryGetValue(index, out var part))
                parts[index] = part = new Part();

            return part;
        }

        private readonly double lastStart;

        /// <summary>
        /// When there is something to hit. Notes hit together are one.
        /// </summary>
        private readonly double[] starts;

        private double tryFrom = double.NegativeInfinity;

        public PracticeLog(Storage storage, IBeatmap beatmap, Ruleset ruleset, IEnumerable<Mod> mods, bool speedsUp = false)
        {
            this.storage = storage;
            this.beatmap = beatmap;
            starts = beatmap.HitObjects.Select(h => h.StartTime).Distinct().Order().ToArray();
            lastStart = starts.LastOrDefault();

            var info = beatmap.BeatmapInfo;

            write(new
            {
                t = "play",
                v = 5,
                id,
                at = DateTimeOffset.UtcNow,
                ruleset = ruleset.ShortName,
                mod = mods.OfType<ModRewind>().FirstOrDefault()?.Acronym,
                mods = mods.Select(m => new APIMod(m)).ToArray(),
                map = info.MD5Hash,
                title = $"{info.Metadata.Artist} - {info.Metadata.Title} [{info.DifficultyName}]",
                stars = Math.Round(info.StarRating, 2),
                objects = beatmap.HitObjects.Count,
                start = beatmap.HitObjects.Select(h => h.StartTime).DefaultIfEmpty().Min(),
                end = beatmap.HitObjects.Select(h => h.GetEndTime()).DefaultIfEmpty().Max(),
                interval = roundOrNull(MeasuredMapSpeed.MedianInterval(starts)),
                // Whether easy parts speed up.
                speedsUp,
            });
        }

        /// <summary>
        /// Real time spent playing, without pauses.
        /// </summary>
        public void AddTime(double milliseconds) => seconds += milliseconds / 1000;

        /// <summary>
        /// Call for every result, hit or missed.
        /// </summary>
        /// <returns>Whether this was the first try at the object in this play.</returns>
        /// <param name="result">The result.</param>
        /// <param name="speed">The speed it was played at.</param>
        /// <param name="repeating">Whether a spot is being repeated.</param>
        public bool Tried(JudgementResult result, double speed, bool repeating)
        {
            var hitObject = result.HitObject;

            furthest = Math.Max(furthest, hitObject.StartTime);

            if (!tried.Add(hitObject))
                return false;

            // What's first tried while a spot is slowed down is too easy to say anything.
            if (!repeating)
            {
                firstTries++;

                var part = partAt(hitObject.StartTime);
                part.Tried++;
                part.Speeds += speed;

                if (HitEventExtensions.AffectsUnstableRate(hitObject, result.Type))
                    part.Offsets.Add(result.TimeOffset / speed);
            }

            return true;
        }

        /// <summary>
        /// Whether the whole map has been tried.
        /// </summary>
        public bool AllTried => !ended && furthest >= lastStart && beatmap.HitObjects.All(tried.Contains);

        /// <summary>
        /// Whether nothing as late in the map has been tried yet, for a miss which isn't of an object, like a stray press.
        /// </summary>
        public bool IsNew(double time) => time > furthest;

        /// <param name="from">When the miss happened.</param>
        /// <param name="missed">The time of what was missed.</param>
        /// <param name="to">Where it rewinds to.</param>
        /// <param name="speed">The speed it was played at.</param>
        /// <param name="first">Whether it was the first try in this play.</param>
        /// <param name="halfClean">The estimated speed of <see cref="StuckSpots.HalfCleanSpeed"/>, if a spot is being repeated.</param>
        /// <param name="repeating">Whether a spot was already being repeated.</param>
        public void Rewound(double from, double missed, double to, double speed, bool first, double? halfClean, bool repeating)
        {
            // Raw facts only. What they say about how much time the player needs is worked out from this file afterwards, so that can change without changing the game.
            int hit = starts.Count(s => s >= tryFrom && s < missed);
            double gap = missed - starts.Where(s => s < missed).DefaultIfEmpty(missed).Max();
            tryFrom = to;

            rewinds++;

            if (first && !repeating)
            {
                firstMisses++;
                partAt(missed).Missed++;
            }

            write(new { t = "rewind", id, real = round(seconds), from = round(from), missed = round(missed), to = round(to), speed, first, tried = firstTries, hit, gap = round(gap), halfClean = percent(halfClean), repeating });
        }

        /// <summary>
        /// The map plays faster or slower from here, outside of a spot being repeated.
        /// </summary>
        public void SpeedChanged(double at, double speed)
            => write(new { t = "speed", id, real = round(seconds), at = round(at), speed, tried = firstTries });

        /// <summary>
        /// A spot starts being repeated. Its intervals are between the starts of notes one after another, at the music's normal speed.
        /// </summary>
        public void Stuck(double start, double end, double nextSpeed, double? halfClean, double fullSpeed)
        {
            var notes = starts.Where(s => s >= start && s < end).ToList();
            double? tightest = notes.Count < 2 ? null : notes.Zip(notes.Skip(1), (a, b) => b - a).Min();

            write(new
            {
                t = "section",
                id,
                real = round(seconds),
                start = round(start),
                end = round(end),
                notes = notes.Count,
                interval = roundOrNull(MeasuredMapSpeed.MedianInterval(notes)),
                tightest = roundOrNull(tightest),
                next = nextSpeed,
                halfClean = percent(halfClean),
                full = fullSpeed,
            });
        }

        /// <summary>
        /// A clean pass at a spot being repeated. The next speed is null once it's learnt and the map goes on.
        /// </summary>
        public void Passed(double from, double? to, double speed, double? nextSpeed, double? halfClean)
        {
            tryFrom = to ?? from;
            write(new { t = "clean", id, real = round(seconds), from = round(from), to = to == null ? (double?)null : round(to.Value), speed, next = nextSpeed, halfClean = percent(halfClean) });
        }

        /// <param name="finished">Whether the map was played to its end.</param>
        /// <param name="mapSpeed">The <see cref="MeasuredMapSpeed.Estimate"/>, if easy parts were sped up.</param>
        /// <param name="topSpeed">The <see cref="MeasuredMapSpeed.KeptUp"/>, if easy parts were sped up.</param>
        /// <param name="usualSpeed">The <see cref="MeasuredMapSpeed.UsualSpeed"/>, if easy parts were sped up.</param>
        public void End(bool finished, double? mapSpeed = null, double? topSpeed = null, double? usualSpeed = null)
        {
            if (ended)
                return;

            ended = true;

            write(new { t = "end", id, real = round(seconds), rewinds, tried = firstTries, firstMisses, reached = tried.Count == 0 ? (double?)null : round(furthest), finished, mapSpeed = percent(mapSpeed), topSpeed = percent(topSpeed), usualSpeed = percent(usualSpeed), parts = parts.Select(p => describe(p.Key, p.Value)) });
        }

        private object describe(int index, Part part)
        {
            var offsets = part.Offsets;
            double? offset = offsets.Count == 0 ? null : offsets.Average();
            double? timing = offsets.Count < 2 ? null : Math.Sqrt(offsets.Sum(o => (o - offset!.Value) * (o - offset.Value)) / (offsets.Count - 1));

            return new
            {
                at = round(starts.FirstOrDefault() + index * part_length),
                speed = percent(part.Tried == 0 ? null : part.Speeds / part.Tried),
                tried = part.Tried,
                missed = part.Missed,
                timed = offsets.Count,
                offset = roundOrNull(offset),
                timing = roundOrNull(timing),
            };
        }

        private static double? percent(double? speed) => speed == null ? null : Math.Round(speed.Value, 3);

        private static double? roundOrNull(double? value) => value == null ? null : round(value.Value);

        private static double round(double value) => Math.Round(value, 1);

        private void write(object line)
        {
            try
            {
                lock (write_lock)
                {
                    unwritten.Add(JsonConvert.SerializeObject(line, Formatting.None) + "\n");

                    using (var stream = storage.GetStream(FILENAME, FileAccess.Write, FileMode.Append))
                    using (var writer = new StreamWriter(stream))
                        writer.Write(string.Concat(unwritten));

                    unwritten.Clear();
                }
            }
            catch (Exception e)
            {
                // Never worth disturbing a play for.
                Logger.Log($"Couldn't record practice: {e.Message}");
            }
        }
    }
}
