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
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Online.API;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Scoring;
using osuTK;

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
        /// Every first try of every play, with when the map's notes are. Kept apart, as the game never reads it: only to look for what goes wrong in every game mode.
        /// </summary>
        public const string NOTES_FILENAME = "practice-notes.jsonl";

        /// <summary>
        /// What came before each miss that was gone back for. It stays on this computer: it isn't part of what players agreed to share.
        /// </summary>
        public const string LEAD_FILENAME = "practice-lead.jsonl";

        /// <summary>
        /// Every press of every play: when, with which key, and how long it was held. A habit can be in the finger and not in the note, and sliders that are tapped like circles are only seen where
        /// they're missed (2026-12-25: "the habit finder should be in the game", "just colect data so we can find out what its going on"). It stays on this computer, like <see cref="LEAD_FILENAME"/>.
        /// </summary>
        public const string PRESSES_FILENAME = "practice-presses.jsonl";

        /// <summary>
        /// Lines still to be written. Something else reading the file can refuse a write, which then waits for the next one.
        /// </summary>
        private readonly List<string> unwritten = new List<string>();

        private static readonly object write_lock = new object();

        private readonly Storage storage;
        private readonly IBeatmap beatmap;
        private readonly string rulesetName;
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

        /// <summary>
        /// The parts of a Practice map something was missed in, and not only hit less well than it had to be.
        /// </summary>
        private readonly HashSet<PracticePart> partsMissed = new HashSet<PracticePart>();

        private double tryFrom = double.NegativeInfinity;

        /// <summary>
        /// Each first try: when, how early (-) or late (+) in real milliseconds if the mode has timing, 1 if missed, and the speed.
        /// A miss has its cause after those, when the ruleset can tell it (<see cref="UI.MissCauses"/>).
        /// </summary>
        private readonly List<object?[]> firstTryResults = new List<object?[]>();

        /// <summary>
        /// Where the note of each first try was, in the same order (see <see cref="placeOf"/>). With it the record says by itself in what kind of place mistakes keep happening, so habits can be found
        /// without the map (2026-12-25: "add the habit finder to claudeflare data colection as well").
        /// </summary>
        private readonly List<int[]?> firstTryPlaces = new List<int[]?>();

        /// <summary>
        /// Every other try, in the order they came: the same as for the first ones, without a cause. Only those that failed again had a line of their own, so whether it went wrong the same way each time
        /// or was right at once couldn't be told.
        /// </summary>
        private readonly List<double?[]> triedAgain = new List<double?[]>();

        /// <summary>
        /// Each press: when in the song, which key, and how long it was held in real milliseconds. That's null if it isn't known, as when it went back in between.
        /// </summary>
        private readonly List<double?[]> presses = new List<double?[]>();

        private readonly Dictionary<int, (int index, double time)> down = new Dictionary<int, (int index, double time)>();

        /// <summary>
        /// The slider each of its parts is on.
        /// </summary>
        private readonly Dictionary<HitObject, HitObject> partOf = new Dictionary<HitObject, HitObject>();

        /// <summary>
        /// Where there's no timing (catch), how far off each first try was that was hit: when, and how far from the middle, as a share of how far it can be.
        /// </summary>
        private readonly List<double[]> firstTryOffs = new List<double[]>();

        /// <param name="storage">Where the record is.</param>
        /// <param name="beatmap">The map that's played.</param>
        /// <param name="ruleset">The ruleset it's played in.</param>
        /// <param name="mods">The mods it's played with.</param>
        /// <param name="speedsUp">Whether easy parts speed up.</param>
        /// <param name="notesBetweenMisses">How many notes there should be between misses.</param>
        /// <param name="hidesParts">Whether the parts that are for it are really played with Hidden (<see cref="HiddenParts"/>).</param>
        public PracticeLog(Storage storage, IBeatmap beatmap, Ruleset ruleset, IEnumerable<Mod> mods, bool speedsUp = false, int? notesBetweenMisses = null, bool hidesParts = false)
        {
            this.storage = storage;
            this.beatmap = beatmap;
            rulesetName = ruleset.ShortName;
            starts = beatmap.HitObjects.Select(h => h.StartTime).Distinct().Order().ToArray();
            lastStart = starts.LastOrDefault();

            if (rulesetName == "osu")
            {
                foreach (var slider in beatmap.HitObjects)
                {
                    foreach (var nested in slider.NestedHitObjects)
                        partOf[nested] = slider;
                }
            }

            var info = beatmap.BeatmapInfo;

            write(new
            {
                t = "play",
                v = 30,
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
                // How many notes there should be between misses.
                between = notesBetweenMisses,
                // Where each part of a map made of other maps comes from, so what happens counts there too.
                parts = beatmap.PracticeParts.Count == 0 ? null : beatmap.PracticeParts.Select(p => new { map = p.Map, start = p.Start, end = p.End, at = p.At, shape = p.Chosen, countIn = p.CountIn, predicted = p.Predicted, timing = p.Timing ? true : (bool?)null, foundation = p.Foundation ? true : (bool?)null, accuracy = p.Accuracy, accurateAfterMiss = p.AccurateAfterMiss, sliders = p.Sliders ? true : (bool?)null, leaving = p.Leaving ? true : (bool?)null, hidden = hidesParts ? p.Hidden : null, yesterday = p.Yesterday, due = p.Due ? true : (bool?)null, random = p.Random == null ? null : new { map = p.Random.Map, settings = new JRaw(p.Random.Settings) } }).ToArray(),
            });
        }

        /// <summary>
        /// What was played so far of a map made of parts, for whether it should be made again (<see cref="PracticeMapUpdate"/>).
        /// </summary>
        public PracticeMapUpdate.Played PlayedSoFar => new PracticeMapUpdate.Played(rulesetName, startedAt, seconds, furthest, beatmap.PracticeParts, missedAtFirst.ToArray(), stuckUntil.ToArray());

        private readonly DateTime startedAt = DateTime.UtcNow;

        /// <summary>
        /// The notes missed at their first try, as <see cref="PartPrediction"/> counts them in the record.
        /// </summary>
        private readonly List<double> missedAtFirst = new List<double>();

        /// <summary>
        /// Where each spot that was repeated ends. That's always in its own part, and where it starts can be before that.
        /// </summary>
        private readonly List<double> stuckUntil = new List<double>();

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
        /// <param name="cause">Why it was missed, if it was and that's known (<see cref="UI.MissCauses"/>).</param>
        /// <param name="offBy">How far off it was hit (<see cref="UI.MissCauses.OffBy"/>).</param>
        public bool Tried(JudgementResult result, double speed, bool repeating, string? cause = null, double? offBy = null)
        {
            var hitObject = result.HitObject;

            furthest = Math.Max(furthest, hitObject.StartTime);

            bool first = tried.Add(hitObject);

            if ((!first || repeating) && result.Judgement.MaxResult.IsBasic())
            {
                bool inTime = HitEventExtensions.AffectsUnstableRate(hitObject, result.Type);

                var again = new List<double?>
                {
                    round(hitObject.StartTime), inTime ? round(result.TimeOffset / speed) : null, !result.IsHit || ModRewind.MissesTheBest(beatmap, result) ? 1 : 0, Math.Round(speed, 4),
                };

                // In catch, how far from the middle of the plate.
                if (!inTime && offBy is double by)
                    again.Add(Math.Round(by, 3));

                triedAgain.Add(again.ToArray());
            }

            if (!first)
                return false;

            // What's first tried while a spot is slowed down is too easy to say anything.
            if (!repeating)
            {
                firstTries++;

                var part = partAt(hitObject.StartTime);
                part.Tried++;
                part.Speeds += speed;

                bool timed = HitEventExtensions.AffectsUnstableRate(hitObject, result.Type);

                if (timed)
                    part.Offsets.Add(result.TimeOffset / speed);
                else if (offBy is double off)
                    firstTryOffs.Add(new[] { round(hitObject.StartTime), Math.Round(off, 3) });

                // Notes and the ends of held ones, not ticks or bonuses. Only a miss has a cause, so hits stay as short as they were.
                if (result.Judgement.MaxResult.IsBasic())
                {
                    // Inside a part chosen for timing a hit that isn't the best is missed too, and that's its cause.
                    bool missed = !result.IsHit || ModRewind.MissesTheBest(beatmap, result);
                    string? why = missed ? cause ?? (result.IsHit ? "timing" : null) : null;

                    firstTryResults.Add(why == null
                        ? new object?[] { round(hitObject.StartTime), timed ? round(result.TimeOffset / speed) : null, missed ? 1 : 0, Math.Round(speed, 4) }
                        : new object?[] { round(hitObject.StartTime), timed ? round(result.TimeOffset / speed) : null, 1, Math.Round(speed, 4), why });

                    firstTryPlaces.Add(placeOf(hitObject));
                }
            }

            return true;
        }

        /// <summary>
        /// It went back without a miss, as the way into a note was another one than the map's, and that's the one to learn.
        /// </summary>
        public void BackForTheMapsWay(double from, double to, double speed)
        {
            tryFrom = to;
            writeAt(from, new { t = "mapsWay", id, real = round(seconds), from = round(from), to = round(to), speed });
        }

        /// <summary>
        /// A key was pressed.
        /// </summary>
        /// <param name="key">Which one, as the ruleset counts them.</param>
        /// <param name="time">When, in the song's time. A press from before the last one was after going back.</param>
        public void Pressed(int key, double time)
        {
            if (ended)
                return;

            // What was held on the way back wasn't held for as long as the song says.
            if (presses.Count > 0 && time < presses[^1][0] - 1)
                down.Clear();

            down[key] = (presses.Count, time);
            presses.Add(new double?[] { Math.Round(time), key, null });
        }

        /// <param name="key">Which key was let go of.</param>
        /// <param name="time">When, in the song's time.</param>
        /// <param name="speed">The speed it's played at.</param>
        public void Released(int key, double time, double speed)
        {
            if (down.Remove(key, out var press) && time >= press.time)
                presses[press.index][2] = Math.Round((time - press.time) / speed);
        }

        /// <summary>
        /// How long the next pause after a rewind is, if that changes (see <see cref="GetReadyPause"/>).
        /// </summary>
        public double? Hold { get; set; }

        /// <summary>
        /// Whether the whole map has been tried.
        /// </summary>
        public bool AllTried => !ended && furthest >= lastStart && beatmap.HitObjects.All(tried.Contains);

        /// <summary>
        /// Whether nothing as late in the map has been tried yet, for a miss which isn't of an object, like a stray press.
        /// </summary>
        public bool IsNew(double time) => time > furthest;

        /// <param name="from">When the miss happened.</param>
        /// <param name="missed">The time of what was missed. When a note is clicked too early, that's later than <paramref name="from"/>.</param>
        /// <param name="to">Where it rewinds to.</param>
        /// <param name="speed">The speed it was played at.</param>
        /// <param name="first">Whether it was the first try in this play.</param>
        /// <param name="halfClean">The estimated speed of <see cref="StuckSpots.HalfCleanSpeed"/>, if a spot is being repeated.</param>
        /// <param name="repeating">Whether a spot was already being repeated.</param>
        /// <param name="onlyFirstNote">Whether it didn't count, as the first note after a rewind (see <see cref="FirstNote"/>).</param>
        /// <param name="aim">How many notes it was meant to go back (see <see cref="RunUpChoice"/>). The song's start, long notes or a spot being repeated can make it another number.</param>
        /// <param name="cause">Why it went wrong, if that's known (<see cref="UI.MissCauses"/>).</param>
        /// <param name="mark">For a miss by aim, where the cursor was: its kind and how far off, in radii, along the way to the note and to the side
        /// (2026-12-21: to find out from more plays which kinds slowing down fixes); for a slider in follow-circle radii, the way being the ball's.
        /// For a wrong key in mania, the column pressed less the note's.</param>
        /// <param name="stricter">Whether it was hit well enough for anywhere but this part of a Practice map (<see cref="PracticePart.Foundation"/>, <see cref="PracticePart.Accuracy"/>).</param>
        public void Rewound(double from, double missed, double to, double speed, bool first, double? halfClean, bool repeating, bool onlyFirstNote = false, int? aim = null, string? cause = null,
                            bool rule = false, UI.MissMark? mark = null, bool stricter = false)
        {
            // Raw facts only. What they say about how much time the player needs is worked out from this file afterwards, so that can change without changing the game.
            int hit = starts.Count(s => s >= tryFrom && s < missed);
            double gap = missed - starts.Where(s => s < missed).DefaultIfEmpty(missed).Max();
            tryFrom = to;

            int run = starts.Count(s => s >= to && s < missed);

            rewinds++;

            if (foundationAt(missed) is PracticePart foundation)
                foundations[foundation] = foundations.GetValueOrDefault(foundation) + 1;

            if (!stricter && beatmap.PracticeParts.PartAt(missed) is PracticePart missedIn)
                partsMissed.Add(missedIn);

            if (first && !onlyFirstNote && !ended)
                missedAtFirst.Add(missed);

            if (first && !repeating)
            {
                firstMisses++;
                partAt(missed).Missed++;
            }

            // What's practised after the map isn't part of the play, so it has names of its own.
            writeAt(missed, new { t = ended ? "backRewind" : "rewind", id, real = round(seconds), from = round(from), missed = round(missed), to = round(to), run, aim, speed, first, tried = firstTries, hit, gap = round(gap), halfClean = percent(halfClean), repeating, onlyFirstNote, hold = roundOrNull(Hold), cause,
                rule = rule ? true : (bool?)null, aimKind = mark?.Aim?.Kind, aimAlong = mark?.Aim is { } a ? Math.Round(a.Along, 2) : (double?)null,
                aimSide = mark?.Aim is { } s ? Math.Round(s.Sideways, 2) : (double?)null, aimSlider = mark?.Slider == true ? true : (bool?)null, wrongBy = mark?.WrongBy, offBy = mark?.OffBy is double off ? Math.Round(off) : (double?)null,
                cursorCame = mark?.CursorCame is double came && double.IsFinite(came) ? Math.Round(came) : (double?)null, leftLate = mark?.LeftLate is double late ? Math.Round(late) : (double?)null, says = mark?.Says, times = mark?.Times,
                // The rewind can be for the other note of two.
                marked = mark?.NoteTime is double on && Math.Abs(on - missed) >= 1 ? round(on) : (double?)null }, first, stricter);
        }

        /// <summary>
        /// The notes from one time to another are somewhere else for the next try (<see cref="ModRewindRandom"/>), so whether that teaches more than trying them again where they were can be told
        /// from the record (2026-12-24: "make it so it gets data from random rewind mod").
        /// </summary>
        /// <param name="from">The first note that moved.</param>
        /// <param name="to">The last one.</param>
        /// <param name="sameFrom">From when on it's still the same pattern, if what leads up to that is another one now.</param>
        /// <param name="missed">The note that went wrong, if that was over and over: then the way into it can be another one than the map's.</param>
        /// <param name="others">Whether this is one of the places that get other ways. The rest are what they're compared with.</param>
        /// <param name="other">What the way into it is now, if it's another one (<see cref="NotesMoved.Other"/>).</param>
        public void Moved(double from, double to, double? sameFrom = null, double? missed = null, bool? others = null, string? other = null)
            => writeAt(from, new { t = "moved", id, real = round(seconds), from = round(from), to = round(to), notes = starts.Count(s => s >= from && s <= to), sameFrom = roundOrNull(sameFrom), missed = roundOrNull(missed), others, other });

        /// <summary>
        /// Something went wrong without missing a note, and the map played on (see <see cref="Slips"/>). It counts as a miss for how the notes went.
        /// </summary>
        /// <param name="from">When it happened.</param>
        /// <param name="missed">The time of the note.</param>
        /// <param name="speed">The speed it was played at.</param>
        /// <param name="first">Whether it was the first try in this play.</param>
        /// <param name="repeating">Whether a spot is being repeated.</param>
        /// <param name="cause">Why it went wrong, if that's known (<see cref="UI.MissCauses"/>).</param>
        public void Slipped(double from, double missed, double speed, bool first, bool repeating, string? cause = null, bool rule = false)
        {
            if (first && !ended)
                missedAtFirst.Add(missed);

            if (first && !repeating)
            {
                firstMisses++;
                partAt(missed).Missed++;
            }

            writeAt(missed, new { t = ended ? "backSlip" : "slip", id, real = round(seconds), from = round(from), missed = round(missed), speed, first, tried = firstTries, repeating, cause, rule = rule ? true : (bool?)null }, first);
        }

        /// <summary>
        /// The spots learnt in an earlier play that this is the first return to, so it can be told later what was left of them (<see cref="PracticeHistory.FirstReturns"/>).
        /// </summary>
        /// <param name="places">The map each is in, where it is there, the speed it was learnt at, and whether it's no faster than that now. The rest are what those are compared with.</param>
        public void Returns(IReadOnlyCollection<(string map, double start, double end, double speed, bool slower)> places)
        {
            if (places.Count > 0)
                write(new { t = "returns", id, places = places.Select(p => new { map = p.map, start = round(p.start), end = round(p.end), speed = Math.Round(p.speed, 4), p.slower }) });
        }

        /// <summary>
        /// A note was missed after one that was late (<see cref="LateLead"/>).
        /// </summary>
        /// <param name="late">The late one.</param>
        /// <param name="missed">The one missed.</param>
        /// <param name="strict">Whether it may not be late again while its spot is repeated. The rest are what those are compared with.</param>
        public void LateBefore(double late, double missed, bool strict)
            => writeAt(late, new { t = "chain", id, real = round(seconds), late = round(late), missed = round(missed), strict }, false);

        /// <summary>
        /// The map plays faster or slower from here, outside of a spot being repeated.
        /// </summary>
        public void SpeedChanged(double at, double speed)
            => write(new { t = "speed", id, real = round(seconds), at = round(at), speed, tried = firstTries });

        /// <summary>
        /// The places which the map slows down for because of earlier plays, and the share of its speed there.
        /// </summary>
        public void SlowsDownAt(IEnumerable<(double start, double end, double share)> places)
        {
            double[][] all = places.Select(p => new[] { round(p.start), round(p.end), Math.Round(p.share, 3) }).ToArray();

            if (all.Length > 0)
                write(new { t = "hard", id, places = all });
        }

        /// <summary>
        /// Call with the other maps whose plays counted, because they have a part in common with this one (see <see cref="SharedNotes"/>).
        /// </summary>
        public void Shares(IReadOnlyDictionary<string, SharedNotes> maps)
        {
            if (maps.Count > 0)
                write(new { t = "shares", id, with = maps.Keys.ToArray() });
        }

        /// <summary>
        /// How hard each note is next to the rest of the map (see <see cref="MeasuredMapSpeed.Demands"/>). With mods like Random that can't be told from the map later.
        /// </summary>
        /// <param name="demands">The demand of each note.</param>
        /// <param name="effort">How much effort the whole map takes (see <see cref="MeasuredMapSpeed.Effort"/>), to compare it with other maps.</param>
        /// <param name="rate">How fast the mods play it when the speed is 1.</param>
        public void Demands(IEnumerable<double> demands, double? effort, double rate)
            => write(new { t = "demands", id, effort = effort == null ? (double?)null : Math.Round(effort.Value, 3), rate, of = demands.Select(d => Math.Round(d, 2)).ToArray() });

        /// <summary>
        /// A spot starts being repeated. Its intervals are between the starts of notes one after another, at the music's normal speed.
        /// </summary>
        /// <param name="start">Where each pass starts.</param>
        /// <param name="end">Where each pass ends.</param>
        /// <param name="nextSpeed">The speed of the next pass.</param>
        /// <param name="halfClean">The <see cref="StuckSpots.HalfCleanSpeed"/>.</param>
        /// <param name="fullSpeed">The <see cref="StuckSpots.FullSpeed"/>.</param>
        /// <param name="later">Whether it's left early, to come back to after the map (<see cref="StuckSpots.ForLater"/>).</param>
        public void Stuck(double start, double end, double nextSpeed, double? halfClean, double fullSpeed, bool? later = null)
        {
            stuckUntil.Add(end);

            var notes = starts.Where(s => s >= start && s < end).ToList();
            double? tightest = notes.Count < 2 ? null : notes.Zip(notes.Skip(1), (a, b) => b - a).Min();

            writeAt(start, new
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
                later,
            });
        }

        /// <summary>
        /// A spot is left early. It counts as still to be learnt until <see cref="DoneComingBack"/> says otherwise, or a later play gets past it.
        /// </summary>
        public void Left(double start, double end)
            => writeAt(start, new { t = "left", id, real = round(seconds), start = round(start), end = round(end) });

        /// <summary>
        /// After the map, a spot that was left early is played again.
        /// </summary>
        public void CameBack(double start, double end, double nextSpeed, double? halfClean, double fullSpeed)
        {
            tryFrom = start;
            writeAt(start, new { t = "back", id, real = round(seconds), start = round(start), end = round(end), next = nextSpeed, halfClean = percent(halfClean), full = fullSpeed });
        }

        /// <summary>
        /// That's enough of a spot that was come back to.
        /// </summary>
        public void DoneComingBack(double start, double end, bool learnt)
            => writeAt(start, new { t = "backDone", id, real = round(seconds), start = round(start), end = round(end), learnt });

        /// <summary>
        /// A clean pass at a spot being repeated. The next speed is null once it's learnt and the map goes on.
        /// </summary>
        /// <param name="from">How far it had got.</param>
        /// <param name="to">Where the next pass starts.</param>
        /// <param name="speed">The speed it was played at.</param>
        /// <param name="nextSpeed">The speed of the next pass.</param>
        /// <param name="halfClean">The estimated speed of <see cref="StuckSpots.HalfCleanSpeed"/>.</param>
        /// <param name="inARow">How many clean passes in a row there have been at full speed.</param>
        /// <param name="needed">How many the spot needs, if that was chosen (see <see cref="CleanPassChoice"/>).</param>
        /// <param name="chance">How likely a clean pass at full speed was then.</param>
        public void Passed(double from, double? to, double speed, double? nextSpeed, double? halfClean, int inARow, int? needed, double? chance)
        {
            tryFrom = to ?? from;
            writeAt(from, new { t = ended ? "backClean" : "clean", id, real = round(seconds), from = round(from), to = to == null ? (double?)null : round(to.Value), speed, next = nextSpeed, halfClean = percent(halfClean), inARow, needed, chance = percent(chance) });
        }

        /// <param name="finished">Whether the map was played to its end.</param>
        /// <param name="mapSpeed">The <see cref="MeasuredMapSpeed.Estimate"/>, if easy parts were sped up.</param>
        /// <param name="topSpeed">The <see cref="MeasuredMapSpeed.KeptUp"/>, if easy parts were sped up.</param>
        /// <param name="usualSpeed">The <see cref="MeasuredMapSpeed.UsualSpeed"/>, if easy parts were sped up.</param>
        /// <param name="predictedMisses">The <see cref="MeasuredMapSpeed.PredictedMisses"/>.</param>
        /// <param name="misses">The <see cref="MeasuredMapSpeed.Misses"/> there really were.</param>
        /// <param name="maps">The <see cref="PracticeMapSpeed.KeptUpOn"/> of a map made of parts of others.</param>
        /// <param name="update">Whether the player didn't stop, but the map is made again (<see cref="PracticeMapUpdate"/>).</param>
        public void End(bool finished, double? mapSpeed = null, double? topSpeed = null, double? usualSpeed = null, double? predictedMisses = null, int? misses = null,
                        IEnumerable<(string map, double speed, int notesBetweenMisses)>? maps = null, bool update = false)
        {
            if (ended)
                return;

            ended = true;

            write(new { t = "end", id, real = round(seconds), rewinds, tried = firstTries, firstMisses, reached = tried.Count == 0 ? (double?)null : round(furthest), finished, foundations = foundationsReached(finished), update = update ? true : (bool?)null, mapSpeed = percent(mapSpeed), topSpeed = percent(topSpeed), usualSpeed = percent(usualSpeed), predictedMisses = roundOrNull(predictedMisses), misses, maps = maps?.Select(m => new { m.map, topSpeed = percent(m.speed), between = m.notesBetweenMisses }), hold = roundOrNull(Hold), parts = parts.Select(p => describe(p.Key, p.Value)) });

            write(new
            {
                t = "notes",
                id,
                ruleset = rulesetName,
                // When each note starts and ends, so what's around a try can be told: a held one, a pause, the rhythm changing.
                objects = beatmap.HitObjects.Select(h => new[] { round(h.StartTime), round(h.GetEndTime()) }),
                tries = firstTryResults,
                places = firstTryPlaces.All(p => p == null) ? null : firstTryPlaces,
                // What a place is measured by: the size of the circles, or how many columns there are.
                radius = rulesetName == "osu" ? Math.Round(54.4 - 4.48 * beatmap.Difficulty.CircleSize, 1) : (double?)null,
                keys = beatmap.HitObjects.Any(h => h is IHasColumn) ? beatmap.HitObjects.OfType<IHasColumn>().Max(h => h.Column) + 1 : (int?)null,
                off = firstTryOffs.Count == 0 ? null : firstTryOffs,
                again = triedAgain.Count == 0 ? null : triedAgain,
            }, NOTES_FILENAME);

            if (presses.Count > 0)
                write(new { t = "presses", id, ruleset = rulesetName, presses }, PRESSES_FILENAME);
        }

        /// <summary>
        /// Where a note is: its column in mania, 1 for a rim and 0 for the centre in taiko, how far right in catch, and in osu! how far right and down, for a slider with the same of its end.
        /// Null for what has no place, like a spinner.
        /// </summary>
        private int[]? placeOf(HitObject hitObject)
        {
            hitObject = partOf.GetValueOrDefault(hitObject, hitObject);

            if (hitObject is IHasColumn inColumn)
                return new[] { inColumn.Column };

            if (hitObject is IHasDuration && hitObject is not IHasPath)
                return null;

            if (rulesetName == "taiko")
                return hitObject is IHasPath ? null : new[] { hitObject.Samples.Any(s => s.Name is HitSampleInfo.HIT_CLAP or HitSampleInfo.HIT_WHISTLE) ? 1 : 0 };

            if (hitObject is not IHasPosition at)
                return null;

            if (rulesetName != "osu")
                return new[] { (int)Math.Round(at.X) };

            int x = (int)Math.Round(at.X), y = (int)Math.Round(at.Y);

            if (hitObject is not IHasPathWithRepeats slider)
                return new[] { x, y };

            Vector2 end = slider.CurvePositionAt(1);
            return new[] { x, y, (int)Math.Round(at.X + end.X), (int)Math.Round(at.Y + end.Y) };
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

        private static double? percent(double? speed) => speed == null ? null : Math.Round(speed.Value, 6);

        private static double? roundOrNull(double? value) => value == null ? null : round(value.Value);

        private static double round(double value) => Math.Round(value, 1);

        /// <summary>
        /// Keeps lines until <see cref="Flush"/> or <see cref="End"/>, for a play that writes one for every miss (<see cref="Screens.Play.NormalPlayRecord"/>):
        /// opening the file for each could make it stutter.
        /// </summary>
        public bool WritesAtEnd { get; init; }

        /// <summary>
        /// Writes what <see cref="WritesAtEnd"/> kept.
        /// </summary>
        public void Flush() => write(null);

        /// <summary>
        /// What came before the miss of a rewind: [when the note is, ms off] of the notes before it, and [when, x, y] of the cursor or the catcher.
        /// </summary>
        public void LedUpTo(double missedTime, double speed, string? cause, UI.LeadUp lead)
        {
            var way = new List<double[]>();
            double last = double.NegativeInfinity;

            foreach (var (time, at) in lead.Way)
            {
                // Every 8 ms says all there is to a movement of the hand.
                if (time - last < 8)
                    continue;

                last = time;
                way.Add(new[] { Math.Round(time), Math.Round(at.X, 1), Math.Round(at.Y, 1) });
            }

            write(new
            {
                t = "lead",
                id,
                missed = Math.Round(missedTime, 1),
                speed = Math.Round(speed, 4),
                cause,
                notes = lead.Notes.Select(n => new[] { Math.Round(n.note.StartTime, 1), Math.Round(n.offBy, 1) }),
                way = way.Count == 0 ? null : way,
            }, LEAD_FILENAME);
        }

        /// <summary>
        /// In a line about a place where only perfect was good enough (<see cref="PracticePart.Foundation"/>): it's not for what's learnt about the player from their misses.
        /// </summary>
        public const string FOR_SS = "\"forSS\":true";

        /// <summary>
        /// Whether the foundations in the map have to be done perfectly. That's only so where what's too hard gets slower.
        /// </summary>
        public bool NeedsSS { get; init; }

        /// <summary>
        /// How many times each foundation went back.
        /// </summary>
        private readonly Dictionary<PracticePart, int> foundations = new Dictionary<PracticePart, int>();

        private PracticePart? foundationAt(double time) => NeedsSS && beatmap.PracticeParts.PartAt(time) is { Foundation: true } part ? part : null;

        /// <summary>
        /// The foundations that were played, for <see cref="PracticeSpots.Foundations"/>: whether they were done to the end, and how many times they went back until then.
        /// </summary>
        private object[]? foundationsReached(bool finished)
        {
            if (!NeedsSS)
                return null;

            var reached = beatmap.PracticeParts.Where(p => p.Foundation && furthest >= p.At - 1).ToList();

            return reached.Count == 0 ? null : reached.Select(p => (object)new
            {
                map = p.Map, start = p.Start, end = p.End, rewinds = foundations.GetValueOrDefault(p),
                // Something after it was tried, so it was over.
                done = furthest > p.End + p.Shift + 1 || finished,
            }).ToArray();
        }

        /// <param name="place">Where it's about.</param>
        /// <param name="line">What to write.</param>
        /// <param name="missed">Whether a note was missed at its first try, which says as much there as anywhere.</param>
        /// <param name="stricter">For a miss, whether it's only one because the part is stricter than others. What isn't about one miss is, as long as nothing else was missed there.</param>
        private void writeAt(double place, object line, bool missed = false, bool? stricter = null)
        {
            bool onlyAccuracy = beatmap.PracticeParts.PartAt(place) is { Accuracy: not null } part && (stricter ?? (part.AccurateAfterMiss != true && !partsMissed.Contains(part)));

            if (missed || (foundationAt(place) == null && !onlyAccuracy))
            {
                write(line);
                return;
            }

            var marked = JObject.FromObject(line);
            marked["forSS"] = true;
            write(marked);
        }

        private void write(object? line, string file = FILENAME)
        {
            try
            {
                lock (write_lock)
                {
                    if (file != FILENAME)
                    {
                        using (var notesStream = storage.GetStream(file, FileAccess.Write, FileMode.Append))
                        using (var notesWriter = new StreamWriter(notesStream))
                            notesWriter.Write(JsonConvert.SerializeObject(line, Formatting.None) + "\n");

                        return;
                    }

                    if (line != null)
                    {
                        unwritten.Add(JsonConvert.SerializeObject(line, Formatting.None) + "\n");

                        if (WritesAtEnd && !ended)
                            return;
                    }

                    if (unwritten.Count == 0)
                        return;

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
