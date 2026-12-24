// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Finds where a rewind lands from the music itself instead of a fixed time: a few notes before the missed one, at the start of the pattern it belongs to if that's near.
    /// </summary>
    /// <remarks>
    /// From 1,700 recorded rewinds: how long the run-up was made no clear difference to whether the note was hit on the next try, or in the next play. But a quarter of the time played went
    /// to notes which had just been hit, and with a long run-up the missed note wasn't even reached again nearly half of the time. So it's kept as short as the pattern allows, for more tries in the same time.
    /// Starting in a narrow gap is fine too, as the notes before it don't come back and the music starts some time before it (see <see cref="CountIn"/>).
    /// </remarks>
    public static class RunUp
    {
        /// <summary>
        /// Notes which start this close together count as one, like a chord.
        /// </summary>
        private const double same_time = 10;

        /// <summary>
        /// A pattern starts after a gap this much longer than the usual one around it.
        /// </summary>
        private const double longer_gap = 1.4;

        /// <summary>
        /// The count-in before the first note is as long as the gap between notes there, within these limits. In real time.
        /// </summary>
        private const double least_count_in = 100;

        private const double most_count_in = 300;

        /// <summary>
        /// The least space before a note to land in at all, in real time.
        /// </summary>
        private const double least_space = 30;

        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="missedTime">The start time of the object that was missed, which may be a tick inside a long object.</param>
        /// <param name="notes">How many notes to play before the missed one, if <paramref name="longest"/> allows it. Up to twice as many if a pattern starts there.</param>
        /// <param name="longest">How long the run-up may take, in real time. One note is always played before the missed one though, and it's never started inside a long object.</param>
        /// <param name="speed">The speed of the music.</param>
        /// <param name="earlierLandings">Where earlier rewinds in this play landed. A rewind doesn't go back past the latest one of these which still leaves enough notes before the missed one:
        /// those were already fine places to restart, and going further back than one feels random.</param>
        /// <param name="staysDone">Whether a long object doesn't have to be played again, so the rewind can land inside it.</param>
        /// <param name="fromPattern">Whether to go further back if a pattern starts there.</param>
        /// <param name="rest">The longest gap between notes to go back over, in the song's time (see <see cref="REST"/>). The note right before the missed one is always played.</param>
        /// <param name="isSpinner">Which objects a rewind never goes back past (see <see cref="ModRewind.IsSpinner"/>).</param>
        public static double GetRewindTarget(IEnumerable<HitObject> objects, double missedTime, int notes, double longest, double speed, IEnumerable<double>? earlierLandings = null,
                                             Func<HitObject, bool>? staysDone = null, bool fromPattern = true, double rest = double.PositiveInfinity,
                                             Func<HitObject, bool>? isSpinner = null)
        {
            var sorted = objects.OrderBy(o => o.StartTime).ToList();

            // Missing a tick means retrying the whole long object. But a note can also be missed while a long one is held elsewhere.
            double missedStart = sorted.Any(o => Math.Abs(o.StartTime - missedTime) < 1) ? missedTime : ModRewind.StartOfContaining(sorted, missedTime);

            longest *= speed;

            var starts = new List<Start>();
            double latestEnd = double.NegativeInfinity;
            double latestHit = double.NegativeInfinity;
            int? spinner = null;

            foreach (var hitObject in sorted)
            {
                if (hitObject.StartTime > missedStart + same_time)
                    break;

                if (starts.Count == 0 || hitObject.StartTime - starts[^1].Time > same_time)
                    starts.Add(new Start(hitObject.StartTime, latestEnd, latestHit));

                if (isSpinner?.Invoke(hitObject) == true)
                    spinner = starts.Count - 1;

                double end = staysDone?.Invoke(hitObject) == true && hitObject.GetEndTime() <= missedStart ? hitObject.StartTime : hitObject.GetEndTime();

                latestEnd = Math.Max(latestEnd, end);
                latestHit = Math.Max(latestHit, end + ModRewind.LateHitMargin(hitObject));
            }

            int missed = starts.Count - 1;

            if (missed < 0)
                return missedTime - least_count_in * speed;

            // The first note after a spinner, or the spinner if that's what was missed. Notes that start while it's still spun can't be played without it.
            int earliestStart = spinner is not int last ? 0 : Enumerable.Range(last + 1, missed - last).Where(i => starts[i].LatestEnd <= starts[i].Time).DefaultIfEmpty(last).First();

            // As many notes as asked for and as fit, but one at least.
            int first = missed;

            while (first > earliestStart && missed - first < Math.Max(1, notes) && (first == missed || (missedStart - starts[first - 1].Time <= longest && gapBefore(first) < rest && gapBefore(missed) < rest)))
                first--;

            double usualGap = median(Enumerable.Range(Math.Max(1, first), missed - Math.Max(1, first) + 1).Select(gapBefore));

            int? found = null;

            // A little further back if the pattern starts there.
            for (int i = first; fromPattern && i >= earliestStart && missed - i <= notes * 2 && (i == first || missedStart - starts[i].Time <= longest); i--)
            {
                if (!canLandBefore(i) || (i > 0 && gapBefore(i) < usualGap * longer_gap))
                    continue;

                found = i;
                break;
            }

            // Otherwise the shortest run-up there is. The first note can always be landed before.
            for (int i = first; found == null && i >= earliestStart; i--)
            {
                if (canLandBefore(i))
                    found = i;
            }

            double landing = landingBefore(found ?? earliestStart);
            double latestEarlierLanding = earlierLandings?.Where(l => l < starts[first].Time - least_space * speed).DefaultIfEmpty(double.NegativeInfinity).Max() ?? double.NegativeInfinity;

            return Math.Max(landing, latestEarlierLanding);

            double gapBefore(int i) => starts[i].Time - starts[i - 1].Time;

            bool canLandBefore(int i) => i == earliestStart || starts[i].Time - landingBefore(i) >= least_space * speed;

            double landingBefore(int i)
            {
                // Not while the note before can still be hit, as it would be back with no time left to hit it.
                // In a stream there's no room for that, so settle for the middle of the gap.
                double earliest = starts[i].LatestHit < starts[i].Time ? starts[i].LatestHit : (starts[i].LatestEnd + starts[i].Time) / 2;

                return Math.Max(Math.Min(earliest, starts[i].Time), starts[i].Time - Math.Clamp(usualGap, least_count_in * speed, most_count_in * speed));
            }
        }

        /// <summary>
        /// The usual time between the notes up to one, in the song's time.
        /// </summary>
        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="time">When the last one starts.</param>
        /// <param name="notes">How many notes to look at.</param>
        public static double UsualGap(IEnumerable<HitObject> objects, double time, int notes)
        {
            double[] starts = objects.Select(o => o.StartTime).Where(t => t <= time).Distinct().Order().ToArray();

            return median(starts.Zip(starts.Skip(1), (a, b) => b - a).Where(g => g > same_time).TakeLast(notes));
        }

        /// <summary>
        /// How many times longer than usual a gap is when there's nothing to play for a while. It takes as long as a whole run-up, and teaches nothing: either the player waits, or they hold a long note
        /// which they already held.
        /// </summary>
        public const double REST = 4;

        /// <summary>
        /// The least time the music plays before the first note, in real time.
        /// </summary>
        public const double LEAST_LEAD = 300;

        /// <summary>
        /// The most time to wait for a note to come all the way, in real time. On a map where they come slowly, it starts part of the way there.
        /// </summary>
        private const double most_approach = 1500;

        /// <summary>
        /// How long before the first note the music starts: whole gaps between the notes there, so the player hears the rhythm and the note comes in time with it.
        /// Where notes have an approach, the first one gets all of it. Starting in the middle left it standing half closed during the pause and then shutting in a moment,
        /// instead of moving as it does in the map at that speed.
        /// </summary>
        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="first">When the first note to play starts.</param>
        /// <param name="speed">The speed of the music.</param>
        public static double CountIn(IEnumerable<HitObject> objects, double first, double speed)
        {
            var next = new List<double>();

            foreach (double start in objects.Select(o => o.StartTime).Where(t => t >= first).OrderBy(t => t))
            {
                if (next.Count == 0 || start - next[^1] > same_time)
                    next.Add(start);

                if (next.Count > 4)
                    break;
            }

            double least = LEAST_LEAD * speed;

            if (objects.FirstOrDefault(o => o.StartTime == first) is IHasTimePreempt approaching)
                least = Math.Max(least, Math.Min(approaching.TimePreempt, most_approach * speed));

            double gap = next.Count < 2 ? least : median(next.Zip(next.Skip(1), (a, b) => b - a));

            return Math.Min(Math.Ceiling(least / gap - 0.001) * gap, least + LEAST_LEAD * speed);
        }

        /// <param name="Time">When it starts.</param>
        /// <param name="LatestEnd">When the last of everything before it ends.</param>
        /// <param name="LatestHit">How long anything before it can still be hit.</param>
        private record struct Start(double Time, double LatestEnd, double LatestHit);

        private static double median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted.Count == 0 ? most_count_in : sorted[sorted.Count / 2];
        }
    }
}
