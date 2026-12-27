// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using osu.Framework.Logging;
using osu.Framework.Platform;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: keeps the <see cref="PracticeOrder"/> of each mode until there's something new in the record or the session is over.
    /// </summary>
    public class PracticeOrderCache
    {
        private readonly Storage storage;
        private readonly Dictionary<string, (long length, PracticeOrder order)> orders = new Dictionary<string, (long, PracticeOrder)>();

        public PracticeOrderCache(Storage storage)
        {
            this.storage = storage;
        }

        /// <param name="ruleset">The mode's short name.</param>
        public PracticeOrder Get(string ruleset)
        {
            // Several filters can be at work at once.
            lock (orders)
            {
                var now = DateTime.UtcNow;
                long length = recordLength();

                if (orders.TryGetValue(ruleset, out var last) && last.length == length && !(now > last.order.Ends))
                    return last.order;

                PracticeOrder order;

                try
                {
                    order = PracticeOrder.Read(PracticeHistory.AllLines(storage), ruleset, now, last.order);
                }
                catch (Exception e)
                {
                    Logger.Log($"Couldn't work out the order of maps: {e.Message}");
                    order = last.order ?? new PracticeOrder();
                }

                Logger.Log($"[order] {ruleset}: level {order.Level:N2} stars, harder ones {order.Harder:N2}, {order.MapsADay} maps a day, the Practice map after every {order.MapsAtOnce}");

                orders[ruleset] = (length, order);
                return order;
            }
        }

        private long recordLength()
        {
            if (!storage.Exists(PracticeLog.FILENAME))
                return 0;

            using (var stream = storage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                return stream.Length;
        }
    }
}
