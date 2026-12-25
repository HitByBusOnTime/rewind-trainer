// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Works out how fast the player can play the map they're playing: the speed at which they're predicted to miss once in a chosen number of notes
    /// (see <see cref="SpeedPrediction"/>), from every note of it they tried in this play and the ones before. The map follows that speed a little at a time, up and down,
    /// but not above the fastest speed they've shown they can keep up. A map never played before starts at the speed that the player's other maps make likely.
    /// Normal speed is nothing special: it's only where somebody's first map starts.
    /// Hard parts are played slower than easy ones (see <see cref="PartDifficulty"/>), also places that were too hard in earlier plays (see <see cref="HardPlaces"/>),
    /// and spots which still are, are for <see cref="StuckSpots"/>.
    /// </summary>
    /// <remarks>
    /// Works like <see cref="MeasuredSpeed"/>, for the map as it goes on instead of one spot: keeps how likely each possible speed is, and updates that
    /// with every note. Speeds are compared by their ratio: 200% is as far from 100% as 50% is.
    /// </remarks>
    public class MeasuredMapSpeed
    {
        private const double highest = 10;

        /// <summary>
        /// Before any notes: normal speed, give or take a lot.
        /// </summary>
        private const double expected_spread = 0.25;

        /// <summary>
        /// When the player has only played other maps, which tell it to within about this much.
        /// </summary>
        private const double other_maps_spread = 0.2;

        /// <summary>
        /// How much faster or slower the player may be from one play of a map to the next. Neither the time between them nor how the last play of another map went said which.
        /// </summary>
        private const double spread_per_play = 0.05;

        /// <summary>
        /// The same for plays with other mods, like Random.
        /// </summary>
        private const double other_mods_spread = 0.1;

        /// <summary>
        /// How many notes have to be hit before a play has a usual speed.
        /// </summary>
        private const int hits_to_know_speed = 20;

        /// <summary>
        /// How far the map may go over what the player kept up in an earlier play, so they can get faster from one play to the next.
        /// </summary>
        private const double most_over_earlier = 1.1;

        /// <summary>
        /// How many notes have to be missed, after keeping up a speed, before that's the top speed. A single miss may be bad luck.
        /// </summary>
        private const int misses_at_top = 2;

        /// <summary>
        /// How much the top speed goes up by over the chosen number of notes hit in a row at it, once as many have been hit already.
        /// </summary>
        private const double raised_by = 0.05;

        /// <summary>
        /// How much of that a miss at the top speed takes away. Someone who misses once in the chosen number of notes goes on that long
        /// about one time in three (1/e), so the two balance just where the map should be.
        /// </summary>
        private const double lowered_by = raised_by / Math.E;

        /// <summary>
        /// Misses closer together than this are at one hard spot, which is for <see cref="StuckSpots"/>. It says no more about the rest of the map than a single miss.
        /// </summary>
        private const double same_spot = 1000;

        /// <summary>
        /// The most the speed changes by before a note, by how steady the player's timing is and how close together the notes are (see <see cref="SteadyTiming.MostChange"/>).
        /// It goes as far as the notes so far say it should, and only gets there bit by bit where it would throw the player off (2026-12-22: "can you make it the slow down and speed up do be
        /// based on something and not capped"; it was 1% a note, 3% after a spot learnt slower, and 5% for a miss, for everybody on any map).
        /// </summary>
        private double mostChange(int note, double speed)
        {
            // After a longer wait the player goes by the music and what's on the screen, not by the last note.
            double usual = Interval ?? double.PositiveInfinity;
            double interval = note <= 0 || note >= starts.Length ? usual : Math.Min(starts[note] - starts[note - 1], usual);

            return SteadyTiming.MostChange(Timing, interval / speed);
        }

        /// <summary>
        /// The fastest the map has been so far, whether they could play it or not.
        /// </summary>
        private double fastestSoFar;

        /// <summary>
        /// <see cref="mostChange"/> for the next note. Never less than at the fastest the map has been, as timing gets looser in step with the wait between notes. By the wait alone
        /// a map that got very slow at a hard spot would hardly get faster again.
        /// </summary>
        private double mostChangeNow()
        {
            fastestSoFar = Math.Max(fastestSoFar, Speed);
            return mostChange(next, fastestSoFar);
        }

        private readonly int notesBetweenMisses;
        private readonly Dictionary<double, double> weights = new Dictionary<double, double>();

        private readonly double[] starts;
        private readonly PartDifficulty parts;

        /// <summary>
        /// The first note of each part of another map. The music starts anew there, so the speed doesn't have to change bit by bit.
        /// </summary>
        private readonly HashSet<int> newParts;

        private readonly HardPlaces hardPlaces;

        private readonly Func<double, bool> atAnySpeed;

        private readonly SpeedPrediction prediction;

        /// <summary>
        /// What the map plays at where it's as hard as it usually is.
        /// </summary>
        private double exactSpeed = 1;

        /// <summary>
        /// What it plays at now: faster in easy parts, and slower in hard parts and places.
        /// </summary>
        private double speedHere = 1;

        /// <summary>
        /// The next note that hasn't been hit yet.
        /// </summary>
        private int next;

        private double furthest = double.NegativeInfinity;

        /// <summary>
        /// The notes that counted as hit since the last rewind, and what they counted as. Another note of the chord can still be missed, or a long one let go of.
        /// </summary>
        private readonly Dictionary<double, (double speed, double weight)> countedAsHit = new Dictionary<double, (double speed, double weight)>();

        /// <summary>
        /// How many notes in a row a score's top speed is from. The same however hard the map pushes, so scores can be compared.
        /// </summary>
        private const int notes_for_score = 30;

        private readonly Queue<(double speed, double weight)> run = new Queue<(double speed, double weight)>();
        private readonly Queue<(double speed, double weight)> runForScore = new Queue<(double speed, double weight)>();
        private double lastSpot = double.NegativeInfinity;
        private int missesSinceKept;
        private double cleanAtTopSpeed;

        /// <summary>
        /// What the map played at before a spot that was learnt slower, until it's back there.
        /// </summary>
        private double? backTo;

        /// <summary>
        /// The speed which the map doesn't go over, or null while there's nothing to tell it from.
        /// </summary>
        private double? limit;

        private readonly List<double> playedAt = new List<double>();
        private readonly List<double> reallyPlayedAt = new List<double>();
        private double? fastestPlayed;

        /// <summary>
        /// The fastest speed that any note was hit at.
        /// </summary>
        private double fastestHit;

        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="notesBetweenMisses">How many notes there should be between misses, on average.</param>
        /// <param name="earlierKeptUp">The <see cref="KeptUp"/> of the last play, if there was one.</param>
        /// <param name="earlierPlays">What happened in earlier plays, oldest first, to know the player's speed and the hard places from.</param>
        /// <param name="effortOf">How much effort an object takes, given the one before it, to know the hard parts from. The same for all if there's none.</param>
        /// <param name="expectedFor">The speed to expect of the player by other maps, given the <see cref="Effort"/> of this one, if there were any.</param>
        /// <param name="practiceParts">The parts of other maps that it's made of, if it is.</param>
        /// <param name="hardnessByMap">How hard each note is by the map's own shape, as a share of the map's speed (1 = nothing special), for what earlier plays can't show yet.</param>
        /// <param name="now">When the map is played, to know how fresh each earlier play is. Now if not given.</param>
        /// <param name="timing">How steady the player's timing is, if it's known.</param>
        public MeasuredMapSpeed(IEnumerable<HitObject> objects, int notesBetweenMisses, double? earlierKeptUp = null, IEnumerable<EarlierPlay>? earlierPlays = null,
                                Func<HitObject, HitObject?, double>? effortOf = null, Func<double, double?>? expectedFor = null, IReadOnlyList<PracticePart>? practiceParts = null,
                                Func<double, bool>? atAnySpeed = null, Func<double, double>? hardnessByMap = null, DateTime? now = null, SteadyTiming? timing = null)
            : this(NotesOf(objects, effortOf), notesBetweenMisses, earlierKeptUp, earlierPlays, expectedFor, practiceParts, atAnySpeed, hardnessByMap, now, timing)
        {
        }

        /// <param name="notes">When there's something to hit, in order, and how much effort it takes.</param>
        /// <param name="atAnySpeed">Whether the note at a time has a shape the player misses at any speed (<see cref="ShapeCatalog.IsMissedAtAnySpeed"/>).
        /// Neither a miss nor a hit there says anything about their speed, and the map doesn't slow down for it, as that wouldn't help.</param>
        /// <inheritdoc cref="MeasuredMapSpeed(IEnumerable{HitObject}, int, double?, IEnumerable{EarlierPlay}?, Func{HitObject, HitObject?, double}?, Func{double, double?}?, IReadOnlyList{PracticePart}?, Func{double, bool}?)"/>
        public MeasuredMapSpeed(IReadOnlyList<(double time, double effort)> notes, int notesBetweenMisses, double? earlierKeptUp, IEnumerable<EarlierPlay>? earlierPlays,
                                Func<double, double?>? expectedFor, IReadOnlyList<PracticePart>? practiceParts = null, Func<double, bool>? atAnySpeed = null,
                                Func<double, double>? hardnessByMap = null, DateTime? now = null, SteadyTiming? timing = null)
        {
            Timing = timing;
            this.notesBetweenMisses = notesBetweenMisses;
            this.now = now ?? DateTime.UtcNow;
            this.atAnySpeed = atAnySpeed ?? (_ => false);

            KeptUp = earlierKeptUp;

            if (earlierKeptUp != null)
                limit = playable(earlierKeptUp.Value * most_over_earlier);

            starts = notes.Select(n => n.time).ToArray();
            Interval = MedianInterval(starts);

            // A note after a long wait says little about how fast the player is.
            for (int i = 0; i < starts.Length; i++)
                weights[starts[i]] = i == 0 || Interval == null ? 1 : Math.Min(1, Interval.Value / (starts[i] - starts[i - 1]));

            double[] noteWeights = starts.Select(s => weights[s]).ToArray();

            newParts = (practiceParts ?? Array.Empty<PracticePart>()).Select(p => noteAt(p.At + 1)).ToHashSet();
            parts = new PartDifficulty(starts, noteWeights, notes.Select(n => n.effort).ToArray(), newParts, note => mostChange(note, earlierKeptUp ?? 1));

            double? expectedSpeed = parts.Effort is double effort ? expectedFor?.Invoke(effort) : null;
            prediction = new SpeedPrediction(notesBetweenMisses, expectedSpeed ?? 1, expectedSpeed != null ? other_maps_spread : expected_spread);

            var plays = (earlierPlays ?? Enumerable.Empty<EarlierPlay>()).ToList();

            // What the player could do so far doesn't have to be found out again.
            learnFrom(plays.Where(p => p.OtherMods));
            learnFrom(plays.Where(p => !p.OtherMods));

            hardPlaces = new HardPlaces(starts, noteWeights, plays.Where(p => !p.OtherMods), parts, notesBetweenMisses, this.atAnySpeed, hardnessByMap, note => mostChange(note, earlierKeptUp ?? 1));

            exactSpeed = Math.Min(playable(prediction.Speed), playable(earlierKeptUp ?? highest));
            speedHere = Math.Min(exactSpeed, wantedHere);
        }

        /// <summary>
        /// When there's something to hit in a map, in order, and how much effort it takes. Notes hit together are one.
        /// </summary>
        public static IReadOnlyList<(double time, double effort)> NotesOf(IEnumerable<HitObject> objects, Func<HitObject, HitObject?, double>? effortOf = null)
        {
            var efforts = new SortedDictionary<double, double>();
            HitObject? previous = null;

            foreach (var o in objects.OrderBy(o => o.StartTime))
            {
                efforts[o.StartTime] = efforts.GetValueOrDefault(o.StartTime) + (effortOf?.Invoke(o, previous) ?? 1);
                previous = o;
            }

            return efforts.Select(e => (e.Key, e.Value)).ToArray();
        }

        /// <summary>
        /// When the map is played.
        /// </summary>
        private readonly DateTime now;

        /// <summary>
        /// How much better than a play showed the player still is soon after it, and how many hours that takes to wear off.
        /// In the record of 2026-12-20 a replay in the same session went 9% better than predicted, and one a day or more later 5-8% worse:
        /// what was learnt in a play is partly fresh and doesn't all last. People practising a new skill for 15 days gained everything while
        /// practising and lost about a seventh of it by the next morning (Rachaveti and Varadhan 2020, Data in Brief 29:105234).
        /// Fitted on 26,625 first tries: 6% for 2 hours predicted misses within 1% (10% fitted a little better but predicted 3% too few).
        /// A loss after days on top of it fitted worse.
        /// </summary>
        private const double fresh = 0.06, fresh_hours = 2;

        /// <summary>
        /// The share of a play's speeds the player can do now: more than then while it's fresh.
        /// </summary>
        public static double Freshness(DateTime then, DateTime now)
        {
            double hours = Math.Max(0, (now - then).TotalHours);
            return 1 + fresh * Math.Exp(-hours / fresh_hours);
        }

        private void learnFrom(IEnumerable<EarlierPlay> plays)
        {
            bool otherMods = false;

            foreach (var play in plays)
            {
                var tries = play.TriesOf(starts).first;
                double freshness = play.At == default ? 1 : Freshness(play.At, now);

                // Left before it got to the part that this map has too.
                if (tries.Count == 0)
                    continue;

                double missedAt = double.NegativeInfinity;

                foreach (var (note, speed, missed) in tries)
                {
                    // The same as while playing.
                    if (starts[note] <= missedAt + same_spot)
                        continue;

                    if (atAnySpeed(starts[note]))
                    {
                        if (missed)
                            missedAt = starts[note];

                        continue;
                    }

                    prediction.Tried(speed * freshness * parts.DemandOf(note), missed, weights[starts[note]]);

                    if (missed)
                        missedAt = starts[note];
                }

                play.PlayerSpeed = prediction.Speed;
                prediction.MayHaveChanged(spread_per_play);
                otherMods |= play.OtherMods;
            }

            if (otherMods)
                prediction.MayHaveChanged(other_mods_spread);
        }

        /// <summary>
        /// The time between notes in the middle of all of them, at normal speed.
        /// </summary>
        public double? Interval { get; }

        /// <summary>
        /// The speed to play at now, where 1 is normal speed.
        /// </summary>
        public virtual double Speed => speedHere;

        /// <summary>
        /// The same for a time in the map, when it's made of parts that have speeds of their own.
        /// </summary>
        public virtual double SpeedFor(double time) => Speed;

        /// <summary>
        /// Whether there's only one speed, which this works out.
        /// </summary>
        protected virtual bool IsOneMap => true;

        /// <summary>
        /// How many notes there should be between misses.
        /// </summary>
        public int NotesPerMiss => notesBetweenMisses;

        /// <summary>
        /// Where the map is played slower because of earlier plays, and the share of its speed there.
        /// </summary>
        public virtual IEnumerable<(double start, double end, double share)> SlowsDownAt => hardPlaces.Places;

        /// <summary>
        /// Whether the player kept missing at a time in earlier plays.
        /// </summary>
        public virtual bool IsHardPlace(double time) => hardPlaces.Includes(time);

        /// <summary>
        /// How much effort the map takes (see <see cref="PartDifficulty.Effort"/>).
        /// </summary>
        public double? Effort => parts.Effort;

        /// <summary>
        /// How hard each note is next to the rest of the map, by the map itself.
        /// </summary>
        public IEnumerable<double> Demands => starts.Select((_, i) => parts.DemandOf(i));

        /// <summary>
        /// The share of the map's speed each note is played at, before anything's known about the player there: slower at harder passages (<see cref="PartDifficulty.SpeedAt"/>).
        /// </summary>
        public IEnumerable<double> PlannedShares => starts.Select((_, i) => parts.SpeedAt(i));

        private double wantedHere => Math.Min(returnsAt(next), Math.Clamp(exactSpeed * shareAt(next), StuckSpots.SLOWEST_SPEED, highest));

        /// <summary>
        /// Where the map isn't faster than a spot was learnt at, the first time the player comes back to it (<see cref="PracticeHistory.FirstReturns"/>).
        /// </summary>
        /// <remarks>
        /// In the record this was made on, spots learnt in a play were passed at the first try in the next one 52% of the time at up to 5% more than the speed they were learnt at, and 27% at
        /// more than that. That's only easier. Whether anything more of it is left on a later day, at the map's own speed, isn't known, so it's only so at half of them and only once
        /// (2026-12-26: "make the player measurably better when they return, including at speeds they couldn't previously handle").
        /// </remarks>
        public IReadOnlyList<(double start, double end, double speed)> Returns
        {
            get => returns;
            init
            {
                returns = value;
                speedHere = Math.Min(speedHere, wantedHere);
            }
        }

        private readonly IReadOnlyList<(double start, double end, double speed)> returns = Array.Empty<(double start, double end, double speed)>();

        /// <summary>
        /// The fastest a note may be for the spots the player comes back to: at the speed those were learnt at, and getting there bit by bit before.
        /// </summary>
        private double returnsAt(int note)
        {
            double most = double.PositiveInfinity;

            foreach (var (start, end, speed) in returns)
            {
                int first = noteAt(NoteNear(start));

                // What comes back later in the play has been returned to.
                if (furthest >= end - 1 || note >= starts.Length || starts[note] > end)
                    continue;

                double each = first > note ? mostChange(note, speed) : 0;
                most = Math.Min(most, speed * Math.Pow(1 + each, Math.Max(0, first - note)));
            }

            return playable(most);
        }

        /// <summary>
        /// Whether hard notes play at the map's speed too, without slowing down for them (<see cref="PartDifficulty.SpeedAt"/>, <see cref="HardPlaces"/>).
        /// For the maps of the parts of a Practice map: everything in it is there to be practised, and slowed down to a miss in so many notes as everywhere else,
        /// each part was missed about once, and passed at the first try or after 2-3 rewinds (the user, 2026-12-18). The speed still follows the player, by how hard
        /// each note is, so it's the one they play the rest of that map at.
        /// </summary>
        public bool NoSlowerAtHardNotes { get; init; }

        /// <summary>
        /// The share of the map's speed to play a note at.
        /// </summary>
        private double shareAt(int note) => NoSlowerAtHardNotes ? 1 : parts.SpeedAt(note) * hardPlaces.SpeedAt(note);

        /// <summary>
        /// The speed at which the rest of the map is as hard as a note is at the speed it plays at now. Hitting a hard place at 80% of the speed says as much as hitting
        /// the rest of the map at all of it, and hitting an easy part at 120% doesn't say more.
        /// </summary>
        private double speedShownBy(int note) => Speed * parts.DemandOf(note) / hardPlaces.HardnessOf(note);

        /// <summary>
        /// The speed at which the player is predicted to miss once in the chosen number of notes, by this play and the earlier ones.
        /// </summary>
        public double Estimate => prediction.Speed;

        /// <summary>
        /// How many misses were predicted so far, each just before its note was tried, to tell how good the predictions are.
        /// </summary>
        public virtual double PredictedMisses => predictedMisses;

        private double predictedMisses;

        /// <summary>
        /// How many of the notes with a prediction were missed.
        /// </summary>
        public virtual int Misses => misses;

        private int misses;

        /// <summary>
        /// The fastest speed the player has kept up: the average over the chosen number of notes hit in a row. The last play's until there's one in this play,
        /// or null if there's none at all. Nobody keeps getting faster forever, so from the second note missed after it, the map doesn't go over this any more,
        /// unless the player goes on at it for long without a miss.
        /// </summary>
        public double? KeptUp { get; private set; }

        /// <summary>
        /// The same, but only if it's from this play.
        /// </summary>
        public double? KeptUpHere => keptUpInThisPlay ? KeptUp : null;

        /// <summary>
        /// The speed the map played at on average, once it had found the player's speed: over the later half of the notes hit. Null after only a few.
        /// </summary>
        /// <remarks>
        /// For the map's usual notes, like <see cref="KeptUp"/> and <see cref="Estimate"/>. Easy and hard parts are played at a share of it.
        /// </remarks>
        public double? UsualSpeed => playedAt.Count < hits_to_know_speed ? null : playedAt.Skip(playedAt.Count / 2).Average();

        /// <summary>
        /// The fastest the player kept up in this play alone, as it would be for the whole map: like <see cref="KeptUp"/>, but hitting a place slowly because they
        /// kept missing it counts as slow. An easy part played faster doesn't count as faster, and nothing as faster than it played. Until they've hit enough notes in a row, the average over the later half of the ones hit. Null before the first.
        /// </summary>
        public double? FastestPlayed => reallyPlayedAt.Count == 0 ? null : Math.Min(fastestHit, fastestPlayed ?? reallyPlayedAt.Skip(reallyPlayedAt.Count / 2).Average());

        /// <summary>
        /// Whether the map plays as fast as it may.
        /// </summary>
        public bool AtTopSpeed => limit != null && Math.Round(exactSpeed, 2) >= Math.Round(limit.Value, 2);

        private bool keptUpInThisPlay;

        /// <summary>
        /// Call for each note hit, with its time. Notes hit together count as one, and ones already hit before a rewind don't count again.
        /// </summary>
        public virtual void Hit(double time)
        {
            if (time <= furthest)
                return;

            furthest = time;

            int note = noteAt(time);
            double weight = weights.GetValueOrDefault(time, 1);
            double played = Speed * parts.DemandOf(note);
            keepUp(speedShownBy(note), played, weight);
            reallyPlayedAt.Add(played);
            fastestHit = Math.Max(fastestHit, Speed);
            playedAt.Add(IsOneMap ? exactSpeed : Speed / shareAt(note));
            playOnAtTopSpeed(weight);

            // Nothing at a spot that was missed counts after that, not only the misses. Otherwise the hits there would make the player look better than they are.
            if (time > lastSpot + same_spot && !atAnySpeed(starts[note]))
            {
                countedAsHit[starts[note]] = (speedShownBy(note), weight);
                tried(note, false);
            }

            next = note + 1;

            double most = mostChangeNow();
            followEstimate(most);
            speedHere = newParts.Contains(next) ? wantedHere : Math.Clamp(wantedHere, speedHere / (1 + most), speedHere * (1 + most));
        }

        /// <summary>
        /// The top speed may be from a part that was harder than the rest. Going on for long without a miss at it shows that, as it's very unlikely at the player's real limit.
        /// </summary>
        private void playOnAtTopSpeed(double weight)
        {
            cleanAtTopSpeed = AtTopSpeed ? cleanAtTopSpeed + weight : 0;

            if (cleanAtTopSpeed > notesBetweenMisses)
                limit = Math.Min(highest, limit!.Value * (1 + raised_by * weight / notesBetweenMisses));
        }

        /// <summary>
        /// Tells when the player only just gets to the notes. Then the map doesn't get any faster. Null if it doesn't matter.
        /// </summary>
        public SteadyTiming? Timing { get; set; }

        /// <summary>
        /// Call for each note hit on the first try, with its time and how far off that was in real milliseconds.
        /// </summary>
        public virtual void Timed(double time, double offset) => Timing?.Hit(offset);

        private bool started;

        /// <summary>
        /// Call when it goes on at another part of the map, with different music before it. There it's at the map's speed right away, and not at what the last part ended at.
        /// </summary>
        /// <param name="time">When the first note of the part starts.</param>
        public void StartAt(double time)
        {
            if (started)
            {
                double wanted = playable(Math.Min(Estimate, limit ?? highest));

                exactSpeed = Timing?.IsLoose == true ? Math.Min(wanted, backTo ?? exactSpeed) : wanted;
            }

            started = true;
            backTo = null;
            countedAsHit.Clear();
            furthest = double.NegativeInfinity;
            lastSpot = double.NegativeInfinity;
            next = noteAt(NoteNear(time));
            speedHere = wantedHere;
        }

        /// <summary>
        /// Call while playing, when the map may be made of parts.
        /// </summary>
        /// <param name="time">Where it is.</param>
        /// <param name="isOver">Whether there's nothing left to judge of what's over by a time.</param>
        public virtual void MoveTo(double time, Func<double, bool> isOver)
        {
        }

        /// <summary>
        /// The start of the note that's as good as at a time, which can be a hair off after it was moved and back. The time itself if there's none.
        /// </summary>
        public double NoteNear(double time)
        {
            int note = noteAt(time + 1);

            return note < starts.Length && Math.Abs(starts[note] - time) <= 1 ? starts[note] : time;
        }

        /// <param name="most">The most it may change by, or null for as much as it takes.</param>
        private void followEstimate(double? most)
        {
            double wanted = playable(Math.Min(Estimate, limit ?? highest));

            if (exactSpeed >= backTo)
                backTo = null;

            double slowest = most == null ? 0 : exactSpeed / (1 + most.Value);
            double fastest = most == null ? highest : exactSpeed * (1 + most.Value);

            // On the way back from a spot that was learnt slower it isn't getting faster than it was.
            if (backTo == null && Timing?.IsLoose == true)
                fastest = exactSpeed;

            exactSpeed = Math.Clamp(wanted, slowest, fastest);
        }

        /// <summary>
        /// Call for each miss, with the time of what was missed.
        /// </summary>
        /// <param name="time">The time of what was missed.</param>
        /// <param name="goesBack">Whether it rewinds. The map can also play on after something smaller (see <see cref="Slips"/>), which says as much about the player's speed.</param>
        public virtual void Missed(double time, bool goesBack = true)
        {
            run.Clear();
            runForScore.Clear();
            cleanAtTopSpeed = 0;

            int note = noteAt(time);
            (double speed, double weight)? hit = note < starts.Length && countedAsHit.TryGetValue(starts[note], out var counted) ? counted : null;

            // From here on they've been played before.
            if (goesBack)
                countedAsHit.Clear();

            // Missing the same spot again, or something hit before a rewind, says nothing new about the map.
            if (time <= lastSpot + same_spot || (hit == null && time <= furthest))
                return;

            lastSpot = time;
            bool wasAtTopSpeed = AtTopSpeed;
            next = goesBack ? note : Math.Max(next, note);

            if (note < starts.Length && atAnySpeed(starts[note]))
                return;

            if (hit != null)
            {
                countedAsHit.Remove(starts[note]);
                prediction.WasMissed(hit.Value.speed, hit.Value.weight);
                misses++;
            }
            else
                tried(note, true);

            if (keptUpInThisPlay && ++missesSinceKept == misses_at_top)
                limit = playable(KeptUp!.Value);
            else if (wasAtTopSpeed && keptUpInThisPlay)
                limit = Math.Max(Math.Min(limit!.Value, KeptUp!.Value), limit!.Value * (1 - lowered_by));

            backTo = null;

            // Never faster after a miss. The music has stopped when it rewinds, so nothing throws the player off then.
            double before = exactSpeed;
            double? most = goesBack ? null : mostChangeNow();
            followEstimate(most);
            exactSpeed = Math.Min(exactSpeed, before);
            speedHere = Math.Min(speedHere, most == null ? wantedHere : Math.Max(wantedHere, speedHere / (1 + most.Value)));
        }

        /// <summary>
        /// Call when a spot that was repeated is learnt, with the speed it was played clean at. The map goes on at that speed, and is soon back at its own
        /// if that was faster. It says nothing about the rest of the map, which wasn't practised as much.
        /// </summary>
        public virtual void Learnt(double speed)
        {
            countedAsHit.Clear();
            backTo = exactSpeed;
            exactSpeed = Math.Min(playable(speed) / shareAt(next), limit ?? highest);
            speedHere = Math.Min(playable(speed), wantedHere);
        }

        private void tried(int note, bool missed)
        {
            double speed = speedShownBy(note);
            double weight = note < starts.Length ? weights[starts[note]] : 1;

            predictedMisses += prediction.ChanceOfMissing(speed, weight);
            misses += missed ? 1 : 0;
            prediction.Tried(speed, missed, weight);
        }

        private static double playable(double speed) => Math.Clamp(speed, StuckSpots.SLOWEST_SPEED, highest);

        private void keepUp(double speed, double played, double weight)
        {
            if (averageOver(run, notesBetweenMisses, speed, weight) is double average)
            {
                KeptUp = keptUpInThisPlay ? Math.Max(KeptUp!.Value, average) : average;
                keptUpInThisPlay = true;
            }

            if (averageOver(runForScore, notes_for_score, played, weight) is double averagePlayed)
                fastestPlayed = Math.Max(fastestPlayed ?? 0, averagePlayed);
        }

        private static double? averageOver(Queue<(double speed, double weight)> run, int notes, double speed, double weight)
        {
            run.Enqueue((speed, weight));

            while (run.Sum(n => n.weight) - run.Peek().weight >= notes)
                run.Dequeue();

            double all = run.Sum(n => n.weight);

            return all < notes ? null : run.Sum(n => n.speed * n.weight) / all;
        }

        /// <summary>
        /// The note at a time, or the last one before it.
        /// </summary>
        private int noteAt(double time)
        {
            int index = Array.BinarySearch(starts, time);

            return Math.Max(0, index < 0 ? ~index - 1 : index);
        }

        /// <summary>
        /// How many notes there should be between misses on a map: as many as were chosen, unless they come so fast that the player would wait longer after each miss than they'd played before it.
        /// </summary>
        /// <param name="starts">When the notes of the map start, in order.</param>
        /// <param name="chosen">How many there should be at least.</param>
        /// <param name="wait">How long it takes after a miss until the player can hit something again, in milliseconds.</param>
        public static int NotesBetweenMisses(IReadOnlyList<double> starts, int chosen, double wait)
            => MedianInterval(starts) is double interval and > 0 ? Math.Max(chosen, (int)Math.Round(Math.Min(wait / interval, most_between_misses))) : chosen;

        private const int most_between_misses = 30;

        public static double? MedianInterval(IReadOnlyList<double> starts)
        {
            var intervals = starts.Zip(starts.Skip(1), (a, b) => b - a).Order().ToList();

            return intervals.Count == 0 ? null : intervals[intervals.Count / 2];
        }
    }
}
