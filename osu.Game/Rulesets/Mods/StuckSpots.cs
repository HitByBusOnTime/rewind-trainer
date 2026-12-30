// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps.Timing;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Notices when a play keeps rewinding at the same spot, and has that spot repeated: slowly at first, faster after each clean pass,
    /// then at full speed until it's been clean a few times in a row. The rest of the map is never slowed down.
    /// </summary>
    /// <remarks>
    /// Full speed is the player's own (see <see cref="MeasuredMapSpeed"/>): for someone who plays the map at 140%, that is what 100% is for others.
    /// So all speeds in here are shares of it, and only <see cref="Speed"/>, <see cref="FullSpeed"/> and <see cref="HalfCleanSpeed"/> are the music's.
    /// </remarks>
    public class StuckSpots
    {
        /// <summary>
        /// Misses this close together are at the same spot.
        /// </summary>
        private const double same_spot = 1000;

        /// <summary>
        /// How long to keep playing after the last thing missed at the spot, so leaving it is practised too.
        /// </summary>
        public const double FOLLOW_THROUGH = 500;

        /// <summary>
        /// A gap between two notes this much longer than the one after it is where a pattern ends, as in <see cref="RunUp"/>.
        /// </summary>
        private const double longer_gap = 1.4;

        /// <summary>
        /// Notes which start this close together count as one, like a chord.
        /// </summary>
        private const double same_time = 10;

        /// <summary>
        /// How late after the end of an object anything in it can still be judged, at the least.
        /// </summary>
        private const double least_late_margin = 250;

        /// <summary>
        /// The furthest a rewind into a learnt spot is moved back to the spot's start.
        /// </summary>
        private const double most_moved_back = 1500;

        private const double speed_step = 0.1;

        /// <summary>
        /// A spot which stays too hard gets slower still, but never slower than this share of normal speed.
        /// </summary>
        public const double SLOWEST_SPEED = 0.01;

        /// <summary>
        /// How much lower full speed gets at a spot which stays too hard at it, if it's the player's own. Otherwise it could be repeated forever
        /// for a speed they only reached in easier parts. A share of how unsure the measure of the player here still is.
        /// </summary>
        private const double lower_full_speed = 0.5;

        /// <summary>
        /// How much faster a measured speed gets at the least after a clean pass, and as much again for every other one in a row before it, as a share of how unsure
        /// the measure still is (<see cref="MeasuredSpeed.Unsure"/>): big steps while little is known of the player here, and small ones once it's known what they can do.
        /// So it's careful after a miss, but a spot that's no problem any more is soon back at full speed. Going halfway there each time was failed more often than not.
        /// </summary>
        /// <remarks>
        /// These were fixed steps of 5%, 2% (<see cref="least_slower"/>) and 5% (<see cref="lower_full_speed"/>) until 2026-12-22. Made-up players learnt as much either way.
        /// </remarks>
        private const double least_faster = 0.5;

        /// <summary>
        /// From this many passes at a spot, full speed there is no faster than what the player can do by now.
        /// Staying at one spot for minutes teaches less than coming back to it another time, and takes the time from the rest of the map.
        /// </summary>
        private const int passes_until_easier = 15;

        /// <summary>
        /// A spot that's come back to later is left at the first clean pass from this many on, however fast that was.
        /// The rest of its passes come after the map: spread out they should stick better than in one go.
        /// </summary>
        private const int passes_until_left = 8;

        /// <summary>
        /// Close enough to full speed to just play it at full speed.
        /// </summary>
        private const double nearly_full_speed = 0.97;

        /// <summary>
        /// At full speed, the first miss only slows the spot down again when a clean pass has become less likely than this. Otherwise it's tried again.
        /// </summary>
        private const double chance_to_stay_at_full_speed = 0.3;

        /// <summary>
        /// How much slower a measured speed gets at the least after a second miss in a row, and as much again for every other one after it.
        /// The estimate alone came down too slowly: someone who gets nearly to the end every time measures as just unlucky, however often it happens.
        /// A share of how unsure the measure of the player here still is.
        /// </summary>
        private const double least_slower = 0.2;

        /// <summary>
        /// How many rewinds at a place that was hard in earlier plays make it slow down. Practising it is what helps, not running into it again and again.
        /// </summary>
        private const int rewinds_at_hard_place = 2;

        /// <summary>
        /// How many rewinds at a place that was come back to in the last play, and still not learnt. One: practice goes on there.
        /// </summary>
        private const int rewinds_at_unfinished_place = 1;

        private readonly IReadOnlyList<HitObject> objects;
        private readonly IReadOnlyList<BreakPeriod> breaks;
        private readonly Func<double, double, double> findLanding;
        private readonly int rewindsBeforeSlowing;
        private readonly double slowSpeed;
        private readonly int cleanPassesNeeded;
        private readonly bool measureSpeed;

        /// <summary>
        /// What the player has shown they can do at the spot being repeated. Kept for the practice record even when the speed goes in fixed steps.
        /// </summary>
        private MeasuredSpeed? measured;

        private double measuredSpeed;

        /// <summary>
        /// What's believed at the spot being repeated about how many clean passes are worth it.
        /// </summary>
        private CleanPassChoice.Spot? choice;

        private int? chosenPasses;

        /// <summary>
        /// Every miss that could turn out to be at a spot, with where the try started.
        /// </summary>
        private readonly List<(double from, double missed, double speed)> tries = new List<(double from, double missed, double speed)>();

        private double landed = double.NegativeInfinity;

        private readonly List<(double start, double wentWrong)> misses = new List<(double start, double wentWrong)>();
        private readonly List<(double start, double end, double speed)> learnt = new List<(double start, double end, double speed)>();

        /// <summary>
        /// A spot to come back to, as it was when it was left.
        /// </summary>
        private record LeftSpot(double Start, double End, double Whole, double Top, int Passes, int Missed, MeasuredSpeed Measured);

        private readonly List<LeftSpot> left = new List<LeftSpot>();

        /// <summary>
        /// Speed steps above the first slow speed. Below zero for a spot that was still too hard at that speed.
        /// </summary>
        private int step;

        private int missesAtThisSpeed;
        private int missesAtFullSpeed;
        private int passes;
        private int missedPasses;
        private int cleanInARow;
        private int missesInARow;

        /// <summary>
        /// Full speed when the spot started being repeated, which everything else is a share of.
        /// </summary>
        private double whole = 1;

        private bool hasOwnSpeed;

        /// <summary>
        /// The share which is full speed now. Less than 1 once full speed has been lowered.
        /// </summary>
        private double top = 1;

        private double start;
        private double end;

        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="breaks">The beatmap's breaks.</param>
        /// <param name="findLanding">Finds where to land for something that was missed, given its time and the speed the music plays at then.</param>
        /// <param name="rewindsBeforeSlowing">How many rewinds at one spot make it slow down.</param>
        /// <param name="slowSpeed">The speed a spot slows down to at first, where 1 is full speed.</param>
        /// <param name="cleanPassesNeeded">How many clean passes in a row at full speed let the map go on, without a <see cref="CleanPassChoice"/>.</param>
        /// <param name="measureSpeed">Whether to work out the speed from the player's tries instead of using <paramref name="slowSpeed"/> and fixed steps.</param>
        public StuckSpots(IReadOnlyList<HitObject> objects, IReadOnlyList<BreakPeriod> breaks, Func<double, double, double> findLanding, int rewindsBeforeSlowing, double slowSpeed, int cleanPassesNeeded,
                          bool measureSpeed = false)
        {
            this.measureSpeed = measureSpeed;
            this.objects = objects;
            this.breaks = breaks;
            this.findLanding = findLanding;
            this.rewindsBeforeSlowing = rewindsBeforeSlowing;
            this.slowSpeed = slowSpeed;
            this.cleanPassesNeeded = cleanPassesNeeded;
        }

        private double landingFor(double missed) => findLanding(missed, whole);

        /// <summary>
        /// Whether there's nothing to do for an object but hold a key once it has started. A spot doesn't go on until its end only for that, which would take long and practise nothing.
        /// </summary>
        public Func<HitObject, bool> IsOnlyHeld { get; set; } = _ => false;

        /// <summary>
        /// For a map made of parts of others, when the music of the part that a time is in is over. A pass doesn't go on into the next song.
        /// </summary>
        public Func<double, double> MusicEnd { get; set; } = _ => double.PositiveInfinity;

        /// <summary>
        /// How many notes a rewind goes back before what was missed. A spot with hardly more than these is soon back at full speed:
        /// in the record those with up to 9 notes were played clean as often at full speed as slowed down (about 70%), and longer ones half as often.
        /// </summary>
        public int RunUpNotes { get; set; }

        /// <summary>
        /// Whether the player kept missing at a time in earlier plays (see <see cref="MeasuredMapSpeed.IsHardPlace"/>).
        /// </summary>
        public Func<double, bool> IsHardPlace { get; set; } = _ => false;

        /// <summary>
        /// Whether the note at a time has a shape the player misses whatever the speed (<see cref="ShapeCatalog.IsMissedAtAnySpeed"/>).
        /// A spot missed mostly there is played at full speed: going slower wouldn't help.
        /// </summary>
        public Func<double, bool> IsMissedAtAnySpeed { get; set; } = _ => false;

        private bool atAnySpeed;

        /// <summary>
        /// Whether practice at a time didn't finish in the last play.
        /// </summary>
        public Func<double, bool> IsUnfinishedPlace { get; set; } = _ => false;

        /// <summary>
        /// Whether the spot from one time to another is left early, to come back to after the map.
        /// </summary>
        public Func<double, double, bool> IsForLater { get; set; } = (_, _) => false;

        /// <summary>
        /// Whether a spot may be left for later at all. When it may not, it isn't one of the two ways being compared either.
        /// </summary>
        public bool MayLeave { get; set; } = true;

        /// <summary>
        /// Chooses how many clean passes in a row each spot needs at full speed.
        /// </summary>
        public CleanPassChoice? CleanPassChoice { get; set; }

        /// <summary>
        /// Whether two notes are in the same part, on a map made of parts of others. A spot never goes on from one to the next.
        /// </summary>
        public Func<double, double, bool> IsSamePart { get; set; } = (_, _) => true;

        /// <inheritdoc cref="ModRewind.IsSpinner"/>
        public Func<HitObject, bool> IsSpinner { get; set; } = _ => false;

        /// <summary>
        /// Whether a spot is being repeated.
        /// </summary>
        public bool Repeating { get; private set; }

        /// <summary>
        /// Whether the latest spot is one which is left early, to come back to after the map. Null if that wasn't up for decision, because the map doesn't follow the player's speed.
        /// </summary>
        public bool? ForLater { get; private set; }

        /// <summary>
        /// Whether the latest spot was played clean at full speed as often as needed, and not just left.
        /// </summary>
        public bool WasLearnt { get; private set; }

        /// <summary>
        /// Whether the map is over and spots are being come back to.
        /// </summary>
        public bool ComingBack { get; private set; }

        /// <summary>
        /// How many spots there are to come back to.
        /// </summary>
        public int LeftForLater => left.Count;

        /// <summary>
        /// When the one that's next to come back to starts, or null if there's none.
        /// </summary>
        public double? LatestLeft => left.Count == 0 ? null : left.Max(s => s.Start);

        /// <summary>
        /// The speed to play at now, where 1 is the music's normal speed.
        /// </summary>
        public double Speed => !Repeating ? 1 : atFullSpeed ? FullSpeed : share * whole;

        /// <summary>
        /// The speed the latest spot has to be played at for the map to go on.
        /// </summary>
        public double FullSpeed => top * whole;

        private double slowest => SLOWEST_SPEED / whole;

        private double share => measureSpeed ? measuredSpeed : atAnySpeed && passes < passes_until_easier ? top : speedAt(step);

        private bool atFullSpeed => share >= top;

        /// <summary>
        /// The spot being repeated, from where each pass starts to where it ends.
        /// </summary>
        public (double start, double end) Spot => (start, end);

        /// <summary>
        /// The speed at which the player would now play the spot clean about half the time, by what they've done there. Null when nothing is being repeated.
        /// </summary>
        public double? HalfCleanSpeed => measured?.HalfCleanSpeed * whole;

        /// <summary>
        /// How many rewinds at one spot make it slow down.
        /// </summary>
        public int RewindsBeforeSlowing => rewindsBeforeSlowing;

        /// <summary>
        /// How many clean passes in a row the spot has had at full speed.
        /// </summary>
        public int CleanPasses { get; private set; }

        /// <summary>
        /// The same with the pass that was just played, also once the spot is done. None if that one was slower.
        /// </summary>
        public int CleanPassesSoFar { get; private set; }

        /// <summary>
        /// How many it needs for the map to go on.
        /// </summary>
        public int CleanPassesNeeded => chosenPasses ?? cleanPassesNeeded;

        /// <summary>
        /// How likely a clean pass at full speed was when that was chosen. Null until then.
        /// </summary>
        public double? ChanceWhenChosen { get; private set; }

        /// <summary>
        /// What to tell the player before the next pass.
        /// </summary>
        public string Description => !Repeating ? string.Empty : $"{Math.Round(Speed * 100)}%" + (atFullSpeed ? $"  {CleanPasses + 1}/{CleanPassesNeeded}" : string.Empty);

        /// <summary>
        /// Where to go back to for a miss, without going back into a spot that's done already: to the first note after it, or to its last one if that's all there is before what was missed.
        /// A few misses after each other, each a little further back, had led into a spot that was just learnt at 43%, and now it played at 78% (2026-12-25: "it puled me to a early section where i could
        /// barely made it on slow speed at the speed at the section i did before"). In the record 304 rewinds went into one, and it was missed there again after 91 of them.
        /// </summary>
        /// <param name="landing">Where it would go back to.</param>
        /// <param name="missed">The time of what was missed.</param>
        /// <param name="speed">The speed of the music.</param>
        public double NotIntoDone(double landing, double missed, double speed)
        {
            double missedStart = objects.Any(o => Math.Abs(o.StartTime - missed) < 1) ? missed : ModRewind.StartOfContaining(objects, missed);
            double outside = double.NegativeInfinity;

            foreach (var spot in learnt.Where(s => landing < s.end && missedStart >= s.end))
            {
                double first = objects.Select(o => o.StartTime).Where(t => t >= spot.end && t < missedStart - same_time).DefaultIfEmpty(double.NaN).Min();

                if (double.IsNaN(first))
                    first = objects.Select(o => o.StartTime).Where(t => t >= spot.start && t < spot.end).DefaultIfEmpty(double.NaN).Max();

                if (double.IsNaN(first))
                    continue;

                double before = objects.Where(o => o.StartTime < first - same_time).Select(o => IsOnlyHeld(o) ? o.StartTime : Math.Min(first, o.GetEndTime())).DefaultIfEmpty(double.NegativeInfinity).Max();
                outside = Math.Max(outside, Math.Max((before + first) / 2, first - RunUp.LEAST_LEAD * speed));
            }

            return outside > landing ? outside : FromStartOfLearnt(landing);
        }

        /// <summary>
        /// The speed a spot was done at, if a rewind goes back into it. Null if it doesn't.
        /// </summary>
        public double? DoneAt(double landing)
        {
            double first = objects.Select(o => o.StartTime).Where(t => t >= landing).DefaultIfEmpty(double.PositiveInfinity).Min();

            return learnt.Where(s => first >= s.start && first < s.end).Select(s => (double?)s.speed).LastOrDefault();
        }

        /// <summary>
        /// A miss soon after a learnt spot can rewind into the middle of it, which isn't how it was practised.
        /// That made learnt spots go wrong again straight away, so start those where every pass did.
        /// </summary>
        public double FromStartOfLearnt(double landing)
        {
            foreach (var spot in learnt)
            {
                if (landing > spot.start && landing < spot.end && landing - spot.start <= most_moved_back && IsSamePart(firstFrom(spot.start), firstFrom(landing)))
                    return spot.start;
            }

            return landing;

            // Landings can be in the time before a part, so what counts is the first note that's played.
            double firstFrom(double time) => objects.Select(o => o.StartTime).Where(t => t >= time).DefaultIfEmpty(time).Min();
        }

        /// <summary>
        /// Call with where each rewind after a miss goes to, which is where the next try starts.
        /// </summary>
        public void Landed(double time) => landed = time;

        /// <summary>
        /// Call for each miss, with the time of what was missed.
        /// </summary>
        /// <param name="time">The time of what was missed.</param>
        /// <param name="speed">The speed it was played at.</param>
        /// <param name="ownSpeed">The speed the map plays at for this player now. Null if the map always plays at normal speed, which is full speed then.</param>
        /// <param name="judgedAt">When it counted as missed. Something that's only held can be let go of long after its start.</param>
        /// <param name="counts">Whether it says anything about the spot. If not, it's as if the try never was (see <see cref="FirstNote"/>).</param>
        /// <returns>Where to rewind to, or null for the usual place.</returns>
        public double? Missed(double time, double speed = 1, double? ownSpeed = null, double? judgedAt = null, bool counts = true)
        {
            if (!counts)
                return Repeating ? start : null;

            double wentWrong = judgedAt > time && objects.Any(o => IsOnlyHeld(o) && o.StartTime <= time && o.GetEndTime() >= time) ? judgedAt.Value : time;

            // Missing part of something long means playing all of it again. But a note can also be missed while a long one is held elsewhere.
            if (!objects.Any(o => Math.Abs(o.StartTime - time) < 1))
                time = ModRewind.StartOfContaining(objects, time);

            if (Repeating)
            {
                if (time < start)
                {
                    // Only something long that goes on into the spot has to be played from its own start. Nothing else from before belongs to it, and the spot would get longer and longer.
                    if (!objects.Any(o => Math.Abs(o.StartTime - time) < 1 && o.GetEndTime() > start))
                        return start;

                    start = landingFor(time);
                }

                CleanPasses = 0;
                missedPasses++;

                measured?.Missed(share, notesBetween(start, time));

                // Slower doesn't help, so it goes on at full speed, until it's been tried as often as it takes before any spot gets easier (settleForLess).
                if (atAnySpeed && passes < passes_until_easier)
                {
                    passes++;
                    missesInARow++;
                    cleanInARow = 0;
                    chooseCleanPasses();
                    return start;
                }

                if (atFullSpeed && hasOwnSpeed && ++missesAtFullSpeed >= rewindsBeforeSlowing)
                {
                    missesAtFullSpeed = 0;
                    top = Math.Max(slowest, top - lower_full_speed * measured!.Unsure);
                    measuredSpeed = Math.Min(measuredSpeed, top);
                }

                if (measured != null && measureSpeed)
                {
                    double before = measuredSpeed;

                    if (measuredSpeed < top || measured.ChanceAt(top) < chance_to_stay_at_full_speed)
                        measuredSpeed = Math.Min(measuredSpeed, orFullSpeed(measured.Best(slowest)));

                    // The first one can be just a slip. Each takes off a share of the speed, so a run of them doesn't end at a standstill.
                    if (++missesInARow > 1)
                        measuredSpeed = Math.Max(slowest, Math.Min(measuredSpeed, before / (1 + least_slower * measured.Unsure / measured.HalfCleanSpeed * (missesInARow - 1))));

                    passes++;
                    cleanInARow = 0;
                    settleForLess();
                }
                else if (++missesAtThisSpeed >= rewindsBeforeSlowing)
                {
                    missesAtThisSpeed = 0;

                    if (speedAt(step) > slowest)
                        step--;
                }

                chooseCleanPasses();
                return start;
            }

            misses.Add((time, wentWrong));
            tries.Add((landed, time, speed));

            var here = misses.Where(m => Math.Abs(m.start - time) <= same_spot && IsSamePart(m.start, time)).ToList();

            // The player has shown in earlier plays that they don't get past such a place by just trying again.
            int needed = IsUnfinishedPlace(time) ? rewinds_at_unfinished_place : IsHardPlace(time) ? rewinds_at_hard_place : rewindsBeforeSlowing;

            if (here.Count < Math.Min(needed, rewindsBeforeSlowing))
                return null;

            if (isOnePress(landingFor(here.Min(m => m.start)), endOfSpot(here.Max(m => m.wentWrong))))
                return null;

            Repeating = true;
            step = 0;
            missesAtThisSpeed = 0;
            missesAtFullSpeed = 0;
            passes = 0;
            missedPasses = 0;
            cleanInARow = 0;
            missesInARow = 0;
            CleanPasses = 0;
            startChoosing();

            var triesHere = tries.Where(t => Math.Abs(t.missed - time) <= same_spot && IsSamePart(t.missed, time)).ToList();

            // The player's own speed, but no faster than they came here: the parts before it may have been slower too.
            hasOwnSpeed = ownSpeed != null;
            whole = ownSpeed == null ? 1 : Math.Max(SLOWEST_SPEED, Math.Min(ownSpeed.Value, triesHere.Max(t => t.speed)));
            top = 1;

            start = NotIntoDone(landingFor(here.Min(m => m.start)), here.Min(m => m.start), whole);
            end = endOfSpot(here.Max(m => m.wentWrong));

            measured = new MeasuredSpeed(notesBetween(start, end));

            foreach (var (from, missed, triedAt) in triesHere)
                measured.Missed(triedAt / whole, notesBetween(Math.Max(from, start), missed));

            atAnySpeed = here.Count(m => IsMissedAtAnySpeed(m.start)) * 2 > here.Count;
            measuredSpeed = atAnySpeed ? top : orFullSpeed(measured.Best(slowest));

            ForLater = measureSpeed && hasOwnSpeed && MayLeave ? IsForLater(start, end) : null;
            left.RemoveAll(isHere);

            chooseCleanPasses();
            return start;
        }

        /// <summary>
        /// Once the map is over: starts repeating the latest spot that was left early, from what was measured there before.
        /// Latest first, so it only ever goes back in time.
        /// </summary>
        /// <returns>Where to go back to, or null if there's nothing left.</returns>
        public double? ComeBack()
        {
            if (Repeating || left.MaxBy(s => s.Start) is not LeftSpot spot)
                return null;

            left.Remove(spot);

            Repeating = true;
            ComingBack = true;
            atAnySpeed = false;
            ForLater = true;
            hasOwnSpeed = true;
            start = spot.Start;
            end = spot.End;
            whole = spot.Whole;
            top = spot.Top;
            passes = spot.Passes;
            missedPasses = spot.Missed;
            measured = spot.Measured;
            measuredSpeed = orFullSpeed(Math.Min(top, measured.Best(slowest)));

            missesAtThisSpeed = 0;
            missesAtFullSpeed = 0;
            cleanInARow = 0;
            missesInARow = 0;
            CleanPasses = 0;
            startChoosing();
            chooseCleanPasses();

            return start;
        }

        /// <summary>
        /// Whether the map goes on after the next pass if that's clean.
        /// </summary>
        public bool NextCanBeLast => Repeating && ((atFullSpeed && CleanPasses + 1 >= CleanPassesNeeded) || (ForLater == true && passes + 1 >= (ComingBack ? passes_until_easier : passes_until_left)));

        /// <summary>
        /// Call as the map plays, with how far it has got. Reaching the end of the spot means a pass without a miss.
        /// </summary>
        /// <returns>Where to rewind to for the next pass, or null to play on.</returns>
        public double? Played(double time)
        {
            if (!Repeating || time < end)
                return null;

            missesAtThisSpeed = 0;
            measured?.Passed(share);
            passes++;
            cleanInARow++;
            missesInARow = 0;

            CleanPassesSoFar = atFullSpeed ? CleanPasses + 1 : 0;
            WasLearnt = atFullSpeed && CleanPassesSoFar >= CleanPassesNeeded;

            if (ForLater == true && !WasLearnt && passes >= (ComingBack ? passes_until_easier : passes_until_left))
            {
                if (!ComingBack)
                    left.Add(new LeftSpot(start, end, whole, top, passes, missedPasses, measured!));

                goOn();
                return null;
            }

            if (!atFullSpeed)
            {
                // Always a little faster, and more if the player has shown they can.
                if (measured != null && measureSpeed)
                {
                    double faster = Math.Max(least_faster * measured.Unsure * cleanInARow, (top - measuredSpeed) * Math.Min(1, (double)RunUpNotes / timesBetween(start, end)));
                    measuredSpeed = orFullSpeed(Math.Min(top, Math.Max(measured.Best(slowest), measuredSpeed + faster)));
                    settleForLess();
                }
                else
                    step++;

                chooseCleanPasses();
                return start;
            }

            if (++CleanPasses < CleanPassesNeeded)
                return start;

            goOn();
            return null;
        }

        /// <summary>
        /// Stops repeating the spot. Getting stuck here again takes as many rewinds as it did the first time.
        /// </summary>
        private void goOn()
        {
            learnt.Add((start, end, Speed));
            Repeating = false;
            measured = null;
            misses.RemoveAll(m => m.start >= start && m.start <= end);
            tries.RemoveAll(t => t.missed >= start && t.missed <= end);
        }

        private void startChoosing()
        {
            choice = CleanPassChoice?.NextSpot();
            chosenPasses = null;
            ChanceWhenChosen = null;
        }

        /// <summary>
        /// Chooses how many clean passes in a row it takes, once the spot is at full speed. After a miss there, it can only be fewer: the goal doesn't move away from who is trying to reach it.
        /// </summary>
        private void chooseCleanPasses()
        {
            if (choice == null || measured == null || !atFullSpeed)
                return;

            double chance = measured.ChanceAt(top);
            int worth = choice.PassesFor(missedPasses, chance, (end - start) / FullSpeed);

            if (chosenPasses <= worth)
                return;

            chosenPasses = worth;
            ChanceWhenChosen = chance;
        }

        private bool isHere(LeftSpot spot) => spot.Start < end && spot.End > start;

        /// <summary>
        /// Once it's taken long enough, what the player can do here now is good enough. Whether they've been faster doesn't matter: once can be luck.
        /// </summary>
        private void settleForLess()
        {
            if (!hasOwnSpeed || measured == null || passes < passes_until_easier)
                return;

            double can = measured.Goal(slowest);

            if (can >= top)
                return;

            top = can;
            missesAtFullSpeed = 0;
            measuredSpeed = Math.Min(measuredSpeed, top);
        }

        private int notesBetween(double from, double to) => objects.Count(o => o.StartTime >= from && o.StartTime < to);

        /// <summary>
        /// How many notes there are with those hit together as one.
        /// </summary>
        private int timesBetween(double from, double to) => Math.Max(1, objects.Where(o => o.StartTime >= from && o.StartTime < to).Select(o => o.StartTime).Distinct().Count());

        private double orFullSpeed(double speed) => speed >= nearly_full_speed * top ? top : speed;

        private double speedAt(int step)
        {
            double speed = Math.Round(slowSpeed + step * speed_step, 2);

            return Math.Clamp(speed, slowest, top);
        }

        /// <summary>
        /// A little after the last thing missed, but not into a break, another song or past the end of the map:
        /// the game skips breaks and shows the results by itself.
        /// </summary>
        private double endOfSpot(double lastMiss)
        {
            var missed = objects.Where(o => o.StartTime <= lastMiss && o.GetEndTime() >= lastMiss).ToList();

            double missedEnd = missed.Select(neededUntil).DefaultIfEmpty(lastMiss).Max();
            double judged = missed.Select(o => neededUntil(o) + lateMargin(o)).DefaultIfEmpty(lastMiss).Max();

            double latest = missedEnd + FOLLOW_THROUGH;

            foreach (var breakPeriod in breaks)
            {
                if (breakPeriod.StartTime >= missedEnd)
                    latest = Math.Min(latest, breakPeriod.StartTime);
            }

            // Going back from inside a spinner would be going back past it.
            foreach (var spinner in objects.Where(o => o.StartTime >= missedEnd && IsSpinner(o)))
                latest = Math.Min(latest, spinner.StartTime);

            latest = Math.Min(latest, objects.Max(judgedBy));
            latest = Math.Min(latest, MusicEnd(lastMiss));

            double between = betweenNotes(missedEnd, latest);

            return between < latest ? between : Math.Max(latest, judged);

            // Up to where it was let go of, or where something else was missed meanwhile.
            double neededUntil(HitObject o) => IsOnlyHeld(o) ? lastMiss : o.GetEndTime();
        }

        /// <summary>
        /// Where a pass can end so that every press is clearly for a note before it or for one after it: half way between two notes. It was at a fixed time after the last miss, which could be just before a
        /// note, so pressing that wrong counted or not by a few milliseconds (2026-12-25: "sometimes at the very end when its green on a repeted rewind section i do a mistake and it dosent count").
        /// If a pattern ends on the way there, it's after that: nothing has to be pressed then as it goes back.
        /// </summary>
        /// <param name="missedEnd">Until when the last thing that was missed is played.</param>
        /// <param name="latest">When it has to be over.</param>
        private double betweenNotes(double missedEnd, double latest)
        {
            // Each note that can be the last one: until when it's played, and when the next one starts.
            var lasts = new List<(double start, double end, double next)>();
            double playedUntil = missedEnd;

            foreach (var o in objects.OrderBy(o => o.StartTime))
            {
                if (o.StartTime > missedEnd + same_time)
                {
                    if (lasts.Count == 0 || o.StartTime - lasts[^1].start > same_time)
                    {
                        if (lasts.Count > 0)
                            lasts[^1] = lasts[^1] with { end = Math.Min(playedUntil, o.StartTime), next = o.StartTime };
                        else
                            lasts.Add((missedEnd, missedEnd, o.StartTime));

                        // One right when it has to be over isn't played any more.
                        if (o.StartTime >= latest - same_time)
                            break;

                        lasts.Add((o.StartTime, o.StartTime, double.PositiveInfinity));
                    }

                    playedUntil = Math.Max(playedUntil, IsOnlyHeld(o) ? o.StartTime : o.GetEndTime());
                }
            }

            if (lasts.Count == 0 || double.IsPositiveInfinity(lasts[^1].next))
                return latest;

            double usual = lasts[^1].next - lasts[^1].end;

            // At least one note after the missed one, as leaving it is practised too.
            var (_, end, next) = lasts.Skip(1).LastOrDefault(l => l.next - l.end >= usual * longer_gap, lasts[^1]);

            return (end + next) / 2;
        }

        /// <summary>
        /// Whether all there is between two times is the start of one long note. Pressing a key once isn't something to practise slowly, over and over.
        /// </summary>
        private bool isOnePress(double from, double to)
        {
            var inside = objects.Where(o => o.StartTime >= from && o.StartTime <= to).ToList();
            return inside.Count == 1 && IsOnlyHeld(inside[0]);
        }

        private static double judgedBy(HitObject hitObject) => hitObject.GetEndTime() + lateMargin(hitObject);

        private static double lateMargin(HitObject hitObject) => Math.Max(least_late_margin, ModRewind.LateHitMargin(hitObject));
    }
}
