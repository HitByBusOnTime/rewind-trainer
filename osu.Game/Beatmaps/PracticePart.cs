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
    /// <param name="Chosen">If it isn't a spot the player got stuck at but chosen by the shapes of its notes, the code of its shape most missed (<see cref="Rulesets.Mods.ShapeCatalog.CodeOf"/>).
    /// Maps made before 2026-12-18 have the name of a pattern here.</param>
    /// <param name="Random">Where the mod Random had put its notes when the player missed them, and so where they are here. Null if they're where they were made to be.</param>
    /// <param name="CountIn">How many beats of its music it starts with before its first note, if fewer than a measure. Null for a measure, as every part had before 2026-12-18.</param>
    /// <param name="Predicted">The chance it would be missed at the first try, as predicted when it was chosen, so how well that's predicted can be checked from the record.
    /// Null for parts chosen before 2026-12-20.</param>
    /// <param name="Timing">Whether it was chosen for the player's timing there, not for misses: in it hits that aren't the best there is count as missing once there are as many
    /// as the player usually has (<paramref name="UsualNotBest"/>).</param>
    /// <param name="UsualNotBest">For a part chosen for timing, the player's usual share of hits that aren't the best: fewer than that in it passes it (2026-12-20). Zero for parts
    /// made before, where any hit that isn't the best counts as missing.</param>
    /// <param name="Jumps">If its jumps were made faster, to the speed the player's hand is late at (osu!): that, in radii per second of the song (2026-12-21). Null if they're as made.</param>
    /// <param name="Foundation">Whether it isn't here because the player misses it, but because many of the parts they miss are built on it: an easy one, which has to be done perfectly
    /// (2026-12-24: "to go even farther above you need a strong fundation ... make it so it needs to be done SS", <see cref="Rulesets.Mods.PracticeSpots.Foundations"/>).</param>
    /// <param name="Accuracy">How accurate the player has to be in it: the share of the hit windows that counts as a miss there, from the outside in (2026-12-24,
    /// <see cref="Rulesets.Mods.PracticeAccuracy"/>). Null if any hit will do.</param>
    /// <param name="Sliders">Whether it was chosen for sliders with the next note right after them, as the player lets go of those too early (2026-12-26, <see cref="Rulesets.Mods.HurriedSliders"/>).</param>
    /// <param name="Leaving">Whether it was chosen for jumps the player's hand leaves the circle before too late for (osu!, 2026-12-26, <see cref="Rulesets.Mods.LateLeaving"/>).</param>
    /// <param name="Hidden">Whether it's played with the mod Hidden, as there's a sign that seeing its notes all the way keeps the player from learning them (2026-12-26,
    /// <see cref="Rulesets.Mods.HiddenSigns"/>). False where there's one too, but it's what those are compared with or it's time to see what was learnt. Null where there's none.</param>
    /// <param name="Yesterday">Whether the player got stuck at it the last day they played, and it comes first for that (2026-12-27, <see cref="Rulesets.Mods.PracticeSpots.StuckYesterday"/>).
    /// False for one of those that's where it would be anyway, to compare them with. Null for all others.</param>
    /// <param name="Due">Whether it was missed at the first try earlier that day, and comes back first for that (2026-12-28, <see cref="Rulesets.Mods.SameDayTrial"/>).</param>
    /// <param name="AccurateAfterMiss">Whether any hit will do in it until something is missed, and only the pass that gets the player past that has to be as accurate as <paramref name="Accuracy"/>
    /// (2026-12-30, <see cref="Rulesets.Mods.AccuratePass"/>). False for a part as hard as those where any hit will do all the time, to compare them with. Null for all others.</param>
    public record PracticePart(string Map, double Start, double End, double At, BeatmapDifficulty Difficulty, string? Chosen = null, RandomPlacement? Random = null, int? CountIn = null,
                               double? Predicted = null, bool Timing = false, double UsualNotBest = 0, double? Jumps = null, bool Foundation = false, double? Accuracy = null,
                               bool Sliders = false, bool? Hidden = null, bool Leaving = false, bool? Yesterday = null, bool Due = false, bool? AccurateAfterMiss = null)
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
            number(Difficulty.SliderMultiplier), number(Difficulty.SliderTickRate), Chosen ?? string.Empty, extras,
        }.Concat(Random == null ? Array.Empty<string>() : new[] { Random.Map, Random.Settings }));

        /// <summary>
        /// The count-in, and since 2026-12-20 what was predicted and whether it's for timing, after semicolons: short, so it's never taken for a map's hash by the older code.
        /// </summary>
        private string extras => (CountIn?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)
                                 + (Predicted is double predicted ? ";p" + predicted.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty)
                                 + (Timing ? ";t" + (UsualNotBest > 0 ? UsualNotBest.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty) : string.Empty)
                                 + (Jumps is double jumps ? ";j" + jumps.ToString("0.#", CultureInfo.InvariantCulture) : string.Empty)
                                 + (Foundation ? ";c" : string.Empty)
                                 + (Accuracy is double accuracy ? ";a" + number(accuracy) : string.Empty)
                                 + (Sliders ? ";s" : string.Empty)
                                 + (Leaving ? ";l" : string.Empty)
                                 + (Hidden is bool hidden ? hidden ? ";h1" : ";h0" : string.Empty)
                                 + (Yesterday is bool yesterday ? yesterday ? ";y1" : ";y0" : string.Empty)
                                 + (Due ? ";d" : string.Empty)
                                 + (AccurateAfterMiss is bool afterMiss ? afterMiss ? ";r1" : ";r0" : string.Empty);

        public static PracticePart Decode(string line)
        {
            // The settings come last, as there may be more commas in them.
            string[] values = line.Split(',', 12);
            string? rest = values.ElementAtOrDefault(11);
            int? countIn = null;
            double? predicted = null;
            bool timing = false;
            double usualNotBest = 0;
            double? jumps = null;
            bool foundation = false;
            double? accuracy = null;
            bool sliders = false;
            bool leaving = false;
            bool? hidden = null;
            bool? yesterday = null;
            bool due = false;
            bool? accurateAfterMiss = null;

            // The count-in came after 2026-12-18, before the placement: a map's hash is much longer.
            if (rest != null)
            {
                int comma = rest.IndexOf(',');
                string first = comma < 0 ? rest : rest[..comma];

                // With all of them it can be longer than that, but a hash has no semicolons.
                if (first.Length < 16 || first.Contains(';'))
                {
                    string[] extras = first.Split(';');
                    countIn = int.TryParse(extras[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int beats) ? beats : null;

                    foreach (string extra in extras.Skip(1))
                    {
                        if (extra.StartsWith('t'))
                        {
                            timing = true;

                            if (extra.Length > 1 && double.TryParse(extra[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out double usual))
                                usualNotBest = usual;
                        }
                        else if (extra.StartsWith('p') && double.TryParse(extra[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out double chance))
                            predicted = chance;
                        else if (extra.StartsWith('j') && double.TryParse(extra[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out double speed))
                            jumps = speed;
                        else if (extra == "c")
                            foundation = true;
                        else if (extra == "s")
                            sliders = true;
                        else if (extra == "l")
                            leaving = true;
                        else if (extra == "d")
                            due = true;
                        else if (extra.StartsWith('h'))
                            hidden = extra == "h1";
                        else if (extra.StartsWith('y'))
                            yesterday = extra == "y1";
                        else if (extra.StartsWith('r'))
                            accurateAfterMiss = extra == "r1";
                        else if (extra.StartsWith('a') && double.TryParse(extra[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out double level))
                            accuracy = level;
                    }

                    rest = comma < 0 ? null : rest[(comma + 1)..];
                }
            }

            string[]? placement = rest?.Split(',', 2);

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

            return new PracticePart(values[0], at(1), at(2), at(3), difficulty, string.IsNullOrEmpty(values.ElementAtOrDefault(10)) ? null : values[10],
                placement?.Length == 2 ? new RandomPlacement(placement[0], placement[1]) : null, countIn, predicted, timing, usualNotBest, jumps, foundation, accuracy, sliders, hidden, leaving, yesterday, due,
                accurateAfterMiss);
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
