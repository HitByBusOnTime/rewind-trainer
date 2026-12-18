// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Decides for each spot a player gets stuck at whether it's practised in one go, or left early and come back to after the map (see <see cref="StuckSpots"/>).
    /// Half of the places on a map get each, at random, and keep it from play to play. That way the player's own record shows which one they learn more from.
    /// </summary>
    public class SpotWays
    {
        private readonly List<(double start, double end, bool later)> places = new List<(double start, double end, bool later)>();
        private readonly Func<bool> coin;

        /// <param name="earlier">The spots of earlier plays of the map, oldest first, and whether they were come back to.</param>
        /// <param name="coin">Decides when both ways have had as many places.</param>
        public SpotWays(IEnumerable<(double start, double end, bool later)> earlier, Func<bool>? coin = null)
        {
            this.coin = coin ?? (() => Random.Shared.Next(2) == 0);

            foreach (var spot in earlier)
            {
                if (indexOf(spot.start, spot.end) < 0)
                    places.Add(spot);
            }
        }

        /// <summary>
        /// Whether a spot is left early and come back to after the map.
        /// </summary>
        public bool ComesBackLater(double start, double end)
        {
            int known = indexOf(start, end);

            if (known >= 0)
                return places[known].later;

            int later = places.Count(p => p.later);
            int inOneGo = places.Count - later;

            bool way = later == inOneGo ? coin() : later < inOneGo;
            places.Add((start, end, way));
            return way;
        }

        /// <summary>
        /// The place which shares the most time with a spot. A spot rarely starts and ends at exactly the same time as in the play before.
        /// </summary>
        private int indexOf(double start, double end)
        {
            int best = -1;
            double most = 0;

            for (int i = 0; i < places.Count; i++)
            {
                double shared = Math.Min(end, places[i].end) - Math.Max(start, places[i].start);

                if (shared <= most)
                    continue;

                best = i;
                most = shared;
            }

            return best;
        }
    }
}
