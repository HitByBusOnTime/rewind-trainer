// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using osu.Game.Beatmaps;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// How likely the player is to miss a part of a map at its first try the next time it comes in a Practice map, learnt from every earlier showing of a part there.
    /// The Practice maps hold the parts it says are likeliest to be missed, and a part passed at the first try the last time comes back once it's as likely to be missed
    /// as those: after as long as this player takes to forget it, never after a fixed number of days (2026-12-20, the user: "it should not have parts that easy at all",
    /// then "the objective its perfect prediction").
    /// </summary>
    /// <remarks>
    /// <para>
    /// A logistic regression on what was known before each showing (see <see cref="FEATURES"/>), with every weight pulled towards 0 by as much as predicts the maps it
    /// didn't learn from best. Only that pull is chosen; the weights all come from the record.
    /// </para>
    /// <para>
    /// It chooses the parts only once it predicts the maps it didn't learn from better than the result of each part's last showing alone, which is how they were chosen
    /// before. Until then they're chosen as before, and what it predicts is only written down with them (<see cref="Beatmaps.PracticePart.Predicted"/>), so how close it
    /// gets to perfect can be measured.
    /// </para>
    /// <para>
    /// Measured on the record of 2026-12-19 (305 showings of parts of 40 maps, 25% passed at the first try), each map left out alone: log loss 0.544 and AUC 0.62, against
    /// 0.559 and 0.52 for the last result alone (in 10 groups of maps 0.539 and 0.63 against 0.556 and 0.55). How long a part is told the most, then whether it was passed in a row before, the share of earlier plays of its notes with a miss,
    /// and being chosen by note shape. The time since a pass pointed towards forgetting, but the record had hardly any gaps of more than a day yet. The number of notes
    /// told less than the length (AUC 0.59 against 0.64 where both were known), so it's the length.
    /// </para>
    /// </remarks>
    public class PartPrediction
    {
        /// <summary>
        /// What is known about a part before it's shown, in the order the weights have.
        /// </summary>
        public static readonly string[] FEATURES =
        {
            "missed at its last showing",
            "passed at its last showing",
            "passes in a row (log)",
            "days since its last showing (log)",
            "days since it was passed (log)",
            "share of earlier plays of its notes with a first-try miss in it (log odds)",
            "seconds long (log)",
            "chosen by the shape of its notes",
        };

        /// <summary>
        /// The first of <see cref="FEATURES"/> are what the parts were chosen by before: whether they were missed or passed at their last showing.
        /// </summary>
        private const int last_result_only = 2;

        /// <summary>
        /// The pulls towards 0 tried, from much to little.
        /// </summary>
        private static readonly double[] ridges = Enumerable.Range(0, 9).Select(i => 1000 / Math.Pow(3, i)).ToArray();

        /// <summary>
        /// Into how many groups of maps the showings are split at most, each predicted by what was learnt from the others. More only takes longer.
        /// </summary>
        private const int most_folds = 10;

        /// <summary>
        /// How many showings it was learnt from, of how many maps, and how many of them were missed at the first try.
        /// </summary>
        public int Showings { get; private set; }

        public int Maps { get; private set; }

        public int Missed { get; private set; }

        /// <summary>
        /// How much better it predicted the showings of maps it didn't learn from than the result of their last showing alone, in nats (log-likelihood), and what that could be
        /// off by from how much it differs from map to map.
        /// </summary>
        public double Gain { get; private set; }

        public double GainSpread { get; private set; }

        /// <summary>
        /// The log loss and the AUC on maps it didn't learn from, and the same for the last result alone.
        /// </summary>
        public double LogLoss { get; private set; } = double.NaN;

        public double Auc { get; private set; } = double.NaN;

        public double LastResultLogLoss { get; private set; } = double.NaN;

        public double LastResultAuc { get; private set; } = double.NaN;

        /// <summary>
        /// The pull towards 0 that predicted the maps left out best.
        /// </summary>
        public double Ridge { get; private set; }

        /// <summary>
        /// Whether it predicts anything: not before there are showings of two maps, some missed and some passed.
        /// </summary>
        public bool CanPredict => weights != null;

        /// <summary>
        /// Whether it chooses the parts: only once it predicts maps it didn't learn from better than the last result alone (see the remarks above).
        /// </summary>
        public bool Chooses => weights != null && Gain > 0;

        /// <summary>
        /// The weights for a standard deviation of each of <see cref="FEATURES"/> and of each ruleset, after the bias, to look into.
        /// </summary>
        public IReadOnlyList<(string name, double weight)> Weights
            => weights == null ? Array.Empty<(string, double)>() : new[] { "bias" }.Concat(FEATURES).Concat(rulesets).Zip(weights).ToList();

        /// <summary>
        /// What was found, for the log.
        /// </summary>
        public string Says { get; private set; } = "nothing shown in a Practice map yet";

        private History history = new History();
        private string[] rulesets = Array.Empty<string>();
        private double[]? weights;
        private double[] middle = Array.Empty<double>();
        private double[] spread = Array.Empty<double>();

        private PartPrediction()
        {
        }

        /// <summary>
        /// The chance a part is missed at its first try the next time, or null while it can't tell (<see cref="CanPredict"/>).
        /// </summary>
        /// <param name="ruleset">The short name of the ruleset it's played in.</param>
        /// <param name="spot">The part.</param>
        /// <param name="now">When it's predicted for.</param>
        public double? ChanceOf(string ruleset, PracticeSpots.Spot spot, DateTime now)
        {
            if (weights == null)
                return null;

            return chanceOf(vectorOf(history.FeaturesOf(ruleset, spot.Map, spot.Start, spot.End, spot.Chosen != null, now), ruleset), weights, middle, spread);
        }

        /// <summary>
        /// The one learnt last, if any was: from the record as it was when the Practice map played now was made.
        /// </summary>
        public static PartPrediction? Latest
        {
            get
            {
                lock (fitted_lock)
                    return fitted?.prediction;
            }
        }

        /// <summary>
        /// The chances of a play's own parts in the middle of it, as the record says once it's stopped now.
        /// </summary>
        public Chances After(PracticeMapUpdate.Played play, DateTime now)
        {
            var after = (PartPrediction)MemberwiseClone();
            after.history = history.With(play);
            return after.In(play.Ruleset, now);
        }

        /// <summary>
        /// Whether two parts are mostly the same notes of the same map.
        /// </summary>
        public static bool IsMostlySame(PracticePart a, PracticePart b) => IsMostlySame(a, b.Map, b.Start, b.End);

        public static bool IsMostlySame(PracticePart part, string map, double start, double end) => mapOf(part.Map) == mapOf(map) && mostly(part.Start, part.End, start, end);

        /// <summary>
        /// The chances in one ruleset, now.
        /// </summary>
        public Chances In(string ruleset, DateTime? now = null) => new Chances(this, ruleset, now ?? DateTime.UtcNow);

        /// <summary>
        /// The chances of parts in one ruleset at one time.
        /// </summary>
        public class Chances
        {
            public readonly PartPrediction Prediction;
            public readonly string Ruleset;
            public readonly DateTime Now;

            public Chances(PartPrediction prediction, string ruleset, DateTime now)
            {
                Prediction = prediction;
                Ruleset = ruleset;
                Now = now;
            }

            /// <inheritdoc cref="PartPrediction.Chooses"/>
            public bool Chooses => Prediction.Chooses;

            public double? Of(PracticeSpots.Spot spot) => Prediction.ChanceOf(Ruleset, spot, Now);

            public double? Of(PracticePart part) => Of(new PracticeSpots.Spot(part.Map, part.Start, part.End, default, 0, 0, part.Chosen));

            /// <summary>
            /// The part with its chance (<see cref="PracticeSpots.Spot.Predicted"/>), so it's written down with it whether or not it chose by that.
            /// </summary>
            public PracticeSpots.Spot With(PracticeSpots.Spot spot) => Prediction.CanPredict ? spot with { Predicted = Of(spot) } : spot;

            public string Says => Prediction.Says;
        }

        private static readonly object fitted_lock = new object();
        private static (string from, PartPrediction prediction)? fitted;

        /// <summary>
        /// The prediction learnt from this record: learnt once for each record, for every ruleset (they're learnt together, as each has too few showings alone).
        /// </summary>
        public static PartPrediction For(IReadOnlyList<string> lines)
        {
            var used = lines.Where(isUsed).ToList();
            string from = keyOf(used);

            lock (fitted_lock)
            {
                if (fitted is var (known, prediction) && known == from)
                    return prediction;
            }

            var learnt = Fit(used);

            lock (fitted_lock)
                fitted = (from, learnt);

            return learnt;
        }

        private static bool isUsed(string line) => line.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal) || line.StartsWith("{\"t\":\"rewind\"", StringComparison.Ordinal)
                                                                                                         || line.StartsWith("{\"t\":\"slip\"", StringComparison.Ordinal)
                                                                                                         || line.StartsWith("{\"t\":\"end\"", StringComparison.Ordinal);

        private static string keyOf(IReadOnlyList<string> lines)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            foreach (string line in lines)
                hash.AppendData(Encoding.UTF8.GetBytes(line + "\n"));

            return $"{lines.Count} {Convert.ToHexString(hash.GetHashAndReset())}";
        }

        /// <summary>
        /// Learns it from what was recorded.
        /// </summary>
        /// <param name="lines">What was recorded, in order.</param>
        /// <param name="folds">Into how many groups of maps the showings are split to tell how well it predicts maps it didn't learn from; at most <see cref="most_folds"/> if not given.</param>
        public static PartPrediction Fit(IEnumerable<string> lines, int? folds = null)
        {
            var prediction = new PartPrediction();
            var rows = new List<Row>();

            foreach (var play in playsOf(lines))
            {
                if (play.Practice)
                    rows.AddRange(prediction.history.ShowingsOf(play));

                prediction.history.Add(play);
            }

            prediction.learn(rows, folds);
            return prediction;
        }

        /// <param name="Map">The map the part is of.</param>
        /// <param name="Ruleset">The ruleset it was played in.</param>
        /// <param name="Features">What was known before it was shown (<see cref="FEATURES"/>).</param>
        /// <param name="Missed">Whether it was missed at its first try.</param>
        private record Row(string Map, string Ruleset, double[] Features, bool Missed);

        private double[] vectorOf(double[] features, string ruleset) => features.Concat(rulesets.Select(r => r == ruleset ? 1.0 : 0)).ToArray();

        private void learn(IReadOnlyList<Row> rows, int? foldsWanted)
        {
            Showings = rows.Count;
            Missed = rows.Count(r => r.Missed);

            string[] maps = rows.Select(r => r.Map).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToArray();
            Maps = maps.Length;

            if (maps.Length < 2 || Missed == 0 || Missed == rows.Count)
            {
                Says = $"too little to learn from: {Showings} showings of {Maps} maps in Practice maps, {Missed} missed at the first try";
                return;
            }

            rulesets = rows.Select(r => r.Ruleset).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToArray();

            var x = rows.Select(r => vectorOf(r.Features, r.Ruleset)).ToArray();
            bool[] y = rows.Select(r => r.Missed).ToArray();

            int folds = Math.Clamp(foldsWanted ?? most_folds, 2, maps.Length);
            var foldOfMap = maps.Select((m, i) => (m, i % folds)).ToDictionary(p => p.m, p => p.Item2);
            int[] foldOf = rows.Select(r => foldOfMap[r.Map]).ToArray();

            int[] all = Enumerable.Range(0, x[0].Length).ToArray();
            int[] lastResult = Enumerable.Range(0, last_result_only).ToArray();

            var (ridge, heldOut) = bestRidge(x, y, foldOf, folds, all);
            var (_, plainHeldOut) = bestRidge(x, y, foldOf, folds, lastResult);

            var gains = new Dictionary<string, double>();

            for (int i = 0; i < rows.Count; i++)
                gains[rows[i].Map] = gains.GetValueOrDefault(rows[i].Map) + logLikelihood(heldOut[i], y[i]) - logLikelihood(plainHeldOut[i], y[i]);

            Gain = gains.Values.Sum();
            double mean = Gain / gains.Count;
            GainSpread = Math.Sqrt(gains.Values.Sum(g => (g - mean) * (g - mean)) / Math.Max(1, gains.Count - 1) * gains.Count);

            LogLoss = -Enumerable.Range(0, rows.Count).Average(i => logLikelihood(heldOut[i], y[i]));
            LastResultLogLoss = -Enumerable.Range(0, rows.Count).Average(i => logLikelihood(plainHeldOut[i], y[i]));
            Auc = auc(heldOut, y);
            LastResultAuc = auc(plainHeldOut, y);
            Ridge = ridge;

            (middle, spread) = scaleOf(x, Enumerable.Range(0, rows.Count).ToArray(), all);
            weights = fit(x, y, Enumerable.Range(0, rows.Count).ToArray(), all, middle, spread, ridge, null);

            Says = $"{Showings} showings of {Maps} maps in Practice maps, {Missed} missed at the first try; on maps it didn't learn from it predicts them with a log loss of "
                   + $"{LogLoss.ToString("0.000", CultureInfo.InvariantCulture)} (AUC {Auc.ToString("0.00", CultureInfo.InvariantCulture)}), "
                   + $"the last result alone {LastResultLogLoss.ToString("0.000", CultureInfo.InvariantCulture)} (AUC {LastResultAuc.ToString("0.00", CultureInfo.InvariantCulture)}): "
                   + (Chooses ? "it chooses the parts" : "not better yet, so the parts are chosen as before");
        }

        /// <summary>
        /// The pull towards 0 that predicts the maps left out best, with what it predicted for each showing from the other maps.
        /// </summary>
        private static (double ridge, double[] heldOut) bestRidge(double[][] x, bool[] y, int[] foldOf, int folds, int[] used)
        {
            double best = double.NegativeInfinity;
            double bestRidge = ridges[0];
            double[] bestHeldOut = new double[x.Length];

            // Each group goes on from what it learnt with the pull before, so it takes a step or two.
            var learnt = new double[folds][];

            foreach (double ridge in ridges)
            {
                double[] heldOut = new double[x.Length];

                for (int fold = 0; fold < folds; fold++)
                {
                    int[] training = Enumerable.Range(0, x.Length).Where(i => foldOf[i] != fold).ToArray();
                    int[] test = Enumerable.Range(0, x.Length).Where(i => foldOf[i] == fold).ToArray();

                    if (test.Length == 0 || training.Length == 0)
                        continue;

                    var (middle, spread) = scaleOf(x, training, used);
                    learnt[fold] = fit(x, y, training, used, middle, spread, ridge, learnt[fold]);

                    foreach (int i in test)
                        heldOut[i] = chanceOf(used.Select(f => x[i][f]).ToArray(), learnt[fold], middle, spread);
                }

                double likelihood = Enumerable.Range(0, x.Length).Sum(i => logLikelihood(heldOut[i], y[i]));

                if (likelihood > best)
                {
                    best = likelihood;
                    bestRidge = ridge;
                    bestHeldOut = heldOut;
                }
            }

            return (bestRidge, bestHeldOut);
        }

        /// <summary>
        /// The middle and the spread of each feature, so each weight is for as much as that feature usually differs, and all are pulled towards 0 alike.
        /// </summary>
        private static (double[] middle, double[] spread) scaleOf(double[][] x, int[] rows, int[] used)
        {
            double[] middle = used.Select(f => rows.Average(i => x[i][f])).ToArray();
            double[] spread = used.Select((f, j) => Math.Sqrt(rows.Average(i => (x[i][f] - middle[j]) * (x[i][f] - middle[j])))).Select(s => s > 1e-9 ? s : 1).ToArray();

            return (middle, spread);
        }

        private static double chanceOf(double[] features, double[] w, double[] middle, double[] spread)
        {
            double z = w[0];

            for (int j = 0; j < features.Length; j++)
                z += w[j + 1] * (features[j] - middle[j]) / spread[j];

            return 1 / (1 + Math.Exp(-Math.Clamp(z, -30, 30)));
        }

        /// <summary>
        /// Logistic regression by Newton's method, every weight but the bias pulled towards 0 by the ridge.
        /// </summary>
        private static double[] fit(double[][] x, bool[] y, int[] rows, int[] used, double[] middle, double[] spread, double ridge, double[]? from)
        {
            int n = used.Length + 1;
            double[] w = from == null ? new double[n] : (double[])from.Clone();
            double[] row = new double[n];

            for (int iteration = 0; iteration < 50; iteration++)
            {
                double[] gradient = new double[n];
                double[,] hessian = new double[n, n];

                foreach (int i in rows)
                {
                    row[0] = 1;

                    for (int j = 0; j < used.Length; j++)
                        row[j + 1] = (x[i][used[j]] - middle[j]) / spread[j];

                    double z = 0;

                    for (int j = 0; j < n; j++)
                        z += w[j] * row[j];

                    double p = 1 / (1 + Math.Exp(-Math.Clamp(z, -30, 30)));
                    double residual = p - (y[i] ? 1 : 0);
                    double v = p * (1 - p);

                    for (int j = 0; j < n; j++)
                    {
                        gradient[j] += residual * row[j];

                        for (int k = j; k < n; k++)
                            hessian[j, k] += v * row[j] * row[k];
                    }
                }

                for (int j = 0; j < n; j++)
                {
                    for (int k = 0; k < j; k++)
                        hessian[j, k] = hessian[k, j];
                }

                for (int j = 1; j < n; j++)
                {
                    gradient[j] += ridge * w[j];
                    hessian[j, j] += ridge;
                }

                hessian[0, 0] += 1e-6;

                double[] step = solve(hessian, gradient);
                double largest = 0;

                for (int j = 0; j < n; j++)
                {
                    w[j] -= step[j];
                    largest = Math.Max(largest, Math.Abs(step[j]));
                }

                if (largest < 1e-9)
                    break;
            }

            return w;
        }

        private static double[] solve(double[,] a, double[] b)
        {
            int n = b.Length;
            double[,] m = (double[,])a.Clone();
            double[] r = (double[])b.Clone();

            for (int c = 0; c < n; c++)
            {
                int pivot = c;

                for (int i = c + 1; i < n; i++)
                {
                    if (Math.Abs(m[i, c]) > Math.Abs(m[pivot, c]))
                        pivot = i;
                }

                if (pivot != c)
                {
                    for (int k = 0; k < n; k++)
                        (m[c, k], m[pivot, k]) = (m[pivot, k], m[c, k]);

                    (r[c], r[pivot]) = (r[pivot], r[c]);
                }

                if (Math.Abs(m[c, c]) < 1e-300)
                    continue;

                for (int i = 0; i < n; i++)
                {
                    if (i == c)
                        continue;

                    double f = m[i, c] / m[c, c];

                    if (f == 0)
                        continue;

                    for (int k = c; k < n; k++)
                        m[i, k] -= f * m[c, k];

                    r[i] -= f * r[c];
                }
            }

            return Enumerable.Range(0, n).Select(i => Math.Abs(m[i, i]) < 1e-300 ? 0 : r[i] / m[i, i]).ToArray();
        }

        private static double logLikelihood(double chance, bool missed)
        {
            double p = Math.Clamp(chance, 1e-9, 1 - 1e-9);
            return missed ? Math.Log(p) : Math.Log(1 - p);
        }

        /// <summary>
        /// How often a showing that was missed is predicted likelier to be missed than one that was passed (ties count half).
        /// </summary>
        private static double auc(double[] chances, bool[] missed)
        {
            var order = Enumerable.Range(0, chances.Length).OrderBy(i => chances[i]).ToArray();
            double ranks = 0;
            int positives = 0;

            // The rank of each, ties sharing the middle one.
            for (int start = 0; start < order.Length;)
            {
                int end = start;

                while (end + 1 < order.Length && chances[order[end + 1]] == chances[order[start]])
                    end++;

                double rank = (start + end) / 2d + 1;

                for (int i = start; i <= end; i++)
                {
                    if (missed[order[i]])
                    {
                        ranks += rank;
                        positives++;
                    }
                }

                start = end + 1;
            }

            int negatives = chances.Length - positives;
            return positives == 0 || negatives == 0 ? double.NaN : (ranks - positives * (positives + 1) / 2d) / ((double)positives * negatives);
        }

        /// <summary>
        /// A play as far as it matters here.
        /// </summary>
        private class Play
        {
            public string Id = string.Empty;
            public string Ruleset = string.Empty;
            public string Map = string.Empty;
            public DateTime At;

            /// <summary>
            /// What it's made of, if it's made of parts: the Practice map, or a map played in every mode (one part for each mode).
            /// </summary>
            public readonly List<(string map, double start, double end, double at, bool chosen)> Parts = new List<(string, double, double, double, bool)>();

            /// <summary>
            /// When the parts played with the mod Hidden start. They're missed more for that, so they don't say how hard others are.
            /// </summary>
            public readonly HashSet<double> Hidden = new HashSet<double>();

            /// <summary>
            /// Whether it's the Practice map: made of parts of other maps.
            /// </summary>
            public bool Practice;

            /// <summary>
            /// Where notes were missed at the first try in this play.
            /// </summary>
            public readonly List<double> Misses = new List<double>();

            /// <summary>
            /// How far it got.
            /// </summary>
            public double? Reached;

            public double Furthest => Reached ?? Misses.DefaultIfEmpty(double.NegativeInfinity).Max();
        }

        private static IEnumerable<Play> playsOf(IEnumerable<string> lines)
        {
            var byId = new Dictionary<string, Play>();
            var plays = new List<Play>();

            foreach (string line in lines)
            {
                if (line.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal))
                {
                    if (PracticeHistory.Parse(line) is not JObject start || (string?)start["id"] is not string id || (string?)start["ruleset"] is not string ruleset
                        || (string?)start["map"] is not string map)
                        continue;

                    var play = new Play { Id = id, Ruleset = ruleset, Map = map, At = ((DateTime?)start["at"])?.ToUniversalTime() ?? default };

                    if (start["parts"] is JArray parts)
                    {
                        foreach (var part in parts.OfType<JObject>())
                        {
                            if ((string?)part["map"] is string from && (double?)part["start"] is double first && (double?)part["end"] is double last && (double?)part["at"] is double at)
                            {
                                play.Parts.Add((from, first, last, at, (string?)part["shape"] != null || (string?)part["pattern"] != null));

                                if ((bool?)part["hidden"] == true)
                                    play.Hidden.Add(at);
                            }
                        }
                    }

                    // A map played in every mode is made of parts of itself.
                    play.Practice = play.Parts.Count > 0 && !play.Parts.Any(p => map == p.map || map.StartsWith(p.map + "-", StringComparison.Ordinal));

                    byId[id] = play;
                    plays.Add(play);
                    continue;
                }

                if (!byId.TryGetValue(PracticeHistory.IdOf(line), out var known) || PracticeHistory.Parse(line) is not JObject e)
                    continue;

                switch ((string?)e["t"])
                {
                    // Every rewind and slip says whether it was the note's first try in that play.
                    case "rewind" or "slip" when (double?)e["missed"] is double missed && (bool?)e["onlyFirstNote"] != true
                                                                                       && ((bool?)e["first"] ?? (bool?)e["repeating"] != true):
                        known.Misses.Add(missed);
                        break;

                    case "end" when (double?)e["reached"] is double reached:
                        known.Reached = reached;
                        break;
                }
            }

            return plays.OrderBy(p => p.At);
        }

        /// <summary>
        /// The map a part is of: the share of a map played in every mode ("&lt;map&gt;-&lt;mode&gt;") is that map.
        /// </summary>
        private static string mapOf(string map)
        {
            int dash = map.IndexOf('-');
            return dash < 0 ? map : map[..dash];
        }

        /// <summary>
        /// Whether two parts are mostly the same notes: a spot that grew is still the same.
        /// </summary>
        private static bool mostly(double start, double end, double otherStart, double otherEnd) => Math.Min(end, otherEnd) - Math.Max(start, otherStart) >= Math.Min(end - start, otherEnd - otherStart) / 2;

        /// <summary>
        /// Everything the plays so far tell about parts of maps.
        /// </summary>
        private class History
        {
            /// <summary>
            /// What it tells about the parts of a play that's still going on, with that play so far in it.
            /// </summary>
            public History With(PracticeMapUpdate.Played played)
            {
                var play = new Play { Id = "now", Ruleset = played.Ruleset, At = played.Since, Practice = true, Reached = played.Reached };
                play.Parts.AddRange(played.Parts.Select(p => (p.Map, p.Start, p.End, p.At, p.Chosen != null)));
                play.Misses.AddRange(played.Missed);

                var result = new History();

                foreach (var key in play.Parts.Select(p => (play.Ruleset, mapOf(p.map))).Distinct())
                {
                    if (showings.TryGetValue(key, out var shown))
                        result.showings[key] = shown.ToList();

                    if (stretches.TryGetValue(key, out var went))
                        result.stretches[key] = went.ToList();
                }

                result.Add(play);
                return result;
            }

            /// <summary>
            /// The showings of parts in Practice maps, one for each part in each play.
            /// </summary>
            private readonly Dictionary<(string ruleset, string map), List<(DateTime at, string play, double start, double end, bool missed)>> showings =
                new Dictionary<(string, string), List<(DateTime, string, double, double, bool)>>();

            /// <summary>
            /// What each play went through of a map, with where it missed notes at the first try there.
            /// </summary>
            private readonly Dictionary<(string ruleset, string map), List<(DateTime at, string play, double from, double to, double[] misses)>> stretches =
                new Dictionary<(string, string), List<(DateTime, string, double, double, double[])>>();

            /// <summary>
            /// What a Practice play showed: each part the first time it came in it, if it got to its end or was missed, with what was known before.
            /// </summary>
            public IEnumerable<Row> ShowingsOf(Play play)
            {
                var seen = new HashSet<(string, double, double)>();

                foreach (var part in play.Parts)
                {
                    double shift = part.at - part.start;
                    bool missed = play.Misses.Any(m => m >= part.at - 1 && m <= part.end + shift + 1);

                    if ((!missed && play.Furthest < part.end + shift - 1) || play.Hidden.Contains(part.at))
                        continue;

                    string map = mapOf(part.map);

                    // A copy later in the same play was just played.
                    if (!seen.Add((map, part.start, part.end)))
                        continue;

                    yield return new Row(map, play.Ruleset, FeaturesOf(play.Ruleset, map, part.start, part.end, part.chosen, play.At), missed);
                }
            }

            public void Add(Play play)
            {
                var seen = new HashSet<(string, double, double)>();
                var parts = play.Parts.Count > 0 ? play.Parts : new List<(string map, double start, double end, double at, bool chosen)> { (play.Map, double.NegativeInfinity, double.PositiveInfinity, double.NegativeInfinity, false) };

                foreach (var part in parts)
                {
                    double shift = double.IsFinite(part.at) ? part.at - part.start : 0;
                    double from = part.at, to = part.end + shift;
                    double[] misses = play.Misses.Where(m => m >= from - 1 && m <= to + 1).Select(m => m - shift).ToArray();
                    string map = mapOf(part.map);
                    var key = (play.Ruleset, map);

                    if (Math.Min(to, play.Furthest) >= from || misses.Length > 0)
                    {
                        if (!stretches.TryGetValue(key, out var went))
                            stretches[key] = went = new List<(DateTime, string, double, double, double[])>();

                        went.Add((play.At, play.Id, part.start, Math.Min(to, play.Furthest) - shift, misses));
                    }

                    if (!play.Practice || (misses.Length == 0 && play.Furthest < to - 1) || !seen.Add((map, part.start, part.end)))
                        continue;

                    if (!showings.TryGetValue(key, out var shown))
                        showings[key] = shown = new List<(DateTime, string, double, double, bool)>();

                    shown.Add((play.At, play.Id, part.start, part.end, misses.Length > 0));
                }
            }

            /// <summary>
            /// What's known about a part at a time (<see cref="FEATURES"/>).
            /// </summary>
            public double[] FeaturesOf(string ruleset, string map, double start, double end, bool chosen, DateTime now)
            {
                map = mapOf(map);

                // Its showings, one for each play: the first part there that's mostly the same notes.
                var shown = new List<(DateTime at, bool missed)>();
                var plays = new HashSet<string>();

                foreach (var s in showings.GetValueOrDefault((ruleset, map)) ?? new List<(DateTime, string, double, double, bool)>())
                {
                    if (s.at <= now && mostly(start, end, s.start, s.end) && plays.Add(s.play))
                        shown.Add((s.at, s.missed));
                }

                bool? lastMissed = shown.Count == 0 ? null : shown[^1].missed;
                int passedInARow = 0;

                for (int i = shown.Count - 1; i >= 0 && !shown[i].missed; i--)
                    passedInARow++;

                double days = shown.Count == 0 ? 0 : Math.Log(1 + Math.Max(0, (now - shown[^1].at).TotalDays));

                // Every earlier play that went through most of it, or missed in it: the Practice maps, and the map itself.
                var missedIn = new Dictionary<string, bool>();

                foreach (var s in stretches.GetValueOrDefault((ruleset, map)) ?? new List<(DateTime, string, double, double, double[])>())
                {
                    if (s.at > now)
                        continue;

                    double from = Math.Max(s.from, start), to = Math.Min(s.to, end);
                    bool missed = s.misses.Any(m => m >= from - 1 && m <= to + 1);

                    if (to - from >= (end - start) / 2 || (to >= from && missed))
                        missedIn[s.play] = missedIn.GetValueOrDefault(s.play) || missed;
                }

                // Smoothed, so a single play doesn't say it's always or never missed.
                double share = (missedIn.Values.Count(m => m) + 1d) / (missedIn.Count + 2);

                return new[]
                {
                    lastMissed == true ? 1 : 0,
                    lastMissed == false ? 1 : 0,
                    Math.Log(1 + passedInARow),
                    days,
                    lastMissed == false ? days : 0,
                    Math.Log(share / (1 - share)),
                    Math.Log(1 + Math.Max(0, end - start) / 1000),
                    chosen ? 1 : 0,
                };
            }
        }
    }
}
