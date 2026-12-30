// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Once a map that switches between game modes is over, goes back to the hard spots of all of them, one after the other (2026-12-30: "make it go back to hard spots in all gamemodes too").
    /// Each mode only knows its own notes, so each thought the map was over after its own last part. The latest spot comes first whichever mode it's in, so it only ever goes back in time.
    /// </summary>
    public class ComingBackInTurn
    {
        /// <summary>
        /// What's asked of each mode.
        /// </summary>
        public interface IMode
        {
            /// <summary>
            /// Whether its last note's time has come. Asked first, as it's quick to tell.
            /// </summary>
            bool IsPastItsLastNote { get; }

            /// <summary>
            /// Whether every note was played and nothing goes back any more.
            /// </summary>
            bool IsPlayed { get; }

            /// <summary>
            /// Whether it's going back to a spot or repeating one.
            /// </summary>
            bool IsBusy { get; }

            /// <summary>
            /// When the latest spot it still has to come back to starts, or null if there's none.
            /// </summary>
            double? LatestLeft { get; }

            /// <summary>
            /// How many spots it still has to come back to.
            /// </summary>
            int Left { get; }
        }

        private readonly List<(string name, IMode mode)> modes = new List<(string, IMode)>();

        /// <param name="name">What's shown when it takes over.</param>
        /// <param name="mode">The mode.</param>
        public void Add(string name, IMode mode) => modes.Add((name, mode));

        /// <summary>
        /// Whether every mode was played to its end. It stays that way when it goes back to spots.
        /// </summary>
        public bool MapIsOver
        {
            get
            {
                if (!mapIsOver && modes.Count > 0 && modes.All(m => m.mode.IsPastItsLastNote) && modes.All(m => m.mode.IsPlayed))
                {
                    mapIsOver = true;
                    Spots = modes.Sum(m => m.mode.Left);
                }

                return mapIsOver;
            }
        }

        private bool mapIsOver;

        /// <summary>
        /// How many spots there are to come back to in all modes together, once the map is over.
        /// </summary>
        public int Spots { get; private set; }

        /// <summary>
        /// Which of them it's at.
        /// </summary>
        public int At => Spots - modes.Sum(m => m.mode.Left);

        /// <summary>
        /// Whether a mode is the next one to go back.
        /// </summary>
        public bool IsTurnOf(IMode mode) => MapIsOver && !IsBusy && next.mode == mode;

        private (string? name, IMode? mode) next => modes.Where(m => m.mode.LatestLeft != null).OrderByDescending(m => m.mode.LatestLeft).FirstOrDefault();

        /// <summary>
        /// Whether one of them is going back to a spot or repeating one.
        /// </summary>
        public bool IsBusy => modes.Any(m => m.mode.IsBusy);

        /// <summary>
        /// The name of the mode that's back at a spot or about to go back, or null if there's nothing left.
        /// </summary>
        public string? Up => MapIsOver ? modes.FirstOrDefault(m => m.mode.IsBusy).name ?? next.name : null;

        public string NameOf(IMode mode) => modes.First(m => m.mode == mode).name;
    }
}
