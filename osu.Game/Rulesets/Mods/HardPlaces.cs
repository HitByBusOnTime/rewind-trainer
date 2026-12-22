// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Works out which places of a map are harder for the player than the map itself shows (see <see cref="PartDifficulty"/>), from where they missed in their earlier plays, so the map can be slowed down
    /// just before them instead of running into them at full speed every time. Only ever slower: on the plays it was made from, also speeding up what's never missed predicted misses worse.
    /// </summary>
    /// <remarks>
    /// For every note, keeps how likely each possible hardness is: the share of the map's speed at which the player misses there as often as they do in the rest of the map.
    /// Most notes are assumed to be nothing special, so a single miss changes little, and places that are hit again and again get back to the map's speed by themselves.
    /// It needs no special case for maps that are different each time, like with Random: misses don't keep coming back to the same places then.
    /// </remarks>
    public class HardPlaces
    {
        /// <summary>
        /// How many of the latest plays to look at for each note. Some may only have got to a part of the map.
        /// </summary>
        public const int PLAYS = 8;

        private const double lowest = -0.7;
        private const double highest = 0.3;
        private const double grid = 0.02;

        /// <summary>
        /// How many of the notes are expected to be at a hard place, how much slower those have to be (as a logarithm), and how much that differs.
        /// </summary>
        private const double hard_share = 0.2;

        private const double hard_by = -0.2;
        private const double hard_spread = 0.1;

        /// <summary>
        /// How much the hardness of all the other notes differs.
        /// </summary>
        private const double usual_spread = 0.03;

        /// <summary>
        /// How far around a note a miss says something about it, in milliseconds of the song. A place can be a few notes, or a whole passage with the miss somewhere else each time.
        /// </summary>
        private static readonly double[] reaches = { 400, 1200 };

        /// <summary>
        /// How much a note of a spot being repeated counts, next to one tried for the first time in a play. The tries at a spot are much alike.
        /// </summary>
        private const double repeated_worth = 0.5;

        /// <summary>
        /// Slowing down by less than this isn't worth it.
        /// </summary>
        private const double nothing_special = 0.97;

        /// <summary>
        /// Below this, a place is clearly a hard one.
        /// </summary>
        private const double clearly_hard = 0.95;

        /// <summary>
        /// How much of what a place needs it's slowed down by. All of it made the place as easy as the rest of the map: smoother to play, but it was practised less,
        /// and made-up players got better at it more slowly than without slowing down at all. Halfway, with the place repeated soon when it's missed, they got better faster.
        /// </summary>
        private const double slowed_by = 0.5;

        private static readonly double[] shares = Enumerable.Range(0, (int)Math.Round((highest - lowest) / grid) + 1).Select(i => lowest + i * grid).ToArray();

        private readonly double[] starts;
        private readonly PartDifficulty? parts;
        private readonly int notesBetweenMisses;
        private readonly double[] hardness;
        private readonly double[] speeds;

        /// <param name="starts">When the notes of the map start, in order, with those hit together as one.</param>
        /// <param name="weights">How much each of them says about the player's speed.</param>
        /// <param name="plays">The earlier plays, or none.</param>
        /// <param name="parts">How hard the notes are by the map itself, which doesn't make them a hard place.</param>
        /// <param name="notesBetweenMisses">How many notes there are between misses at the <see cref="EarlierPlay.PlayerSpeed"/>.</param>
        /// <param name="atAnySpeed">Whether the note at a time has a shape the player misses at any speed (<see cref="ShapeCatalog.IsMissedAtAnySpeed"/>). Misses there don't make a hard place.</param>
        /// <param name="byMap">How hard each note is by the map's own shape, as a share of the map's speed (1 = nothing special). It slows the map
        /// the same way, but doesn't make a place: that's for what the player was seen to miss.</param>
        /// <param name="mostChange">The most the speed changes by before each note, on the way to a hard place and after it. As much as it takes if there's none.</param>
        public HardPlaces(double[] starts, double[] weights, IEnumerable<EarlierPlay>? plays = null, PartDifficulty? parts = null, int notesBetweenMisses = 30, Func<double, bool>? atAnySpeed = null,
                          Func<double, double>? byMap = null, Func<int, double>? mostChange = null)
        {
            this.atAnySpeed = atAnySpeed;
            this.starts = starts;
            this.parts = parts;
            this.notesBetweenMisses = notesBetweenMisses;
            hardness = Enumerable.Repeat(1d, starts.Length).ToArray();

            double[]?[] evidence = new double[]?[starts.Length];
            bool any = false;

            int[] laterPlays = new int[starts.Length];

            foreach (var play in (plays ?? Enumerable.Empty<EarlierPlay>()).Reverse())
                any |= add(play, weights, evidence, laterPlays);

            if (any)
            {
                double[] prior = shares.Select(s => Math.Log((1 - hard_share) * bell(s, usual_spread) / usual_spread + hard_share * bell(s - hard_by, hard_spread) / hard_spread)).ToArray();

                for (int i = 0; i < starts.Length; i++)
                {
                    double share = Math.Exp(reaches.Min(reach => shareAt(i, reach, prior, evidence)));
                    hardness[i] = share < nothing_special ? share : 1;
                }
            }

            this.byMap = starts.Select(s => byMap?.Invoke(s) ?? 1).ToArray();

            // Already slower when the place starts, without a jump.
            speeds = hardness.Select((h, i) => Math.Pow(h * this.byMap[i], slowed_by)).ToArray();

            for (int i = starts.Length - 2; i >= 0; i--)
                speeds[i] = Math.Min(speeds[i], speeds[i + 1] * (1 + (mostChange?.Invoke(i + 1) ?? double.PositiveInfinity)));

            for (int i = 1; i < starts.Length; i++)
                speeds[i] = Math.Min(speeds[i], speeds[i - 1] * (1 + (mostChange?.Invoke(i) ?? double.PositiveInfinity)));
        }

        /// <summary>
        /// The share of the map's speed there at which a note is as hard as the rest of the map is at its own.
        /// </summary>
        public double HardnessOf(int note) => note < 0 || note >= hardness.Length ? 1 : hardness[note] * byMap[note];

        private readonly double[] byMap;

        /// <summary>
        /// The share of the map's speed to play a note at: closer to what it needs, or on the way to or from one that needs less.
        /// </summary>
        public double SpeedAt(int note) => speeds.Length == 0 ? 1 : speeds[Math.Clamp(note, 0, speeds.Length - 1)];

        /// <summary>
        /// Whether a time is at one of the <see cref="Places"/>.
        /// </summary>
        public bool Includes(double time) => Places.Any(p => time >= p.start - 1 && time <= p.end + 1);

        /// <summary>
        /// The places which are clearly harder than the rest, and the lowest share of the map's speed each is played at.
        /// </summary>
        public IEnumerable<(double start, double end, double share)> Places
        {
            get
            {
                for (int i = 0; i < starts.Length; i++)
                {
                    if (hardness[i] >= clearly_hard)
                        continue;

                    int first = i;

                    while (i + 1 < starts.Length && hardness[i + 1] < clearly_hard)
                        i++;

                    yield return (starts[first], starts[i], speeds[first..(i + 1)].Min());
                }
            }
        }

        private double shareAt(int note, double reach, double[] prior, double[]?[] evidence)
        {
            double[] likelihood = prior.ToArray();

            for (int i = note; i >= 0 && starts[note] - starts[i] <= reach * 2.5; i--)
                addFrom(i);

            for (int i = note + 1; i < starts.Length && starts[i] - starts[note] <= reach * 2.5; i++)
                addFrom(i);

            double most = likelihood.Max();
            double sum = 0;
            double all = 0;

            for (int s = 0; s < shares.Length; s++)
            {
                double l = Math.Exp(likelihood[s] - most);
                all += l;
                sum += l * shares[s];
            }

            return sum / all;

            void addFrom(int i)
            {
                if (evidence[i] is not double[] here)
                    return;

                double worth = bell(starts[i] - starts[note], reach);

                for (int s = 0; s < likelihood.Length; s++)
                    likelihood[s] += worth * here[s];
            }
        }

        /// <summary>
        /// Adds what one play says about each note: how it went the first time, and all the tries at spots that were repeated.
        /// </summary>
        /// <returns>Whether it says anything.</returns>
        private readonly Func<double, bool>? atAnySpeed;

        private bool add(EarlierPlay play, double[] weights, double[]?[] evidence, int[] laterPlays)
        {
            var (firstTries, repeated) = play.TriesOf(starts);

            if (firstTries.Count < 20)
                return false;

            var tried = new HashSet<int>();

            double usual = play.PlayerSpeed ?? firstTries.Skip(firstTries.Count / 2).Average(t => t.speed);

            foreach (var (note, at, missed) in firstTries)
                addTo(note, at / usual, missed, 1);

            foreach (var (from, to, at, missed) in repeated)
            {
                for (int i = from; i < to; i++)
                    addTo(i, at / usual, false, repeated_worth);

                if (missed)
                    addTo(to, at / usual, true, repeated_worth);
            }

            foreach (int note in tried)
                laterPlays[note]++;

            return true;

            void addTo(int note, double played, bool missed, double worth)
            {
                if (laterPlays[note] >= PLAYS || !play.Has(starts[note]) || atAnySpeed?.Invoke(starts[note]) == true)
                    return;

                tried.Add(note);

                double[] here = evidence[note] ??= new double[shares.Length];
                double over = Math.Log(played * (parts?.DemandOf(note) ?? 1));

                for (int s = 0; s < shares.Length; s++)
                {
                    double misses = Math.Max(1e-9, weights[note] * SpeedPrediction.MissesAt(over - shares[s], notesBetweenMisses));
                    here[s] += worth * (missed ? Math.Log(1 - Math.Exp(-misses)) : -misses);
                }
            }
        }

        private static double bell(double distance, double spread) => Math.Exp(-0.5 * distance * distance / (spread * spread));
    }

    /// <summary>
    /// What happened in an earlier play of a map, in order.
    /// </summary>
    public class EarlierPlay
    {
        /// <summary>
        /// The speed at which the player could play the map then, if it was worked out (see <see cref="SpeedPrediction"/>).
        /// </summary>
        public double? PlayerSpeed;

        /// <summary>
        /// When it started.
        /// </summary>
        public DateTime At;

        /// <summary>
        /// Whether it was played with other mods, which may put the notes somewhere else. It says about how fast the player is, but nothing about a single place.
        /// </summary>
        public bool OtherMods;

        /// <summary>
        /// Whether a note at a time was in what was played. Only some are when it was another map with a part in common (see <see cref="SharedNotes"/>).
        /// </summary>
        public Func<double, bool> Has = _ => true;

        /// <summary>
        /// Where the mod Random had put the note at a time, or null if it was where it was made to be.
        /// </summary>
        public Func<double, RandomPlacement?> PlacementAt = _ => null;

        public readonly List<Event> Events = new List<Event>();

        /// <summary>
        /// How the notes of a map went: each the first time it was tried while just playing the map, and all the tries at spots that were repeated.
        /// </summary>
        /// <param name="starts">When the notes start, in order, with those hit together as one.</param>
        public (List<(int note, double speed, bool missed)> first, List<(int from, int to, double speed, bool missed)> repeated) TriesOf(double[] starts)
        {
            var firstTries = new List<(int note, double speed, bool missed)>();
            var repeated = new List<(int from, int to, double speed, bool missed)>();

            double speed = 1;
            int next = 0;
            (int first, int end)? spot = null;

            foreach (var e in Events)
            {
                switch (e.Type)
                {
                    case EventType.Speed:
                        tryUntil(notesUntil(e.Time));
                        speed = e.Speed;
                        break;

                    case EventType.Miss when spot is var (first, end):
                        int missed = Math.Clamp(notesUntil(e.Time) - 1, first, end - 1);
                        repeated.Add((first, missed, e.Speed, true));
                        break;

                    case EventType.Miss:
                        int note = notesUntil(e.Time) - 1;

                        // Only the first try says how hard it is to somebody just playing the map.
                        if (note < next)
                            break;

                        tryUntil(note);
                        firstTries.Add((note, e.Speed, true));
                        next = note + 1;
                        break;

                    case EventType.Spot:
                        int from = notesUntil(e.Time - 1);
                        int to = Math.Max(from + 1, notesUntil(e.End - 1));

                        if (from >= starts.Length)
                            break;

                        // Whatever is tried first while it's being repeated was slowed down and practised.
                        spot = (from, Math.Min(to, starts.Length));
                        next = Math.Max(next, spot.Value.end);
                        break;

                    case EventType.Clean when spot is var (first, end):
                        repeated.Add((first, end, e.Speed, false));
                        break;

                    case EventType.Learnt when spot is var (first, end):
                        repeated.Add((first, end, e.Speed, false));
                        speed = e.Speed;
                        spot = null;
                        break;

                    case EventType.End:
                        if (spot == null)
                            tryUntil(notesUntil(e.Time));
                        break;
                }
            }

            return (firstTries, repeated);

            void tryUntil(int end)
            {
                for (; next < end; next++)
                {
                    if (Has(starts[next]))
                        firstTries.Add((next, speed, false));
                }
            }

            // How many notes start up to a time.
            int notesUntil(double time)
            {
                int index = Array.BinarySearch(starts, time + 0.06);

                return index < 0 ? ~index : index + 1;
            }
        }

        /// <param name="Type">What happened.</param>
        /// <param name="Time">Where in the song: what was missed, where the spot starts, or how far the play got.</param>
        /// <param name="Speed">The speed it was played at, or that it's played at from there.</param>
        /// <param name="End">Where the spot ends.</param>
        public record struct Event(EventType Type, double Time, double Speed = 1, double End = 0);

        public enum EventType
        {
            /// <summary>
            /// The map went on at another speed.
            /// </summary>
            Speed,

            Miss,

            /// <summary>
            /// A spot started being repeated.
            /// </summary>
            Spot,

            /// <summary>
            /// A spot was played without a miss, and repeated again.
            /// </summary>
            Clean,

            /// <summary>
            /// A spot was played without a miss for the last time.
            /// </summary>
            Learnt,

            End,
        }
    }
}
