// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Legacy;
using osu.Game.Rulesets.Objects.Types;
using osuTK;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Something about how notes follow each other that some players find harder than others do.
    /// </summary>
    public enum NotePattern
    {
        Streams,
        Bursts,
        BigJumps,
        SharpTurns,
        NotesAfterSliders,
        Sliders,
        RepeatingSliders,
        FastSliders,
        StackedNotes,
        RhythmChanges,
        Chords,
        Jacks,
        NotesWhileHolding,
        LongNotes,
        ColourChanges,
        OneColourRuns,
        DirectionChanges,
    }

    /// <summary>
    /// Tells which <see cref="NotePattern"/>s the notes of a map belong to, from the map alone.
    /// </summary>
    public static class NotePatterns
    {
        /// <summary>
        /// Notes which start this close together are one, like a chord.
        /// </summary>
        private const double same_time = 10;

        /// <summary>
        /// How many notes in a row at a quarter of a beat make a stream, and not just a burst.
        /// </summary>
        private const int stream_length = 5;

        /// <summary>
        /// How far apart two notes have to be for a big jump, in circles next to each other.
        /// </summary>
        private const double big_jump = 2.5;

        /// <summary>
        /// Notes closer together than this, in circles, lie on top of each other.
        /// </summary>
        private const double stacked = 0.3;

        /// <summary>
        /// The time between notes has to change by this much for another rhythm.
        /// </summary>
        private const double other_rhythm = 1.4;

        /// <summary>
        /// Patterns which Random leaves as they are. It puts the notes of osu! elsewhere but keeps how far apart they are, and swaps the columns of mania.
        /// </summary>
        public static bool SurvivesRandom(NotePattern pattern) => pattern != NotePattern.SharpTurns && pattern != NotePattern.DirectionChanges;

        /// <param name="beatmap">The map, as it's played.</param>
        /// <param name="ruleset">The ruleset's <see cref="RulesetInfo.OnlineID"/>.</param>
        /// <returns>For each time something has to be hit, the patterns it belongs to.</returns>
        public static IReadOnlyDictionary<double, NotePattern[]> Of(IBeatmap beatmap, int ruleset)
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
            double[] gaps = notes.Select((n, i) => i == 0 ? double.PositiveInfinity : n.StartTime - notes[i - 1].StartTime).ToArray();
            double[] beats = notes.Select(n => beatmap.ControlPointInfo.TimingPointAt(n.StartTime).BeatLength).ToArray();
            int[] runs = runsOf(gaps, beats);

            float diameter = 128 * LegacyRulesetExtensions.CalculateScaleFromCircleSize(beatmap.Difficulty.CircleSize);
            var result = new Dictionary<double, NotePattern[]>();

            for (int i = 0; i < notes.Length; i++)
            {
                var found = new HashSet<NotePattern>();

                if (runs[i] >= stream_length)
                    found.Add(NotePattern.Streams);
                else if (runs[i] >= 2)
                    found.Add(NotePattern.Bursts);

                if (i >= 2 && gaps[i] <= beats[i] * 1.1 && Math.Max(gaps[i] / gaps[i - 1], gaps[i - 1] / gaps[i]) >= other_rhythm)
                    found.Add(NotePattern.RhythmChanges);

                switch (ruleset)
                {
                    case 0:
                        addOsu(i, found);
                        break;

                    case 1:
                        addTaiko(i, found);
                        break;

                    case 2:
                        addCatch(i, found);
                        break;

                    case 3:
                        addMania(i, found);
                        break;
                }

                foreach (var o in groups[i])
                    result[o.StartTime] = found.ToArray();
            }

            return result;

            void addOsu(int i, HashSet<NotePattern> found)
            {
                if (notes[i] is IHasPathWithRepeats slider)
                {
                    found.Add(NotePattern.Sliders);

                    if (slider.RepeatCount > 0)
                        found.Add(NotePattern.RepeatingSliders);

                    // As fast as a big jump in half a beat.
                    if (slider.Duration > 0 && slider.Distance * slider.SpanCount() / slider.Duration * beats[i] / 2 >= big_jump * diameter)
                        found.Add(NotePattern.FastSliders);
                }

                if (i == 0 || gaps[i] > beats[i] * 1.1)
                    return;

                double distance = (positionOf(notes[i]) - endOf(notes[i - 1])).Length / diameter;

                if (notes[i - 1] is IHasPath && notes[i].StartTime - notes[i - 1].GetEndTime() <= beats[i] * 0.55)
                    found.Add(NotePattern.NotesAfterSliders);

                if (distance >= big_jump && gaps[i] <= beats[i] * 0.55)
                    found.Add(NotePattern.BigJumps);

                if (distance <= stacked)
                    found.Add(NotePattern.StackedNotes);

                if (i < 2 || distance < 1 || gaps[i - 1] > beats[i] * 1.1)
                    return;

                var before = positionOf(notes[i - 1]) - endOf(notes[i - 2]);
                var after = positionOf(notes[i]) - endOf(notes[i - 1]);

                // Back less than 60 degrees from where it came.
                if (before.Length >= diameter && Vector2.Dot(before.Normalized(), after.Normalized()) < -0.5f)
                    found.Add(NotePattern.SharpTurns);
            }

            void addTaiko(int i, HashSet<NotePattern> found)
            {
                if (i == 0 || runs[i] < 2 || notes[i] is IHasDuration || notes[i - 1] is IHasDuration)
                    return;

                if (isRim(notes[i]) != isRim(notes[i - 1]))
                    found.Add(NotePattern.ColourChanges);
                else if (i >= 2 && runs[i] >= 4 && isRim(notes[i - 1]) == isRim(notes[i - 2]))
                    found.Add(NotePattern.OneColourRuns);

                static bool isRim(HitObject o) => o.Samples.Any(s => s.Name == HitSampleInfo.HIT_CLAP || s.Name == HitSampleInfo.HIT_WHISTLE);
            }

            void addCatch(int i, HashSet<NotePattern> found)
            {
                if (notes[i] is IHasPath)
                    found.Add(NotePattern.Sliders);

                if (i == 0 || gaps[i] > beats[i] * 1.1)
                    return;

                float distance = xOf(notes[i]) - xOf(notes[i - 1]);

                if (Math.Abs(distance) / diameter >= big_jump && gaps[i] <= beats[i] * 0.55)
                    found.Add(NotePattern.BigJumps);

                if (i >= 2 && gaps[i - 1] <= beats[i] * 1.1 && Math.Abs(distance) >= diameter && distance * (xOf(notes[i - 1]) - xOf(notes[i - 2])) < 0)
                    found.Add(NotePattern.DirectionChanges);
            }

            void addMania(int i, HashSet<NotePattern> found)
            {
                if (groups[i].Count > 1)
                    found.Add(NotePattern.Chords);

                if (groups[i].Any(o => o.GetEndTime() - o.StartTime > same_time))
                    found.Add(NotePattern.LongNotes);

                if (i == 0)
                    return;

                if (gaps[i] <= beats[i] * 0.55 && groups[i].Select(columnOf).Intersect(groups[i - 1].Select(columnOf)).Any())
                    found.Add(NotePattern.Jacks);

                for (int j = i - 1; j >= Math.Max(0, i - 16); j--)
                {
                    if (groups[j].Any(o => o.GetEndTime() > notes[i].StartTime + same_time))
                        found.Add(NotePattern.NotesWhileHolding);
                }
            }
        }

        /// <summary>
        /// For each note, how many in a row there are at about a quarter of a beat.
        /// </summary>
        private static int[] runsOf(double[] gaps, double[] beats)
        {
            int[] runs = Enumerable.Repeat(1, gaps.Length).ToArray();

            for (int i = 1; i < gaps.Length; i++)
            {
                int first = i - 1;

                while (i < gaps.Length && gaps[i] <= beats[i] * 0.3)
                    i++;

                if (i - first < 2)
                    continue;

                for (int j = first; j < i; j++)
                    runs[j] = i - first;
            }

            return runs;
        }

        private static Vector2 positionOf(HitObject o) => (o as IHasPosition)?.Position ?? Vector2.Zero;

        private static Vector2 endOf(HitObject o) => positionOf(o) + ((o as IHasPathWithRepeats)?.CurvePositionAt(1) ?? Vector2.Zero);

        private static float xOf(HitObject o) => (o as IHasXPosition)?.X ?? 0;

        private static int columnOf(HitObject o) => (o as IHasColumn)?.Column ?? 0;
    }
}
