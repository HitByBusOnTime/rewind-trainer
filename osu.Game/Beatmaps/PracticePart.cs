// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using osu.Game.Online.API;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Beatmaps
{
    /// <summary>
    /// A part of another map, in a map that's made of many of them to practise (see <see cref="PracticeMapBuilder"/>).
    /// </summary>
    /// <param name="Map">The <see cref="BeatmapInfo.MD5Hash"/> of the map it's from.</param>
    /// <param name="Start">When its first note starts there.</param>
    /// <param name="End">When its last note starts there.</param>
    /// <param name="At">When its first note starts here.</param>
    /// <param name="Difficulty">The settings it's played with, which are the other map's.</param>
    /// <param name="Pattern">What it's here for, if it isn't a spot the player got stuck at but more of a pattern they often miss.</param>
    /// <param name="Random">Where the mod Random had put its notes when the player missed them, and so where they are here. Null if they're where they were made to be.</param>
    public record PracticePart(string Map, double Start, double End, double At, BeatmapDifficulty Difficulty, NotePattern? Pattern = null, RandomPlacement? Random = null)
    {
        /// <summary>
        /// How much later everything is here than in the map it's from.
        /// </summary>
        public double Shift => At - Start;

        /// <summary>
        /// Whether a note at a time in this map belongs to it.
        /// </summary>
        public bool Contains(double time) => time >= At - 1 && time <= End + Shift + 1;

        public string Encode() => string.Join(',', new[]
        {
            Map, number(Start), number(End), number(At), number(Difficulty.DrainRate), number(Difficulty.CircleSize), number(Difficulty.OverallDifficulty), number(Difficulty.ApproachRate),
            number(Difficulty.SliderMultiplier), number(Difficulty.SliderTickRate), Pattern?.ToString() ?? string.Empty,
        }.Concat(Random == null ? Array.Empty<string>() : new[] { Random.Map, Random.Settings }));

        public static PracticePart Decode(string line)
        {
            // The settings come last, as there may be more commas in them.
            string[] values = line.Split(',', 13);

            double at(int index) => double.Parse(values[index], CultureInfo.InvariantCulture);

            var difficulty = new BeatmapDifficulty
            {
                DrainRate = (float)at(4),
                CircleSize = (float)at(5),
                OverallDifficulty = (float)at(6),
                ApproachRate = (float)at(7),
                SliderMultiplier = at(8),
                SliderTickRate = at(9),
            };

            return new PracticePart(values[0], at(1), at(2), at(3), difficulty, Enum.TryParse(values.ElementAtOrDefault(10), out NotePattern pattern) ? pattern : null,
                values.Length > 12 ? new RandomPlacement(values[11], values[12]) : null);
        }

        private static string number(double value) => value.ToString(CultureInfo.InvariantCulture);

        private static string number(float value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Where the mod Random put the notes of a map in a play.
    /// </summary>
    /// <param name="Map">The <see cref="BeatmapInfo.MD5Hash"/> of the map that was played. It can be another one with the same notes in it, like a copy with only a section.</param>
    /// <param name="Settings">The settings of the mod as JSON, the seed among them. With the same ones it puts the notes of the same map in the same places again.</param>
    public record RandomPlacement(string Map, string Settings)
    {
        private const string acronym = "RD";

        /// <summary>
        /// The placement of a recorded play, or null if it was played without the mod.
        /// </summary>
        /// <param name="play">The line the play starts with.</param>
        internal static RandomPlacement? Of(JObject play)
        {
            var settings = (play["mods"] as JArray)?.OfType<JObject>().FirstOrDefault(m => (string?)m["acronym"] == acronym)?["settings"] as JObject;

            return settings?["seed"] != null && (string?)play["map"] is string map ? new RandomPlacement(map, settings.ToString(Formatting.None)) : null;
        }

        /// <summary>
        /// The mod that puts the notes there again.
        /// </summary>
        public Mod ToMod(Ruleset ruleset)
            => new APIMod { Acronym = acronym, Settings = JsonConvert.DeserializeObject<Dictionary<string, object>>(Settings) ?? new Dictionary<string, object>() }.ToMod(ruleset);
    }

    /// <summary>
    /// A map whose <see cref="IBeatmap.PracticeParts"/> can be set.
    /// </summary>
    public interface IBeatmapWithParts
    {
        IReadOnlyList<PracticePart> PracticeParts { get; set; }
    }

    public static class PracticePartExtensions
    {
        /// <summary>
        /// The part of a map that a time is in: the last one that has started. Null if it isn't made of parts.
        /// </summary>
        public static PracticePart? PartAt(this IReadOnlyList<PracticePart> parts, double time) => parts.Count == 0 ? null : parts.LastOrDefault(p => time >= p.At - 1) ?? parts[0];

        /// <summary>
        /// The settings something at a time is played with: the map's, except where it's made of parts which have their own.
        /// </summary>
        public static BeatmapDifficulty DifficultyAt(this IBeatmap beatmap, double time) => beatmap.PracticeParts.PartAt(time)?.Difficulty ?? beatmap.Difficulty;
    }
}
