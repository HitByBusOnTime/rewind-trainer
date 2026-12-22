// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osuTK;

namespace osu.Game.Input
{
    /// <summary>
    /// Rewind Trainer: tablet and mouse settings that fit where the player's clicks land (2026-12-22, "adjust the settings based on something to make improvements better").
    /// <see cref="AimAutoAdjust"/> puts them in place.
    /// </summary>
    /// <remarks>
    /// Clicks scatter around a circle, and only practice makes that smaller. But if they land to one side of it, too near the middle of the screen, turned, or (with a mouse) too short or
    /// too far, the settings make the player correct for it at every note. That part is worked out here and taken out.
    /// There's no fixed number of plays or size of a change: each setting only changes if the difference is there whichever play is left out, and all of it only if, fitted without a play,
    /// it brings that play's clicks nearer and at least one more a play onto its circle. Otherwise the settings stay, as a change that brings nothing only costs what the hand has learnt.
    /// </remarks>
    public static class AimAdjust
    {
        /// <summary>
        /// The smallest change the settings can make: a millimetre, a degree, and 0.01 of the mouse's sensitivity.
        /// </summary>
        private const double tablet_step = 1, mouse_step = 0.01;

        public sealed record Advice
        {
            /// <summary>
            /// The settings to change to, or null to keep them.
            /// </summary>
            public AimSettings? Change { get; init; }

            public int Plays { get; init; }
            public int Clicks { get; init; }

            /// <summary>
            /// How many more of the clicks would have been on their circles, each play judged by the settings fitted to the others.
            /// </summary>
            public int MoreOnCircle { get; init; }

            /// <summary>
            /// About how many clicks are still needed to tell whether the settings fit, or null if it can be told.
            /// </summary>
            public int? ClicksNeeded { get; init; }
        }

        /// <param name="settings">The settings of all the plays.</param>
        /// <param name="plays">The clicks of each play.</param>
        /// <param name="tabletSize">The tablet's size, to keep the area on it. If it isn't on it now, that's what the player wants.</param>
        public static Advice For(AimSettings settings, IReadOnlyList<IReadOnlyList<AimClick>> plays, Vector2? tabletSize = null)
        {
            if (tabletSize is Vector2 size && (!settings.Tablet || !settings.KeptOn(size).SameAs(settings)))
                tabletSize = null;

            // A click further away than this wasn't aimed at that circle.
            var usable = plays.Select(p => p.Where(c => (c.At - c.Target).Length < 3 * c.Radius).ToArray()).Where(p => p.Length > 0).ToArray();
            int clicks = usable.Sum(p => p.Length);

            if (usable.Length < 2)
                return new Advice { Plays = usable.Length, Clicks = clicks, ClicksNeeded = Math.Max(clicks, 1) };

            var fits = usable.Select(p => settings.Tablet ? tabletSums(p) : mouseSums(p)).ToArray();
            double[] together = Enumerable.Range(0, fits[0].Length).Select(j => fits.Sum(f => f[j])).ToArray();
            double[] all = solve(settings, together);
            double[][] without = fits.Select(f => solve(settings, together.Zip(f, (sum, own) => sum - own).ToArray())).ToArray();

            int k = usable.Length;
            double sure = surelyBeyond(k - 1);
            double[] uncertain = new double[all.Length];

            for (int j = 0; j < all.Length; j++)
            {
                double mean = without.Average(w => w[j]);
                uncertain[j] = sure * Math.Sqrt((k - 1.0) / k * without.Sum(w => (w[j] - mean) * (w[j] - mean)));
            }

            bool[] keep = all.Select((value, j) => Math.Abs(value) > uncertain[j]).ToArray();
            double step = settings.Tablet ? tablet_step : mouse_step;

            var change = apply(settings, masked(all, keep), tabletSize);

            if (!change.SameAs(settings))
            {
                int more = 0;

                // How much nearer the clicks of each play come. That's told from far fewer clicks than how many more hit, which only the ones near an edge say anything about.
                double[] nearer = usable.Select((play, i) =>
                {
                    var changed = move(settings, masked(without[i], keep), tabletSize);
                    more += play.Count(c => (changed(c) - c.Target).Length <= c.Radius) - play.Count(c => (c.At - c.Target).Length <= c.Radius);
                    return play.Sum(c => (double)(c.At - c.Target).LengthSquared - (changed(c) - c.Target).LengthSquared);
                }).ToArray();

                double total = nearer.Sum(), average = total / k;

                // Less than a circle a play isn't worth getting used to something else.
                if (total > sure * Math.Sqrt(k / (k - 1.0) * nearer.Sum(g => (g - average) * (g - average))) && more >= k)
                    return new Advice { Change = change, Plays = k, Clicks = clicks, MoreOnCircle = more };
            }

            // Whether a difference of one step would have been seen. The uncertainty halves with four times the clicks.
            double worst = uncertain.Max() / step;
            return new Advice { Plays = k, Clicks = clicks, ClicksNeeded = worst > 1 ? (int)Math.Min(1e6, clicks * (worst * worst - 1)) + 1 : null };
        }

        private static double[] masked(double[] values, bool[] keep) => values.Select((v, i) => keep[i] ? v : 0).ToArray();

        /// <summary>
        /// The settings with changes made to them, in steps: width, height, middle across, middle down and rotation of a tablet's area, or a mouse's sensitivity.
        /// </summary>
        private static AimSettings apply(AimSettings settings, double[] changes, Vector2? tabletSize)
        {
            if (!settings.Tablet)
                return settings with { Sensitivity = Math.Round(settings.Sensitivity + changes[0], 2) };

            var changed = settings with
            {
                Area = settings.Area + new Vector2((float)Math.Round(changes[0]), (float)Math.Round(changes[1])),
                Middle = settings.Middle + new Vector2((float)Math.Round(changes[2]), (float)Math.Round(changes[3])),
                Rotation = ((settings.Rotation + (float)Math.Round(changes[4])) % 360 + 360) % 360,
            };

            return tabletSize is Vector2 size ? changed.KeptOn(size) : changed;
        }

        /// <summary>
        /// Where the same movement of the hand would have put the cursor with changes made to the settings.
        /// </summary>
        private static Func<AimClick, Vector2> move(AimSettings settings, double[] changes, Vector2? tabletSize)
        {
            var changed = apply(settings, changes, tabletSize);

            if (!settings.Tablet)
                return c => c.From + (c.At - c.From) * (float)(changed.Sensitivity / settings.Sensitivity);

            return c => OnScreen(changed, OnTablet(settings, c.At));
        }

        /// <summary>
        /// Where a place on the tablet is on the screen, as the driver does it: from the area's middle, turned back, made as big as the screen.
        /// </summary>
        public static Vector2 OnScreen(AimSettings settings, Vector2 tablet)
        {
            Vector2 v = rotated(tablet - settings.Middle, -settings.Rotation);
            return new Vector2(v.X * settings.Screen.X / settings.Area.X, v.Y * settings.Screen.Y / settings.Area.Y);
        }

        public static Vector2 OnTablet(AimSettings settings, Vector2 screen)
            => settings.Middle + rotated(new Vector2(screen.X * settings.Area.X / settings.Screen.X, screen.Y * settings.Area.Y / settings.Screen.Y), settings.Rotation);

        private static Vector2 rotated(Vector2 v, double degrees)
        {
            double angle = degrees * Math.PI / 180;
            return new Vector2((float)(v.X * Math.Cos(angle) - v.Y * Math.Sin(angle)), (float)(v.X * Math.Sin(angle) + v.Y * Math.Cos(angle)));
        }

        /// <summary>
        /// What's needed of a play's clicks to fit how far off they are by where on the screen the circle was: off = a + b x + c y, across and down.
        /// By the circle and not by the click, which would find a pull that's only the scatter of the clicks.
        /// </summary>
        private static double[] tabletSums(AimClick[] play)
        {
            double[] s = new double[12];

            foreach (var c in play)
            {
                double x = c.Target.X, y = c.Target.Y, ex = c.At.X - x, ey = c.At.Y - y;
                s[0]++;
                s[1] += x;
                s[2] += y;
                s[3] += x * x;
                s[4] += x * y;
                s[5] += y * y;
                s[6] += ex;
                s[7] += ex * x;
                s[8] += ex * y;
                s[9] += ey;
                s[10] += ey * x;
                s[11] += ey * y;
            }

            return s;
        }

        /// <summary>
        /// For a mouse: how much further than needed the cursor went, by how far it had to go.
        /// </summary>
        private static double[] mouseSums(AimClick[] play)
        {
            double[] s = new double[2];

            foreach (var c in play)
            {
                Vector2 way = c.Target - c.From;
                s[0] += way.LengthSquared;
                s[1] += Vector2.Dot(c.At - c.Target, way);
            }

            return s;
        }

        /// <summary>
        /// The changes to the settings (see <see cref="apply"/>) that take out what was fitted.
        /// </summary>
        private static double[] solve(AimSettings settings, double[] s)
        {
            if (!settings.Tablet)
                return new[] { s[0] <= 0 ? 0 : settings.Sensitivity / (1 + s[1] / s[0]) - settings.Sensitivity };

            // All clicks at one place or on one line don't tell the size.
            double det = s[0] * (s[3] * s[5] - s[4] * s[4]) - s[1] * (s[1] * s[5] - s[4] * s[2]) + s[2] * (s[1] * s[4] - s[3] * s[2]);
            if (det <= 1e-6 * s[0] * s[3] * s[5])
                return new double[5];

            (double a, double b, double c) fit(double r0, double r1, double r2) => (
                (r0 * (s[3] * s[5] - s[4] * s[4]) - s[1] * (r1 * s[5] - s[4] * r2) + s[2] * (r1 * s[4] - s[3] * r2)) / det,
                (s[0] * (r1 * s[5] - s[4] * r2) - r0 * (s[1] * s[5] - s[4] * s[2]) + s[2] * (s[1] * r2 - r1 * s[2])) / det,
                (s[0] * (s[3] * r2 - r1 * s[4]) - s[1] * (s[1] * r2 - r1 * s[2]) + r0 * (s[1] * s[4] - s[3] * s[2])) / det);

            var across = fit(s[6], s[7], s[8]);
            var down = fit(s[9], s[10], s[11]);

            // The cursor was put at p + a + B p for a circle at p: undone by the inverse of (1 + B).
            double m00 = 1 + across.b, m01 = across.c, m10 = down.b, m11 = 1 + down.c;
            double m = m00 * m11 - m01 * m10;
            double sx = settings.Screen.X / settings.Area.X, sy = settings.Screen.Y / settings.Area.Y;

            // From millimetres, turned back by the rotation there is, to the screen: (1 + B)^-1 times the size there is.
            double n00 = m11 / m * sx, n01 = -m01 / m * sy, n10 = -m10 / m * sx, n11 = m00 / m * sy;

            // What the settings can do of it: a size for each way and one turn for both.
            double turn = (Math.Atan2(n01, n00) + Math.Atan2(-n10, n11)) / 2;
            double width = settings.Screen.X / Math.Sqrt(n00 * n00 + n01 * n01), height = settings.Screen.Y / Math.Sqrt(n10 * n10 + n11 * n11);

            var turned = settings with { Area = new Vector2((float)width, (float)height), Rotation = settings.Rotation + (float)(turn * 180 / Math.PI) };

            // The place on the tablet that belongs in the middle of the screen: where the hand went for a circle there.
            Vector2 middle = OnTablet(settings, new Vector2((float)across.a, (float)down.a));

            return new double[] { width - settings.Area.X, height - settings.Area.Y, middle.X - settings.Middle.X, middle.Y - settings.Middle.Y, turned.Rotation - settings.Rotation };
        }

        /// <summary>
        /// How many standard errors something has to be from nothing to be there with 95% certainty (Student's t): 12.7 with two plays, 2.8 with five, 2 with many.
        /// </summary>
        private static double surelyBeyond(int freedom)
        {
            switch (freedom)
            {
                case 1:
                    return 12.706;

                case 2:
                    return 4.303;

                default:
                    const double z = 1.95996;
                    double f = freedom;
                    return z + (Math.Pow(z, 3) + z) / (4 * f) + (5 * Math.Pow(z, 5) + 16 * Math.Pow(z, 3) + 3 * z) / (96 * f * f)
                           + (3 * Math.Pow(z, 7) + 19 * Math.Pow(z, 5) + 17 * Math.Pow(z, 3) - 15 * z) / (384 * f * f * f);
            }
        }
    }
}
