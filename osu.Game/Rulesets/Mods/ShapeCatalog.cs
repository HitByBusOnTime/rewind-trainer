// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Legacy;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Every shape three notes in a row can have in a mode, and how much more (or less) the player misses each than the speed model expects
    /// (2026-12-18, the user: "dont use labales at all", "just make the catalog, like how many combinations can be there, all of them").
    /// A shape is how each of three notes in a row is reached, measured, not named: how long after the note before it (in beats); in osu! also how far away,
    /// at what turn and as what (circle, slider, slider that goes back); in taiko its colour, size and kind; in catch how far and which way; in mania how many keys,
    /// whether it repeats a key of the two before, what's held and long notes. Every combination of those is in it, whether any map has it or not:
    /// what the player misses at one comes from every other shape that shares parts of it.
    /// </summary>
    public class ShapeCatalog
    {
        /// <summary>
        /// How many notes in a row make a shape.
        /// </summary>
        public const int STEPS = 3;

        /// <summary>
        /// One measurement of how a note is reached, and the values it can have.
        /// </summary>
        /// <param name="Name">What's measured.</param>
        /// <param name="Values">What it can be.</param>
        /// <param name="ChangedByRandom">Whether the mod Random changes it, so a play with Random says nothing about it (in the map as it was made).</param>
        public record Part(string Name, string[] Values, bool ChangedByRandom = false);

        private static readonly double[] beat_shares = { 1 / 8d, 1 / 6d, 1 / 4d, 1 / 3d, 1 / 2d, 3 / 4d, 1, 2 };

        private static readonly Part gap = new Part("after", new[] { "1/8 beat", "1/6 beat", "1/4 beat", "1/3 beat", "1/2 beat", "3/4 beat", "1 beat", "2+ beats" });

        private static readonly Part[] osu_parts =
        {
            gap,
            new Part("distance", new[] { "on top", "close", "spaced", "jump", "far jump" }),
            new Part("turn", new[] { "no turn", "straight on", "to the side", "back" }, true),
            new Part("as", new[] { "circle", "slider", "slider that goes back" }),
        };

        private static readonly Part[] taiko_parts =
        {
            gap,
            new Part("colour", new[] { "don", "kat" }, true),
            new Part("size", new[] { "small", "big" }),
            new Part("kind", new[] { "hit", "roll" }),
        };

        private static readonly Part[] catch_parts =
        {
            gap,
            new Part("move", new[] { "none", "a little", "some", "far", "very far" }),
            new Part("way", new[] { "-", "same way", "other way" }),
        };

        private static readonly Part[] mania_parts =
        {
            gap,
            new Part("keys", new[] { "1 key", "2 keys", "3 keys", "4+ keys" }),
            new Part("repeats", new[] { "new keys", "same key again", "key from before" }),
            new Part("held", new[] { "nothing held", "1 held", "2+ held" }),
            new Part("long", new[] { "tap", "long note" }),
        };

        /// <summary>
        /// What's measured of each note in a ruleset (by its <see cref="RulesetInfo.OnlineID"/>).
        /// </summary>
        public static IReadOnlyList<Part> PartsOf(int ruleset) => ruleset switch
        {
            1 => taiko_parts,
            2 => catch_parts,
            3 => mania_parts,
            _ => osu_parts,
        };

        /// <summary>
        /// How many ways one note can be reached.
        /// </summary>
        public static int WaysToReach(int ruleset) => PartsOf(ruleset).Aggregate(1, (all, part) => all * part.Values.Length);

        /// <summary>
        /// How many shapes there are: every way of reaching each of <see cref="STEPS"/> notes in a row.
        /// </summary>
        public static long Combinations(int ruleset) => (long)Math.Pow(WaysToReach(ruleset), STEPS);

        /// <summary>
        /// A shape as a number, the same for the same shape in any map.
        /// </summary>
        public static long CodeOf(int ruleset, int[] shape)
        {
            var parts = PartsOf(ruleset);
            long code = 0;

            for (int i = 0; i < shape.Length; i++)
                code = code * parts[i % parts.Count].Values.Length + shape[i];

            return code;
        }

        /// <summary>
        /// The shape a number stands for (<see cref="CodeOf"/>).
        /// </summary>
        public static int[] FromCode(int ruleset, long code)
        {
            var parts = PartsOf(ruleset);
            int[] shape = new int[STEPS * parts.Count];

            for (int i = shape.Length - 1; i >= 0; i--)
            {
                int values = parts[i % parts.Count].Values.Length;
                shape[i] = (int)(code % values);
                code /= values;
            }

            return shape;
        }

        /// <summary>
        /// The shape a part was chosen for, in words: what <see cref="PracticeSpots.Spot.Chosen"/> has. Empty for a spot the player got stuck at; the old name of a pattern as it is.
        /// </summary>
        public static string DescribeCode(int ruleset, string? code) => code == null ? string.Empty : long.TryParse(code, out long number) ? Describe(ruleset, FromCode(ruleset, number)) : code;

        /// <summary>
        /// A shape in words, the earliest note first.
        /// </summary>
        public static string Describe(int ruleset, int[] shape)
        {
            var parts = PartsOf(ruleset);
            var notes = new List<string>();

            for (int step = 0; step < STEPS; step++)
                notes.Add(string.Join(", ", parts.Select((p, i) => p.Values[shape[step * parts.Count + i]])));

            return string.Join(" | ", notes);
        }

        /// <summary>
        /// Notes which start this close together are hit as one, like a chord.
        /// </summary>
        private const double same_time = 10;

        /// <summary>
        /// The shape of each note of a map: for each of <see cref="STEPS"/> notes up to it (the earliest first), the value of each of its <see cref="PartsOf"/>.
        /// </summary>
        /// <param name="beatmap">The map, as it's played.</param>
        /// <param name="ruleset">The ruleset's <see cref="RulesetInfo.OnlineID"/>.</param>
        /// <returns>For each time something has to be hit, its shape.</returns>
        public static IReadOnlyDictionary<double, int[]> Of(IBeatmap beatmap, int ruleset)
        {
            var groups = new List<List<HitObject>>();

            foreach (var o in beatmap.HitObjects.OrderBy(o => o.StartTime))
            {
                if (groups.Count > 0 && o.StartTime - groups[^1][0].StartTime <= same_time)
                    groups[^1].Add(o);
                else
                    groups.Add(new List<HitObject> { o });
            }

            var notes = groups.Select(g => g[0]).ToArray();
            var parts = PartsOf(ruleset);
            float diameter = 128 * LegacyRulesetExtensions.CalculateScaleFromCircleSize(beatmap.Difficulty.CircleSize);
            var steps = new int[notes.Length][];

            for (int i = 0; i < notes.Length; i++)
            {
                var step = new int[parts.Count];
                double beat = beatmap.ControlPointInfo.TimingPointAt(notes[i].StartTime).BeatLength;
                step[0] = i == 0 || beat <= 0 ? beat_shares.Length - 1 : nearest(beat_shares, (notes[i].StartTime - notes[i - 1].StartTime) / beat);

                switch (ruleset)
                {
                    case 1:
                        step[1] = isRim(notes[i]) ? 1 : 0;
                        step[2] = groups[i].Any(o => o.Samples.Any(s => s.Name == HitSampleInfo.HIT_FINISH)) ? 1 : 0;
                        step[3] = notes[i] is IHasDuration ? 1 : 0;
                        break;

                    case 2:
                        float move = i == 0 ? 0 : Math.Abs(xOf(notes[i]) - xOf(notes[i - 1])) / diameter;
                        step[1] = i == 0 ? 0 : moveOf(move);

                        float before = i < 2 ? 0 : xOf(notes[i - 1]) - xOf(notes[i - 2]);
                        float after = i == 0 ? 0 : xOf(notes[i]) - xOf(notes[i - 1]);
                        step[2] = Math.Abs(before) < diameter * 0.3f || Math.Abs(after) < diameter * 0.3f ? 0 : before * after > 0 ? 1 : 2;
                        break;

                    case 3:
                        var columns = groups[i].Select(columnOf).ToHashSet();
                        step[1] = Math.Min(groups[i].Count, 4) - 1;
                        step[2] = i >= 1 && groups[i - 1].Any(o => columns.Contains(columnOf(o))) ? 1
                            : i >= 2 && groups[i - 2].Any(o => columns.Contains(columnOf(o))) ? 2
                            : 0;

                        int held = 0;

                        for (int j = i - 1; j >= Math.Max(0, i - 16); j--)
                            held += groups[j].Count(o => o.GetEndTime() > notes[i].StartTime + same_time);

                        step[3] = Math.Min(held, 2);
                        step[4] = groups[i].Any(o => o.GetEndTime() - o.StartTime > same_time) ? 1 : 0;
                        break;

                    default:
                        float distance = i == 0 ? 0 : (positionOf(notes[i]) - endOf(notes[i - 1])).Length / diameter;
                        step[1] = i == 0 ? 0 : distance < 0.3f ? 0 : distance < 1.2f ? 1 : distance < 2.5f ? 2 : distance < 4 ? 3 : 4;

                        if (i >= 2)
                        {
                            var from = positionOf(notes[i - 1]) - endOf(notes[i - 2]);
                            var to = positionOf(notes[i]) - endOf(notes[i - 1]);

                            if (from.Length >= diameter / 2 && to.Length >= diameter / 2)
                            {
                                float turn = Vector2.Dot(from.Normalized(), to.Normalized());
                                step[2] = turn > 0.5f ? 1 : turn > -0.5f ? 2 : 3;
                            }
                        }

                        step[3] = notes[i] is IHasPathWithRepeats slider ? slider.RepeatCount > 0 ? 2 : 1 : 0;
                        break;
                }

                steps[i] = step;
            }

            // Before the first note: as if it came long after nothing.
            int[] nothing = new int[parts.Count];
            nothing[0] = beat_shares.Length - 1;

            var result = new Dictionary<double, int[]>();

            for (int i = 0; i < notes.Length; i++)
            {
                int[] shape = new int[STEPS * parts.Count];

                for (int step = 0; step < STEPS; step++)
                {
                    int note = i - (STEPS - 1) + step;
                    Array.Copy(note < 0 ? nothing : steps[note], 0, shape, step * parts.Count, parts.Count);
                }

                foreach (var o in groups[i])
                    result[o.StartTime] = shape;
            }

            return result;

            static int moveOf(float move) => move < 0.3f ? 0 : move < 1 ? 1 : move < 2.5f ? 2 : move < 4 ? 3 : 4;
        }

        private static int nearest(double[] values, double value)
        {
            if (value >= values[^1])
                return values.Length - 1;

            int best = 0;

            for (int i = 1; i < values.Length; i++)
            {
                if (Math.Abs(Math.Log(values[i] / value)) < Math.Abs(Math.Log(values[best] / value)))
                    best = i;
            }

            return best;
        }

        private static bool isRim(HitObject o) => o.Samples.Any(s => s.Name == HitSampleInfo.HIT_CLAP || s.Name == HitSampleInfo.HIT_WHISTLE);

        private static Vector2 positionOf(HitObject o) => (o as IHasPosition)?.Position ?? Vector2.Zero;

        private static Vector2 endOf(HitObject o) => positionOf(o) + ((o as IHasPathWithRepeats)?.CurvePositionAt(1) ?? Vector2.Zero);

        private static float xOf(HitObject o) => (o as IHasXPosition)?.X ?? 0;

        private static int columnOf(HitObject o) => (o as IHasColumn)?.Column ?? 0;

        /// <summary>
        /// One first try at a note, for <see cref="Fit"/>.
        /// </summary>
        /// <param name="Map">The map it's in.</param>
        /// <param name="Shape">Its shape (<see cref="Of"/>).</param>
        /// <param name="Placed">Whether Random was on, so the <see cref="Part.ChangedByRandom"/> parts of the shape are unknown.</param>
        /// <param name="Expected">How many misses the speed model expects there (as a rate: the chance is 1 - e^-rate).</param>
        /// <param name="Speed">The speed it was played at, as a share of the player's own speed on that map.</param>
        /// <param name="Slope">How much faster the speed model's expected misses grow than the speed there (d ln expected / d ln speed).</param>
        /// <param name="Missed">Whether it was missed.</param>
        /// <param name="Time">When the note is in the map.</param>
        /// <param name="Cause">Why it was missed, if it was and that was recorded (one of <see cref="MissCauses.ALL"/>).</param>
        public record Try(string Map, int[] Shape, bool Placed, double Expected, double Speed, double Slope, bool Missed, double Time = 0, string? Cause = null);

        public readonly int Ruleset;

        private readonly IReadOnlyList<Part> parts;

        /// <summary>
        /// Where each kind of feature starts in <see cref="weights"/>.
        /// </summary>
        private readonly int[] mainAt, pairAt, linkAt;

        /// <summary>
        /// How many features there are of each part of each note on its own (the first ones in <see cref="weights"/>): what tells the causes apart.
        /// </summary>
        private readonly int mainCount;

        private readonly int slopeAt;

        private readonly double[] weights;

        /// <summary>
        /// How many misses the speed model is short by, all in all: its expected misses times this are as many as the player's.
        /// </summary>
        public double Usual { get; private set; } = 1;

        /// <summary>
        /// The usual <see cref="Try.Slope"/>: how much the speed model expects slowing down to take away.
        /// </summary>
        public double UsualSlope { get; private set; }

        /// <summary>
        /// How much better the catalog tells the player's misses on maps it didn't learn from than the speed model alone (in log-likelihood), or 0 when it doesn't.
        /// </summary>
        public double Gain { get; private set; }

        /// <summary>
        /// The first tries it learnt from, and how many were missed.
        /// </summary>
        public int Tries { get; private set; }

        public int Misses { get; private set; }

        /// <summary>
        /// How each ridge tried did on the maps it didn't learn from, and what that could be off by: to look into how it was learnt.
        /// </summary>
        public readonly List<(double ridge, double gain, double spread)> Steps = new List<(double, double, double)>();

        /// <summary>
        /// For each shape the player has tried (by <see cref="CodeOf"/>): tries, misses, and the misses the speed model expects.
        /// </summary>
        public readonly Dictionary<long, (int[] shape, int tries, int misses, double expected)> Played = new Dictionary<long, (int[], int, int, double)>();

        /// <summary>
        /// An empty catalog: every shape as the speed model has it.
        /// </summary>
        public ShapeCatalog(int ruleset)
        {
            Ruleset = ruleset;
            parts = PartsOf(ruleset);

            int at = 0;
            mainAt = new int[STEPS * parts.Count];

            for (int i = 0; i < mainAt.Length; i++)
            {
                mainAt[i] = at;
                at += parts[i % parts.Count].Values.Length;
            }

            mainCount = at;
            pairAt = new int[STEPS * parts.Count * parts.Count];

            for (int step = 0; step < STEPS; step++)
            {
                for (int p = 0; p < parts.Count; p++)
                {
                    for (int q = p + 1; q < parts.Count; q++)
                    {
                        pairAt[(step * parts.Count + p) * parts.Count + q] = at;
                        at += parts[p].Values.Length * parts[q].Values.Length;
                    }
                }
            }

            linkAt = new int[STEPS * parts.Count];

            for (int step = 1; step < STEPS; step++)
            {
                for (int p = 0; p < parts.Count; p++)
                {
                    linkAt[step * parts.Count + p] = at;
                    at += parts[p].Values.Length * parts[p].Values.Length;
                }
            }

            slopeAt = at;
            at += parts.Sum(p => p.Values.Length);
            weights = new double[at];
        }

        /// <summary>
        /// The features of a shape: each part of each note, each two parts of a note together, and each part of a note with the same of the note before.
        /// Parts that aren't known are left out.
        /// </summary>
        private List<int> featuresOf(int[] shape, bool placed)
        {
            var features = new List<int>();
            int count = parts.Count;
            bool known(int part) => !placed || !parts[part].ChangedByRandom;

            for (int step = 0; step < STEPS; step++)
            {
                for (int p = 0; p < count; p++)
                {
                    if (!known(p))
                        continue;

                    int value = shape[step * count + p];
                    features.Add(mainAt[step * count + p] + value);

                    for (int q = p + 1; q < count; q++)
                    {
                        if (known(q))
                            features.Add(pairAt[(step * count + p) * count + q] + value * parts[q].Values.Length + shape[step * count + q]);
                    }

                    if (step > 0)
                        features.Add(linkAt[step * count + p] + shape[(step - 1) * count + p] * parts[p].Values.Length + value);
                }
            }

            return features;
        }

        /// <summary>
        /// The features that tell how much the speed matters at a shape: each part of its last note.
        /// </summary>
        private IEnumerable<int> slopeFeaturesOf(int[] shape, bool placed)
        {
            int at = slopeAt;

            for (int p = 0; p < parts.Count; p++)
            {
                if (!placed || !parts[p].ChangedByRandom)
                    yield return at + shape[(STEPS - 1) * parts.Count + p];

                at += parts[p].Values.Length;
            }
        }

        /// <summary>
        /// How many times as often as the speed model expects the player misses at a shape, at their own speed.
        /// </summary>
        public double TimesAsOften(int[] shape, bool placed = false) => Math.Exp(Math.Clamp(featuresOf(shape, placed).Sum(f => weights[f]), -5, 5));

        /// <summary>
        /// How much the speed matters at a shape, in the same measure as <see cref="Try.Slope"/>.
        /// </summary>
        public double SlopeAt(int[] shape) => UsualSlope + slopeFeaturesOf(shape, false).Sum(f => weights[f]) / speedSpread;

        /// <summary>
        /// How much the speeds of the first tries spread (the standard deviation of their logarithm), and their middle: the slope features are measured in that,
        /// so they're as easy to learn as the others whether the speeds spread a lot or a little.
        /// </summary>
        private double speedSpread = 1, speedMiddle;

        /// <summary>
        /// Whether slowing down takes away less than half of what the speed model expects at a shape: it's missed at any speed
        /// (2026-12-18, the user: "some paterns at any speed are still missed because the speed dosent mater").
        /// </summary>
        public bool IsMissedAtAnySpeed(int[] shape) => Gain > 0 && SlopeAt(shape) < UsualSlope / 2;

        /// <summary>
        /// Learns the catalog from first tries. How much to trust each shape over the speed model is chosen by how well it tells the misses on maps it didn't learn from.
        /// </summary>
        public static ShapeCatalog Fit(int ruleset, IReadOnlyList<Try> tries)
        {
            var catalog = new ShapeCatalog(ruleset);
            catalog.learn(tries);
            catalog.learnCauses(tries);

            if (catalog.Misses > 0)
                catalog.ShapesShare = Math.Clamp(tries.Sum(t => Math.Max(0, t.Expected * catalog.Usual * (catalog.TimesAsOften(t.Shape, t.Placed) - 1))) / catalog.Misses, 0, 1);

            return catalog;
        }

        /// <summary>
        /// The share of the player's misses that the shapes of the notes account for beyond the speed model: what parts chosen by their shapes are for.
        /// </summary>
        public double ShapesShare { get; private set; }

        private readonly Dictionary<string, double> causeShares = new Dictionary<string, double>();

        /// <summary>
        /// For each cause, how much more often than its share a miss at each part of a note has it (as a logarithm), over <see cref="mainCount"/> features. Empty while the shapes
        /// don't tell the causes apart better than their shares on maps it didn't learn from.
        /// </summary>
        private readonly Dictionary<string, double[]> causeWeights = new Dictionary<string, double[]>();

        /// <summary>
        /// The share of each cause among the player's misses whose cause was recorded (<see cref="MissCauses"/>). Empty before any was (every play before 2026-12-20).
        /// </summary>
        public IReadOnlyDictionary<string, double> CauseShares => causeShares;

        /// <summary>
        /// How much better the shapes tell the cause of a miss on maps it didn't learn from than the shares alone (in log-likelihood), or 0 when they don't.
        /// </summary>
        public double CauseGain { get; private set; }

        /// <summary>
        /// For each shape the player has missed with a cause recorded (by <see cref="CodeOf"/>), how many times for each cause.
        /// </summary>
        public readonly Dictionary<long, Dictionary<string, int>> CausesPlayed = new Dictionary<long, Dictionary<string, int>>();

        /// <summary>
        /// The share of the misses at a shape that have a cause: its share of all misses, more or less as the shape has it.
        /// Times <see cref="TimesAsOften"/>, it's how many more misses of that cause the player has there than the speed model expects.
        /// </summary>
        public double ShareOf(string cause, int[] shape, bool placed = false)
        {
            if (!causeShares.TryGetValue(cause, out double share))
                return 0;

            if (causeWeights.Count == 0)
                return share;

            var features = mainFeaturesOf(shape, placed);
            double own = 0, all = 0;

            foreach (var (other, otherShare) in causeShares)
            {
                double value = otherShare * Math.Exp(Math.Clamp(features.Sum(f => causeWeights[other][f]), -5, 5));

                all += value;

                if (other == cause)
                    own = value;
            }

            return all > 0 ? own / all : share;
        }

        /// <summary>
        /// The features of each part of each note of a shape on its own. Parts that aren't known are left out.
        /// </summary>
        private List<int> mainFeaturesOf(int[] shape, bool placed)
        {
            var features = new List<int>();
            int count = parts.Count;

            for (int i = 0; i < shape.Length; i++)
            {
                if (!placed || !parts[i % count].ChangedByRandom)
                    features.Add(mainAt[i] + shape[i]);
            }

            return features;
        }

        /// <summary>
        /// Learns the share of each cause among the misses, and how the shape of a note changes it: the same Poisson fit as the misses for each cause, among the misses only,
        /// with the parts of each note on its own, as the misses with a cause are far fewer than the tries. How much to trust the shapes is chosen as for the misses.
        /// </summary>
        private void learnCauses(IReadOnlyList<Try> tries)
        {
            var missed = tries.Where(t => t.Missed && t.Cause != null && MissCauses.ALL.Contains(t.Cause)).ToList();

            foreach (var t in missed)
            {
                long code = CodeOf(Ruleset, t.Shape);

                if (!CausesPlayed.TryGetValue(code, out var counts))
                    CausesPlayed[code] = counts = new Dictionary<string, int>();

                counts[t.Cause!] = counts.GetValueOrDefault(t.Cause!) + 1;
            }

            string[] causes = MissCauses.ALL.Where(c => missed.Any(t => t.Cause == c)).ToArray();

            foreach (string cause in causes)
                causeShares[cause] = missed.Count(t => t.Cause == cause) / (double)missed.Count;

            if (causes.Length < 2)
                return;

            var used = new Dictionary<int, int>();
            int[] compact(IEnumerable<int> features) => features.Select(f => used.TryGetValue(f, out int i) ? i : used[f] = used.Count).ToArray();

            var rows = missed.Select(t => (features: compact(mainFeaturesOf(t.Shape, t.Placed)), cause: Array.IndexOf(causes, t.Cause), t.Map)).ToArray();
            string[] maps = rows.Select(r => r.Map).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToArray();

            if (maps.Length < 2)
                return;

            int folds = Math.Min(4, maps.Length);
            var foldOf = maps.Select((m, i) => (m, i % folds)).ToDictionary(p => p.m, p => p.Item2);
            var trains = Enumerable.Range(0, folds).Select(fold => rows.Where(r => foldOf[r.Map] != fold).ToArray()).ToArray();
            var tests = Enumerable.Range(0, folds).Select(fold => rows.Where(r => foldOf[r.Map] == fold).ToArray()).ToArray();

            // The shares each fold knows of: a cause it never saw still has a little.
            double[][] foldShares = trains.Select(train => causes.Select((_, c) => (train.Count(r => r.cause == c) + 0.5) / (train.Length + 0.5 * causes.Length)).ToArray()).ToArray();

            var learnt = Enumerable.Range(0, folds).Select(_ => new double[causes.Length][]).ToArray();
            double bestGain = 0;
            double? bestRidge = null;

            for (double ridge = 1000; ridge >= 1; ridge /= 3)
            {
                var gains = new Dictionary<string, double>();

                for (int fold = 0; fold < folds; fold++)
                {
                    for (int c = 0; c < causes.Length; c++)
                        learnt[fold][c] = fit(rowsFor(trains[fold], c, foldShares[fold][c]), ridge, used.Count, learnt[fold][c]);

                    foreach (var r in tests[fold])
                        gains[r.Map] = gains.GetValueOrDefault(r.Map) + Math.Log(shareOf(learnt[fold], foldShares[fold], r.features, r.cause)) - Math.Log(foldShares[fold][r.cause]);
                }

                double gain = gains.Values.Sum();
                double mean = gain / gains.Count;
                double spread = Math.Sqrt(gains.Values.Sum(g => (g - mean) * (g - mean)) / Math.Max(1, gains.Count - 1) * gains.Count);

                if (gain <= Math.Max(bestGain, 2 * spread))
                {
                    if (bestRidge != null)
                        break;

                    continue;
                }

                bestGain = gain;
                bestRidge = ridge;
            }

            if (bestRidge is not double chosen)
                return;

            CauseGain = bestGain;

            for (int c = 0; c < causes.Length; c++)
            {
                double[] all = fit(rowsFor(rows, c, causeShares[causes[c]]), chosen, used.Count);
                double[] weightsOf = new double[mainCount];

                foreach (var (feature, index) in used)
                    weightsOf[feature] = all[index];

                causeWeights[causes[c]] = weightsOf;
            }

            static (int[] features, int[] slope, double logSpeed, double offset, bool missed)[] rowsFor((int[] features, int cause, string Map)[] rows, int cause, double share)
                => rows.Select(r => (r.features, Array.Empty<int>(), 0.0, Math.Log(share), r.cause == cause)).ToArray();

            static double shareOf(double[][] w, double[] shares, int[] features, int cause)
            {
                double own = 0, all = 0;

                for (int c = 0; c < shares.Length; c++)
                {
                    double value = shares[c] * Math.Exp(Math.Clamp(features.Sum(f => w[c][f]), -5, 5));

                    all += value;

                    if (c == cause)
                        own = value;
                }

                return own / all;
            }
        }

        /// <summary>
        /// How the catalog is learnt and saved: one saved by another way is learnt again.
        /// </summary>
        /// <remarks>2: with the causes of misses (2026-12-20).</remarks>
        public const int FORMAT = 2;

        /// <summary>
        /// What's learnt, to keep between starts of the game (learning it takes half a minute and more).
        /// </summary>
        /// <param name="from">What it was learnt from (see <see cref="Load"/>).</param>
        public string Save(string from) => JsonConvert.SerializeObject(new Saved
        {
            Format = FORMAT,
            From = from,
            Ruleset = Ruleset,
            Weights = weights,
            Usual = Usual,
            UsualSlope = UsualSlope,
            Gain = Gain,
            Tries = Tries,
            Misses = Misses,
            SpeedSpread = speedSpread,
            SpeedMiddle = speedMiddle,
            ShapesShare = ShapesShare,
            Played = Played.Select(p => new[] { p.Key, p.Value.tries, p.Value.misses, p.Value.expected }).ToArray(),
            CauseShares = causeShares,
            CauseWeights = causeWeights,
            CauseGain = CauseGain,
            CausesPlayed = CausesPlayed.SelectMany(p => p.Value.Select(c => new double[] { p.Key, Array.IndexOf(MissCauses.ALL, c.Key), c.Value })).ToArray(),
        });

        /// <summary>
        /// A catalog as it was saved (<see cref="Save"/>).
        /// </summary>
        /// <param name="saved">What was saved.</param>
        /// <param name="ruleset">The ruleset it has to be for.</param>
        /// <param name="from">What it has to be learnt from, or null for whatever it was.</param>
        /// <returns>The catalog and what it was learnt from, or null if it was saved another way, for another ruleset or from something else.</returns>
        public static (ShapeCatalog catalog, string from)? Load(string saved, int ruleset, string? from)
        {
            var found = JsonConvert.DeserializeObject<Saved>(saved);

            if (found == null || found.Format != FORMAT || found.Ruleset != ruleset || (from != null && found.From != from))
                return null;

            var catalog = new ShapeCatalog(ruleset);

            if (found.Weights.Length != catalog.weights.Length)
                return null;

            found.Weights.CopyTo(catalog.weights, 0);
            catalog.Usual = found.Usual;
            catalog.UsualSlope = found.UsualSlope;
            catalog.Gain = found.Gain;
            catalog.Tries = found.Tries;
            catalog.Misses = found.Misses;
            catalog.speedSpread = found.SpeedSpread;
            catalog.speedMiddle = found.SpeedMiddle;
            catalog.ShapesShare = found.ShapesShare;

            foreach (double[] played in found.Played)
                catalog.Played[(long)played[0]] = (FromCode(ruleset, (long)played[0]), (int)played[1], (int)played[2], played[3]);

            if (found.CauseWeights.Values.Any(w => w.Length != catalog.mainCount))
                return null;

            foreach (var (cause, share) in found.CauseShares)
                catalog.causeShares[cause] = share;

            foreach (var (cause, weights) in found.CauseWeights)
                catalog.causeWeights[cause] = weights;

            catalog.CauseGain = found.CauseGain;

            foreach (double[] played in found.CausesPlayed)
            {
                if (!catalog.CausesPlayed.TryGetValue((long)played[0], out var counts))
                    catalog.CausesPlayed[(long)played[0]] = counts = new Dictionary<string, int>();

                counts[MissCauses.ALL[(int)played[1]]] = (int)played[2];
            }

            return (catalog, found.From);
        }

        private class Saved
        {
            public int Format;
            public string From = string.Empty;
            public int Ruleset;
            public double[] Weights = Array.Empty<double>();
            public double Usual, UsualSlope, Gain, SpeedSpread, SpeedMiddle, ShapesShare;
            public int Tries, Misses;
            public double[][] Played = Array.Empty<double[]>();
            public Dictionary<string, double> CauseShares = new Dictionary<string, double>();
            public Dictionary<string, double[]> CauseWeights = new Dictionary<string, double[]>();
            public double CauseGain;
            public double[][] CausesPlayed = Array.Empty<double[]>();
        }

        private void learn(IReadOnlyList<Try> tries)
        {
            Tries = tries.Count;
            Misses = tries.Count(t => t.Missed);

            foreach (var t in tries)
            {
                long code = CodeOf(Ruleset, t.Shape);
                Played.TryGetValue(code, out var seen);
                Played[code] = (t.Shape, seen.tries + 1, seen.misses + (t.Missed ? 1 : 0), seen.expected + t.Expected);
            }

            double expected = tries.Sum(t => t.Expected);

            if (Misses == 0 || expected <= 0)
                return;

            Usual = Misses / expected;
            UsualSlope = tries.Sum(t => t.Expected * t.Slope) / expected;

            foreach (long code in Played.Keys.ToArray())
                Played[code] = Played[code] with { expected = Played[code].expected * Usual };

            // Only the features some try has: the others stay at 0 anyway, and leaving them out makes learning many times quicker.
            var used = new Dictionary<int, int>();
            int[] compact(IEnumerable<int> features) => features.Select(f => used.TryGetValue(f, out int i) ? i : used[f] = used.Count).ToArray();

            double[] logSpeeds = tries.Select(t => Math.Log(Math.Max(t.Speed, 0.01))).ToArray();
            speedMiddle = logSpeeds.Average();
            speedSpread = Math.Max(Math.Sqrt(logSpeeds.Average(l => (l - speedMiddle) * (l - speedMiddle))), 1e-3);

            var rows = tries.Select((t, i) => (features: compact(featuresOf(t.Shape, t.Placed)), slope: compact(slopeFeaturesOf(t.Shape, t.Placed)),
                                               logSpeed: (logSpeeds[i] - speedMiddle) / speedSpread, offset: Math.Log(Math.Max(t.Expected * Usual, 1e-9)), t.Missed, t.Map)).ToArray();

            // Maps the tries are split by, so each is told by the others.
            string[] maps = rows.Select(r => r.Map).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToArray();

            if (maps.Length < 2)
                return;

            int folds = Math.Min(4, maps.Length);
            var foldOf = maps.Select((m, i) => (m, i % folds)).ToDictionary(p => p.m, p => p.Item2);

            double bestGain = 0;
            double? bestRidge = null;
            var trains = Enumerable.Range(0, folds).Select(fold => rows.Where(r => foldOf[r.Map] != fold).Select(r => (r.features, r.slope, r.logSpeed, r.offset, r.Missed)).ToArray()).ToArray();
            var tests = Enumerable.Range(0, folds).Select(fold => rows.Where(r => foldOf[r.Map] == fold).ToArray()).ToArray();

            // Each fold goes on from what it learnt with the ridge before, so it takes a step or two.
            var learnt = new double[folds][];

            // From trusting the shapes little to a lot, until it stops getting better.
            for (double ridge = 1000; ridge >= 1; ridge /= 3)
            {
                // What it gains on each map it didn't learn from.
                var gains = new Dictionary<string, double>();

                for (int fold = 0; fold < folds; fold++)
                {
                    learnt[fold] = fit(trains[fold], ridge, used.Count, learnt[fold]);

                    foreach (var r in tests[fold])
                    {
                        double rate = Math.Exp(r.offset);
                        gains[r.Map] = gains.GetValueOrDefault(r.Map)
                                       + logLikelihood(rate * Math.Exp(Math.Clamp(valueOf(learnt[fold], r.features, r.slope, r.logSpeed), -5, 5)), r.Missed) - logLikelihood(rate, r.Missed);
                    }
                }

                double gain = gains.Values.Sum();

                // Only if it's more than chance: twice what it could be off by, from how much it differs from map to map.
                double mean = gain / gains.Count;
                double spread = Math.Sqrt(gains.Values.Sum(g => (g - mean) * (g - mean)) / Math.Max(1, gains.Count - 1) * gains.Count);
                Steps.Add((ridge, gain, spread));

                if (gain <= Math.Max(bestGain, 2 * spread))
                {
                    if (bestRidge != null)
                        break;

                    continue;
                }

                bestGain = gain;
                bestRidge = ridge;
            }

            if (bestRidge is not double chosen)
                return;

            Gain = bestGain;
            double[] all = fit(rows.Select(r => (r.features, r.slope, r.logSpeed, r.offset, r.Missed)).ToArray(), chosen, used.Count);

            foreach (var (feature, index) in used)
                weights[feature] = all[index];
        }

        private static double valueOf(double[] w, int[] features, int[] slope, double logSpeed)
        {
            double value = 0;

            foreach (int f in features)
                value += w[f];

            foreach (int f in slope)
                value += w[f] * logSpeed;

            return value;
        }

        private static double logLikelihood(double rate, bool missed)
        {
            double chance = Math.Clamp(1 - Math.Exp(-rate), 1e-9, 1 - 1e-9);
            return missed ? Math.Log(chance) : Math.Log(1 - chance);
        }

        /// <summary>
        /// Misses as a Poisson count: the speed model's rate times e^(the shape's weights, and its slope weights times the log of the speed); every weight pulled towards 0 by the ridge.
        /// </summary>
        private static double[] fit((int[] features, int[] slope, double logSpeed, double offset, bool missed)[] rows, double ridge, int n, double[]? from = null)
        {
            double[] w = from == null ? new double[n] : (double[])from.Clone();

            for (int iteration = 0; iteration < 8; iteration++)
            {
                double[] gradient = new double[n];
                double[,] hessian = new double[n, n];

                for (int i = 0; i < n; i++)
                {
                    gradient[i] = -ridge * w[i];
                    hessian[i, i] = ridge;
                }

                var active = new List<(int feature, double value)>();

                foreach (var row in rows)
                {
                    active.Clear();

                    foreach (int f in row.features)
                        active.Add((f, 1));

                    foreach (int f in row.slope)
                        active.Add((f, row.logSpeed));

                    double mean = Math.Exp(row.offset + Math.Clamp(valueOf(w, row.features, row.slope, row.logSpeed), -5, 5));
                    double residual = (row.missed ? 1 : 0) - mean;

                    foreach (var (a, x) in active)
                    {
                        gradient[a] += residual * x;

                        foreach (var (b, y) in active)
                            hessian[a, b] += mean * x * y;
                    }
                }

                double[] step = solve(hessian, gradient, n);
                double largest = 0;

                for (int i = 0; i < n; i++)
                {
                    w[i] += step[i];
                    largest = Math.Max(largest, Math.Abs(step[i]));
                }

                if (largest < 1e-3)
                    break;
            }

            return w;
        }

        /// <summary>
        /// Solves a symmetric positive definite system (Cholesky).
        /// </summary>
        private static double[] solve(double[,] a, double[] b, int n)
        {
            double[,] l = new double[n, n];

            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j <= i; j++)
                {
                    double sum = a[i, j];

                    for (int k = 0; k < j; k++)
                        sum -= l[i, k] * l[j, k];

                    l[i, j] = i == j ? Math.Sqrt(Math.Max(sum, 1e-12)) : sum / l[j, j];
                }
            }

            double[] y = new double[n];

            for (int i = 0; i < n; i++)
            {
                double sum = b[i];

                for (int k = 0; k < i; k++)
                    sum -= l[i, k] * y[k];

                y[i] = sum / l[i, i];
            }

            double[] x = new double[n];

            for (int i = n - 1; i >= 0; i--)
            {
                double sum = y[i];

                for (int k = i + 1; k < n; k++)
                    sum -= l[k, i] * x[k];

                x[i] = sum / l[i, i];
            }

            return x;
        }

        /// <summary>
        /// The catalog as text: how many shapes there are, how many are in the player's maps and played, and the shapes most missed (by the model, for every combination).
        /// </summary>
        /// <param name="inMaps">How often each shape (by <see cref="CodeOf"/>) is in the maps there are, if they were counted.</param>
        public string Write(IReadOnlyDictionary<long, (int[] shape, int count)>? inMaps = null, int top = 60)
        {
            var text = new StringBuilder();
            text.AppendLine($"Shapes of {STEPS} notes in a row: {Combinations(Ruleset):N0} ({WaysToReach(Ruleset):N0} ways to reach a note: {string.Join(" x ", parts.Select(p => $"{p.Values.Length} {p.Name}"))})");

            if (inMaps != null)
                text.AppendLine($"In the maps there are: {inMaps.Count:N0} of them, {inMaps.Values.Sum(v => (long)v.count):N0} notes");

            text.AppendLine($"Played: {Played.Count:N0} of them, {Tries:N0} first tries, {Misses:N0} missed; the catalog tells misses {Gain:N1} better than the speed model on maps it didn't learn from");

            if (causeShares.Count > 0)
                text.AppendLine($"Misses by cause: {string.Join(", ", causeShares.Select(c => $"{c.Key} {c.Value:P0}"))}; the shapes tell the cause {CauseGain:N1} better than those shares on maps it didn't learn from");
            text.AppendLine();

            var shapes = (inMaps?.Values.Select(v => v.shape) ?? Enumerable.Empty<int[]>()).Concat(Played.Values.Select(p => p.shape))
                                                                                         .GroupBy(s => CodeOf(Ruleset, s)).Select(g => g.First());

            text.AppendLine("times as often missed | played (missed) | in maps | at any speed | shape");

            foreach (int[] shape in shapes.OrderByDescending(s => TimesAsOften(s)).Take(top))
            {
                long code = CodeOf(Ruleset, shape);
                Played.TryGetValue(code, out var played);
                int count = inMaps != null && inMaps.TryGetValue(code, out var found) ? found.count : 0;

                text.AppendLine($"{TimesAsOften(shape),5:N2} | {played.tries,5} ({played.misses}) | {count,6} | {(IsMissedAtAnySpeed(shape) ? "yes" : "no"),3} | {Describe(Ruleset, shape)}");
            }

            return text.ToString();
        }
    }
}
