// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Legacy;
using osu.Game.Rulesets.Objects.Types;
using osuTK;

namespace osu.Game.Beatmaps
{
    /// <summary>
    /// A map with a fixed number of columns.
    /// </summary>
    public interface IBeatmapWithColumns
    {
        int TotalColumns { get; }
    }

    /// <summary>
    /// Puts parts of many maps one after another into a single one, each with its own music, rhythm and settings.
    /// </summary>
    public static class PracticeMapBuilder
    {
        /// <summary>
        /// The music plays for a measure before the first note of a part (or the beats of <see cref="Source.CountIn"/>), so the player hears the rhythm, but not for longer
        /// than this, in milliseconds.
        /// </summary>
        private const double most_lead = 2000;

        /// <summary>
        /// The least of the music after the last note of a part.
        /// </summary>
        private const double least_tail = 300;

        /// <param name="Spot">What to take from the map.</param>
        /// <param name="Playable">The map, as it's played in the ruleset without mods, apart from the <see cref="PracticeSpots.Spot.Random"/> of the spot. Its objects are moved, so it can't be used for anything else.</param>
        /// <param name="AudioOffset">The offset the player chose for the map.</param>
        /// <param name="CountIn">How many beats of its music the part starts with before its first note (<see cref="PracticeSpots.CountIn"/>), never less than it takes that
        /// note to come into sight. Null for a measure.</param>
        public record Source(PracticeSpots.Spot Spot, IBeatmap Playable, double AudioOffset = 0, int? CountIn = null);

        /// <summary>
        /// A piece of a song.
        /// </summary>
        /// <param name="Map">The hash of the map whose song it is.</param>
        /// <param name="From">Where it starts in the song.</param>
        /// <param name="To">Where it ends in the song.</param>
        /// <param name="At">When it starts here.</param>
        /// <param name="FadeIn">How long it takes to get to its full volume.</param>
        /// <param name="FadeOut">How long it takes to go silent at the end.</param>
        public record Clip(string Map, double From, double To, double At, double FadeIn, double FadeOut);

        /// <summary>
        /// How long a part takes, with the music before and after it.
        /// </summary>
        public static double LengthOf(Source source)
        {
            var objects = objectsOf(source);

            if (objects.Count == 0)
                return 0;

            double start = leadInFor(source.Playable, objects[0], source.CountIn).start;
            double end = objects.Max(o => o.GetEndTime());

            return end - start + tailAt(source.Playable, end);
        }

        /// <param name="sources">What to put in, in order.</param>
        /// <param name="ruleset">The ruleset they're for.</param>
        /// <param name="at">When each of them starts, to leave room for what's between them. Right after each other if null.</param>
        public static (Beatmap beatmap, IReadOnlyList<Clip> clips, double length) Build(IReadOnlyList<Source> sources, RulesetInfo ruleset, IReadOnlyList<double>? at = null)
        {
            var result = new Beatmap { BeatmapInfo = { Ruleset = ruleset } };
            var parts = new List<PracticePart>();
            var clips = new List<Clip>();
            var objects = new List<(HitObject hitObject, PracticePart part)>();
            var scrolls = new List<(double time, double speed, bool kiai, Source source)>();
            double now = 0;

            sources = sources.Where(s => objectsOf(s).Count > 0).ToList();

            if (sources.Count == 0)
                return (result, clips, 0);

            result.Difficulty = middleOf(sources.Select(s => s.Playable).ToList(), ruleset);

            foreach (var source in sources)
            {
                var playable = source.Playable;
                var here = objectsOf(source);

                // What's still held from before isn't there, as it would have to be pressed first.
                var (from, beats, measure) = leadInFor(playable, here[0], source.CountIn);
                double lastEnd = here.Max(o => o.GetEndTime());
                double to = lastEnd + tailAt(playable, lastEnd);

                if (at != null)
                    now = at[parts.Count];

                // A whole number, as what's written to the file is cut off after a few digits.
                double shift = Math.Ceiling(now - from);
                double startsAt = from + shift;

                var part = new PracticePart(source.Spot.Map, here[0].StartTime, here.Max(o => o.StartTime), here[0].StartTime + shift, settingsOf(playable, result.Difficulty, ruleset), source.Spot.Chosen, source.Spot.Random,
                    source.CountIn != null && beats < measure ? beats : null, source.Spot.Predicted, source.Spot.Timing, source.Spot.UsualNotBest, source.Spot.Jumps);
                parts.Add(part);

                // The time in the song is the one in the map without what the player set for it.
                // Faded in over a beat at most, so a short count-in can still be heard.
                double fadeIn = Math.Min((here[0].StartTime - from) / 2, playable.ControlPointInfo.TimingPointAt(here[0].StartTime).BeatLength);
                clips.Add(new Clip(source.Spot.Map, from - source.AudioOffset, to - source.AudioOffset, startsAt, fadeIn, to - lastEnd));

                addTiming(playable.ControlPointInfo, from, to, shift);

                var atStart = playable.ControlPointInfo.EffectPointAt(from);
                scrolls.Add((startsAt, atStart.ScrollSpeed, atStart.KiaiMode, source));
                scrolls.AddRange(playable.ControlPointInfo.EffectPoints.Where(p => p.Time > from && p.Time < to).Select(p => (p.Time + shift, p.ScrollSpeed, p.KiaiMode, source)));

                bool first = true;

                foreach (var hitObject in here)
                {
                    hitObject.StartTime += shift;

                    if (first && hitObject is IHasCombo)
                        setNewCombo(hitObject);

                    first = false;
                    objects.Add((hitObject, part));
                }

                now = to + shift;
            }

            result.PracticeParts = parts;
            result.HitObjects = objects.Select(o => o.hitObject).ToList();

            // How fast notes scroll depends on the whole map in some rulesets, so each part needs what makes it as fast as it was.
            double usualBeat = result.GetMostCommonBeatLength();

            foreach (var (time, speed, kiai, source) in scrolls)
            {
                double ratio = ruleset.OnlineID switch
                {
                    1 => source.Playable.Difficulty.SliderMultiplier / result.Difficulty.SliderMultiplier,
                    3 => source.Playable.GetMostCommonBeatLength() / usualBeat,
                    _ => 1,
                };

                // Made for another ruleset, mania only follows the rhythm.
                bool converted = ruleset.OnlineID == 3 && source.Playable.BeatmapInfo.Ruleset.OnlineID != 3;

                result.ControlPointInfo.Add(time, new EffectControlPoint { ScrollSpeed = (converted ? 1 : speed) * ratio, KiaiMode = kiai });
            }

            foreach (var (hitObject, part) in objects)
                hitObject.ApplyDefaults(result.ControlPointInfo, part.Difficulty);

            return (result, clips, now);

            void addTiming(ControlPointInfo timing, double from, double to, double shift)
            {
                var first = timing.TimingPointAt(from);

                // It starts at a beat, but that isn't always the first one of a measure.
                double measure = first.BeatLength * first.TimeSignature.Numerator;
                double nextMeasure = first.Time + Math.Ceiling((from - first.Time) / measure - 0.001) * measure;
                bool atMeasure = nextMeasure - from < 1;

                add(from, first, !atMeasure);

                if (!atMeasure && nextMeasure < to && timing.TimingPointAt(nextMeasure) == first)
                    add(nextMeasure, first, false);

                foreach (var point in timing.TimingPoints.Where(p => p.Time > from && p.Time < to))
                    add(point.Time, point, point.OmitFirstBarLine);

                void add(double time, TimingControlPoint point, bool omitBarLine)
                    => result.ControlPointInfo.Add(time + shift, new TimingControlPoint { BeatLength = point.BeatLength, TimeSignature = point.TimeSignature, OmitFirstBarLine = omitBarLine });
            }
        }

        /// <summary>
        /// Makes one map out of parts for different game modes. It has a map for each mode (see <see cref="IBeatmap.ModeBeatmaps"/>) with only that mode's parts, while the others have theirs.
        /// Mania parts have a map for each key layout: a mania map has one number of keys.
        /// </summary>
        /// <param name="sources">What to put in with the ruleset it's for, in order.</param>
        /// <param name="ruleset">The ruleset that plays all of them: mania for a mania map of every key layout.</param>
        public static (Beatmap beatmap, IReadOnlyList<Clip> clips, double length) BuildAllModes(IReadOnlyList<(Source source, RulesetInfo ruleset)> sources, RulesetInfo ruleset)
        {
            var timeline = new List<(Source source, RulesetInfo ruleset, double at)>();
            double now = 0;

            foreach (var (source, mode) in sources.Where(s => objectsOf(s.source).Count > 0))
            {
                timeline.Add((source, mode, now));
                now += Math.Ceiling(LengthOf(source)) + 1;
            }

            var modes = timeline.GroupBy(t => (t.ruleset.OnlineID, columns: KeysOf(t.source.Playable, t.ruleset))).OrderBy(g => g.Key.OnlineID).ThenBy(g => g.Key.columns)
                                .Select(g => Build(g.Select(t => t.source).ToList(), g.First().ruleset, g.Select(t => t.at).ToList())).ToList();

            // A mania map is saved with a column for each note: the first, of as many as the most keys.
            bool mania = ruleset.OnlineID == 3;

            var result = new Beatmap
            {
                BeatmapInfo = { Ruleset = ruleset },
                ModeBeatmaps = modes.Select(m => m.beatmap).ToList(),
                PracticeParts = modes.SelectMany(m => m.beatmap.PracticeParts).OrderBy(p => p.At).ToList(),
                // Only to know when there's something to hit. What it is says each mode's own map.
                HitObjects = modes.SelectMany(m => m.beatmap.HitObjects).Select(o => o.StartTime).Distinct().Order()
                                  .Select(t => (HitObject)new ConvertHitCircle { StartTime = t, Position = mania ? Vector2.Zero : new Vector2(256, 192) }).ToList(),
            };

            if (mania)
                result.Difficulty.CircleSize = modes.Select(m => m.beatmap.Difficulty.CircleSize).DefaultIfEmpty(4).Max();

            foreach (var point in modes.SelectMany(m => m.beatmap.ControlPointInfo.TimingPoints).OrderBy(p => p.Time))
                result.ControlPointInfo.Add(point.Time, (TimingControlPoint)point.DeepClone());

            return (result, modes.SelectMany(m => m.clips).OrderBy(c => c.At).ToList(), now);
        }

        /// <summary>
        /// The number of keys of a mania map as it's played (0 in the other modes).
        /// </summary>
        public static int KeysOf(IBeatmap playable, RulesetInfo ruleset) => ruleset.OnlineID == 3 ? (playable as IBeatmapWithColumns)?.TotalColumns ?? 4 : 0;

        /// <summary>
        /// Puts parts in an order to learn them in: what was played the longest time ago first, each after what prepares it, and as few as possible of the same song one after another
        /// (<see cref="PatternChain.Order"/>).
        /// </summary>
        /// <param name="spots">The parts.</param>
        /// <param name="likeliestMissedFirst">Whether the likeliest to be missed at the first try come first (<see cref="PracticeSpots.Spot.Predicted"/>) instead of what was played the
        /// longest time ago: once that's predicted well, the parts the player gets to are those they'd miss (2026-12-20, "the objective its perfect prediction").</param>
        /// <param name="pieceOf">What each part is made of, for what prepares it.</param>
        public static IReadOnlyList<PracticeSpots.Spot> Arrange(IEnumerable<PracticeSpots.Spot> spots, bool likeliestMissedFirst = false,
                                                                Func<PracticeSpots.Spot, PatternChain.Piece>? pieceOf = null)
            => PatternChain.Order((likeliestMissedFirst ? spots.OrderByDescending(s => s.Predicted ?? double.PositiveInfinity) : spots.OrderBy(s => s.LastTried))
                                  .ThenBy(s => s.Map, StringComparer.Ordinal).ThenBy(s => s.Start), pieceOf);

        /// <summary>
        /// The parts that were just played keep their places in the map between them, but come in the order they were played in, so there's the most in between for each
        /// and the one played last is never the first again. Only where each comes the first time: what comes after that has its own order.
        /// </summary>
        /// <param name="parts">The parts of the new map, in order.</param>
        /// <param name="played">What was just played, in order.</param>
        /// <param name="spotOf">Which part it is.</param>
        public static void LongestAgoFirst<T>(IList<T> parts, IReadOnlyList<PracticePart> played, Func<T, PracticeSpots.Spot> spotOf)
        {
            var places = new List<(int place, int lastPlayed)>();

            for (int i = 0; i < parts.Count; i++)
            {
                var spot = spotOf(parts[i]);
                int last = -1;

                for (int p = 0; p < played.Count; p++)
                {
                    if (PartPrediction.IsMostlySame(played[p], spot.Map, spot.Start, spot.End))
                        last = p;
                }

                if (last >= 0 && places.All(p => p.lastPlayed != last))
                    places.Add((i, last));
            }

            var inOrder = places.OrderBy(p => p.lastPlayed).Select(p => parts[p.place]).ToList();

            for (int i = 0; i < places.Count; i++)
                parts[places[i].place] = inOrder[i];
        }

        private static List<HitObject> objectsOf(Source source)
        {
            var playable = source.Playable;
            var sorted = playable.HitObjects.OrderBy(o => o.StartTime).ToList();
            var here = sorted.Where(o => o.StartTime >= source.Spot.Start - 1 && o.StartTime <= source.Spot.End + 1).ToList();

            if (here.Count == 0)
                return here;

            // One of these is only as long as it was chosen to be.
            if (source.Spot.Chosen != null)
                return here;

            // A note or two after it, as in the map there's no time to rest after the hard one either.
            double beat = playable.ControlPointInfo.TimingPointAt(source.Spot.End).BeatLength;
            here.AddRange(sorted.Where(o => o.StartTime > source.Spot.End + 1 && o.StartTime <= source.Spot.End + beat * 1.05));

            return here;
        }

        /// <summary>
        /// When the music starts for a part: at a beat, about a measure (or <paramref name="countIn"/> beats) before its first note, and early enough to see that one coming.
        /// </summary>
        /// <returns>When it starts, how many beats that is before the note, and how many beats a measure has there.</returns>
        private static (double start, int beats, int measure) leadInFor(IBeatmap playable, HitObject first, int? countIn)
        {
            var timing = playable.ControlPointInfo.TimingPointAt(first.StartTime);
            double approach = (first as IHasTimePreempt)?.TimePreempt ?? 0;
            int measure = timing.TimeSignature.Numerator;
            double lead = Math.Max(approach, Math.Min(timing.BeatLength * Math.Clamp(countIn ?? measure, 1, measure), most_lead));
            double beats = Math.Ceiling(lead / timing.BeatLength - 0.1);

            // Counted from the note instead of the timing, notes aren't always on a beat.
            double start = timing.Time + Math.Round((first.StartTime - timing.Time) / timing.BeatLength) * timing.BeatLength - beats * timing.BeatLength;

            if (first.StartTime - start < approach)
            {
                start -= timing.BeatLength;
                beats++;
            }

            return (start, (int)beats, measure);
        }

        /// <summary>
        /// When the music of a part is over. That of the next one starts right after it.
        /// </summary>
        public static double EndOfMusic(IBeatmap beatmap, PracticePart part)
        {
            double lastEnd = beatmap.HitObjects.Where(o => part.Contains(o.StartTime)).Select(o => o.GetEndTime()).Append(part.End + part.Shift).Max();
            return lastEnd + tailAt(beatmap, lastEnd);
        }

        private static double tailAt(IBeatmap playable, double end) => Math.Clamp(playable.ControlPointInfo.TimingPointAt(end).BeatLength, least_tail, most_lead / 2);

        private static void setNewCombo(HitObject hitObject)
        {
            if (hitObject is IHasComboInformation combo)
                combo.NewCombo = true;
        }

        /// <summary>
        /// The settings that count for the map as a whole, in the middle of those of all parts.
        /// </summary>
        private static BeatmapDifficulty middleOf(IReadOnlyList<IBeatmap> maps, RulesetInfo ruleset)
        {
            float middle(Func<BeatmapDifficulty, float> setting) => maps.Select(m => setting(m.Difficulty)).Order().ElementAt(maps.Count / 2);

            return new BeatmapDifficulty
            {
                DrainRate = middle(d => d.DrainRate),
                CircleSize = ruleset.OnlineID == 3 ? (maps[0] as IBeatmapWithColumns)?.TotalColumns ?? 4 : middle(d => d.CircleSize),
                OverallDifficulty = middle(d => d.OverallDifficulty),
                ApproachRate = middle(d => d.ApproachRate),
                SliderMultiplier = maps.Select(m => m.Difficulty.SliderMultiplier).Order().ElementAt(maps.Count / 2),
                SliderTickRate = 1,
            };
        }

        private static BeatmapDifficulty settingsOf(IBeatmap playable, BeatmapDifficulty whole, RulesetInfo ruleset)
        {
            var settings = new BeatmapDifficulty
            {
                DrainRate = playable.Difficulty.DrainRate,
                CircleSize = playable.Difficulty.CircleSize,
                OverallDifficulty = playable.Difficulty.OverallDifficulty,
                ApproachRate = playable.Difficulty.ApproachRate,
                SliderMultiplier = playable.Difficulty.SliderMultiplier,
                SliderTickRate = playable.Difficulty.SliderTickRate,
            };

            switch (ruleset.OnlineID)
            {
                // The length of a drum roll is read with the map's.
                case 1:
                    settings.SliderMultiplier = whole.SliderMultiplier;
                    break;

                // There's only one catcher, and only one number of columns.
                case 2:
                case 3:
                    settings.CircleSize = whole.CircleSize;
                    break;
            }

            return settings;
        }
    }
}
