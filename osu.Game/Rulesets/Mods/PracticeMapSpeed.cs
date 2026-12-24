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
    /// The speeds of a map that's made of parts of others (see <see cref="PracticePart"/>). Each part plays at the speed the player has on the map it's from, as if they had got there in that map,
    /// and how it goes only counts for that one. With a single speed for all of them, a part of a very hard map slowed down the parts after it, which the player could play twice as fast.
    /// </summary>
    /// <remarks>
    /// What's worked out for the whole map is only for the score and the practice record.
    /// </remarks>
    public class PracticeMapSpeed : MeasuredMapSpeed
    {
        private readonly PracticePart[] parts;

        /// <summary>
        /// The speed of the map that each part is from. Parts of the same one share it.
        /// </summary>
        private readonly MeasuredMapSpeed[] maps;

        /// <summary>
        /// When the last object of each part is over.
        /// </summary>
        private readonly double[] ends;

        private int here;

        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="notesBetweenMisses">How many notes there should be between misses, on average.</param>
        /// <param name="parts">The parts it's made of, in order.</param>
        /// <param name="speedOf">The speed of a map that parts are from, given its hash. It has all of that map's notes, at the times they're at there.</param>
        /// <param name="effortOf">How much effort an object takes, given the one before it.</param>
        public PracticeMapSpeed(IReadOnlyList<HitObject> objects, int notesBetweenMisses, IReadOnlyList<PracticePart> parts, Func<string, MeasuredMapSpeed> speedOf,
                                Func<HitObject, HitObject?, double>? effortOf = null, Func<double, bool>? atAnySpeed = null)
            : base(objects, notesBetweenMisses, effortOf: effortOf, practiceParts: parts, atAnySpeed: atAnySpeed)
        {
            this.parts = parts.OrderBy(p => p.At).ToArray();

            var byMap = this.parts.Select(p => p.Map).Distinct().ToDictionary(m => m, speedOf);

            maps = this.parts.Select(p => byMap[p.Map]).ToArray();
            ends = this.parts.Select(p => objects.Where(o => p.Contains(o.StartTime)).Select(o => o.GetEndTime()).DefaultIfEmpty(p.At).Max()).ToArray();

            maps[0].StartAt(this.parts[0].Start);
        }

        private int indexAt(double time) => Math.Max(0, Array.FindLastIndex(parts, p => time >= p.At - 1));

        public override double Speed => inPart(here, maps[here].Speed);

        // Nothing else is as easy as a foundation, so following the player would play it much faster than it is. It has to be done perfectly, not fast.
        private double inPart(int index, double speed) => parts[index].Foundation ? Math.Min(1, speed) : speed;

        protected override bool IsOneMap => false;

        public override double SpeedFor(double time) => inPart(indexAt(time), maps[indexAt(time)].Speed);

        public override double PredictedMisses => maps.Distinct().Sum(m => m.PredictedMisses);

        public override int Misses => maps.Distinct().Sum(m => m.Misses);

        public override IEnumerable<(double start, double end, double share)> SlowsDownAt
            => parts.SelectMany((p, i) => maps[i].SlowsDownAt.Where(s => s.end >= p.Start && s.start <= p.End).Select(s => (Math.Max(s.start, p.Start) + p.Shift, Math.Min(s.end, p.End) + p.Shift, s.share)));

        public override bool IsHardPlace(double time)
        {
            int index = indexAt(time);
            return maps[index].IsHardPlace(maps[index].NoteNear(time - parts[index].Shift));
        }

        /// <summary>
        /// What the player kept up in this play on each of the maps, for those that enough of was played.
        /// </summary>
        public IEnumerable<(string map, double speed, int notesBetweenMisses)> KeptUpOn
            => parts.Select((p, i) => (p.Map, maps[i].KeptUpHere, maps[i].NotesPerMiss)).Where(m => m.KeptUpHere != null).Select(m => (m.Map, m.KeptUpHere!.Value, m.NotesPerMiss)).Distinct();

        public override void MoveTo(double time, Func<double, bool> isOver)
        {
            int index = indexAt(time);

            // As soon as everything is done, while the music of the last part fades out. The next one then starts at its own speed.
            if (index + 1 < parts.Length && time >= ends[index] && isOver(ends[index]))
                index++;

            if (index == here)
                return;

            bool forwards = index > here;
            here = index;

            // Going back is only for a miss, and what comes after that is up to the map.
            if (forwards)
                maps[here].StartAt(parts[here].Start);
        }

        public override void Timed(double time, double offset)
        {
            maps[indexAt(time)].Timed(time, offset);
        }

        public override void Hit(double time)
        {
            int index = here = indexAt(time);

            // Before anything changes, as this is what it was played at.
            base.Hit(time);
            maps[index].Hit(maps[index].NoteNear(time - parts[index].Shift));
        }

        public override void Missed(double time, bool goesBack = true)
        {
            int index = here = indexAt(time);

            base.Missed(time, goesBack);
            maps[index].Missed(maps[index].NoteNear(time - parts[index].Shift), goesBack);
        }

        public override void Learnt(double speed)
        {
            base.Learnt(speed);
            maps[here].Learnt(speed);
        }
    }
}
