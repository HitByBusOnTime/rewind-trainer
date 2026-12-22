// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osuTK;

namespace osu.Game.Input
{
    /// <summary>
    /// Rewind Trainer: where the player clicked for the circles of each osu! play, with the tablet or mouse settings it was played with, for <see cref="AimAdjust"/>.
    /// It stays on this computer: it isn't part of what players agreed to share.
    /// </summary>
    public static class AimRecord
    {
        public const string FILENAME = "practice-aim.jsonl";

        private static readonly object file_lock = new object();

        private class Line
        {
            public string? at;
            public bool tablet;

            /// <summary>
            /// Width, height, middle across, middle down, rotation, and the width and height of the screen it covers.
            /// </summary>
            public float[]? area;

            public double? sensitivity;

            /// <summary>
            /// Not a play: these settings were changed by <see cref="AimAutoAdjust"/>.
            /// </summary>
            public bool? changed;

            /// <summary>
            /// For each click where the circle was, where the cursor was, where it came from, and the circle's radius.
            /// </summary>
            public List<double[]> clicks = new List<double[]>();
        }

        public static void Write(Storage storage, AimSettings settings, IEnumerable<AimClick> clicks)
        {
            static double r(float v) => Math.Round(v, 1);

            var line = lineFor(settings);
            line.clicks = clicks.Select(c => new[] { r(c.Target.X), r(c.Target.Y), r(c.At.X), r(c.At.Y), r(c.From.X), r(c.From.Y), r(c.Radius) }).ToList();
            write(storage, line);
        }

        /// <summary>
        /// These settings were changed by <see cref="AimAutoAdjust"/>.
        /// </summary>
        public static void WriteChanged(Storage storage, AimSettings settings)
        {
            var line = lineFor(settings);
            line.changed = true;
            write(storage, line);
        }

        private static Line lineFor(AimSettings settings) => new Line
        {
            at = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            tablet = settings.Tablet,
            area = settings.Tablet ? new[] { settings.Area.X, settings.Area.Y, settings.Middle.X, settings.Middle.Y, settings.Rotation, settings.Screen.X, settings.Screen.Y } : null,
            sensitivity = settings.Tablet ? null : settings.Sensitivity,
        };

        private static void write(Storage storage, Line line)
        {
            try
            {
                lock (file_lock)
                {
                    using (var stream = storage.GetStream(FILENAME, FileAccess.Write, FileMode.Append))
                    using (var writer = new StreamWriter(stream))
                        writer.Write(JsonConvert.SerializeObject(line, Formatting.None, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }) + "\n");
                }
            }
            catch (Exception e)
            {
                // Never worth disturbing a play for.
                Logger.Log($"Couldn't record aim: {e.Message}");
            }
        }

        /// <summary>
        /// The clicks of every play with the same settings, by play, those settings with the screen they were played on (the last of them, if there were more),
        /// and whether <see cref="AimAutoAdjust"/> changed them once.
        /// </summary>
        public static (AimSettings settings, List<IReadOnlyList<AimClick>> plays, bool changed) Read(Storage storage, AimSettings settings)
        {
            var plays = new List<IReadOnlyList<AimClick>>();
            bool changed = false;

            lock (file_lock)
            {
                if (!storage.Exists(FILENAME))
                    return (settings, plays, changed);

                using (var stream = storage.GetStream(FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    while (reader.ReadLine() is string text)
                    {
                        try
                        {
                            if (JsonConvert.DeserializeObject<Line>(text) is not Line line || settingsOf(line) is not AimSettings played || !played.SameAs(settings))
                                continue;

                            if (line.changed == true)
                            {
                                changed = true;
                                continue;
                            }

                            if ((played.Screen - settings.Screen).Length > 1)
                                plays.Clear();

                            settings = played;
                            plays.Add(line.clicks.Select(c => new AimClick(at(c, 0), at(c, 2), at(c, 4), (float)c[6])).ToArray());
                        }
                        catch (Exception)
                        {
                            // A line cut off as the game was closed.
                        }
                    }
                }
            }

            return (settings, plays, changed);

            static Vector2 at(double[] c, int i) => new Vector2((float)c[i], (float)c[i + 1]);
        }

        private static AimSettings? settingsOf(Line line)
        {
            if (!line.tablet)
                return line.sensitivity is double sensitivity ? new AimSettings { Sensitivity = sensitivity } : null;

            return line.area is not { Length: 7 } a ? null : new AimSettings { Tablet = true, Area = new Vector2(a[0], a[1]), Middle = new Vector2(a[2], a[3]), Rotation = a[4], Screen = new Vector2(a[5], a[6]) };
        }
    }
}
