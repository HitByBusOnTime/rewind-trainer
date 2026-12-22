// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Framework.Input.Handlers;
using osu.Framework.Input.Handlers.Mouse;
using osu.Framework.Input.Handlers.Tablet;
using osu.Framework.Platform;
using osuTK;

namespace osu.Game.Input
{
    /// <summary>
    /// Rewind Trainer: how the hand's movement becomes the cursor's, for the tablet or the mouse, as it was for a play (see <see cref="AimAdjust"/>).
    /// </summary>
    public sealed record AimSettings
    {
        /// <summary>
        /// Whether it's a tablet the game reads itself, so its area can be set here. Otherwise a mouse in high precision mode.
        /// </summary>
        public bool Tablet { get; init; }

        /// <summary>
        /// The tablet's area, in millimetres.
        /// </summary>
        public Vector2 Area { get; init; }

        /// <summary>
        /// The middle of the area on the tablet, in millimetres.
        /// </summary>
        public Vector2 Middle { get; init; }

        /// <summary>
        /// How the area is turned, in degrees.
        /// </summary>
        public float Rotation { get; init; }

        /// <summary>
        /// The size of what the area covers, in the units of <see cref="AimClick"/>.
        /// </summary>
        public Vector2 Screen { get; init; }

        /// <summary>
        /// The mouse's sensitivity.
        /// </summary>
        public double Sensitivity { get; init; }

        /// <summary>
        /// Taken for the settings in tests, which run without any device.
        /// </summary>
        internal static AimSettings? InTests;

        /// <summary>
        /// The settings now, or null if the game doesn't set how this device moves the cursor.
        /// </summary>
        /// <param name="host">The game's host.</param>
        /// <param name="fromPen">Whether the cursor is moved by a pen.</param>
        /// <param name="unit">How many pixels one unit of <see cref="AimClick"/> is.</param>
        public static AimSettings? Now(GameHost host, bool fromPen, float unit)
        {
            if (InTests != null)
                return InTests;

            if (fromPen)
            {
                var tablet = TabletOf(host);
                return tablet == null || host.Window == null ? null : Of(tablet, new Vector2(host.Window.ClientSize.Width, host.Window.ClientSize.Height) / unit);
            }

            var mouse = MouseOf(host);
            return mouse == null ? null : Of(mouse);
        }

        public static ITabletHandler? TabletOf(GameHost host)
            => host.AvailableInputHandlers.OfType<ITabletHandler>().FirstOrDefault(t => t.Tablet.Value != null && ((InputHandler)t).Enabled.Value);

        public static MouseHandler? MouseOf(GameHost host) => host.AvailableInputHandlers.OfType<MouseHandler>().FirstOrDefault();

        /// <summary>
        /// The mouse's, or null without high precision mode: then the system decides how fast the cursor moves.
        /// </summary>
        public static AimSettings? Of(MouseHandler mouse) => mouse.UseRelativeMode.Value ? new AimSettings { Sensitivity = Math.Round(mouse.Sensitivity.Value, 2) } : null;

        public static AimSettings Of(ITabletHandler tablet, Vector2 screen) => new AimSettings
        {
            Tablet = true,
            Area = rounded(tablet.AreaSize.Value, 1),
            Middle = rounded(tablet.AreaOffset.Value, 1),
            Rotation = MathF.Round(tablet.Rotation.Value),
            Screen = rounded(screen * tablet.OutputAreaSize.Value, 1),
        };

        /// <summary>
        /// Whether a play with the other settings says something about these: all that <see cref="AimAdjust"/> sets is the same.
        /// </summary>
        public bool SameAs(AimSettings other) => Tablet == other.Tablet && Area == other.Area && Middle == other.Middle && Rotation == other.Rotation
                                                 && Math.Abs(Sensitivity - other.Sensitivity) < 0.001;

        /// <summary>
        /// The same with the area moved onto a tablet of some size where it lies over its edges, in whole millimetres as in the settings, and made no bigger than it.
        /// </summary>
        public AimSettings KeptOn(Vector2 tablet)
        {
            var area = Vector2.ComponentMin(Area, tablet);
            double angle = Rotation * Math.PI / 180, cos = Math.Abs(Math.Cos(angle)), sin = Math.Abs(Math.Sin(angle));

            return this with
            {
                Area = area,
                Middle = new Vector2(within(Middle.X, (area.X * cos + area.Y * sin) / 2, tablet.X), within(Middle.Y, (area.X * sin + area.Y * cos) / 2, tablet.Y)),
            };

            static float within(float middle, double half, float size)
            {
                double least = Math.Ceiling(half - 0.01), most = Math.Floor(size - half + 0.01);

                // Turned, it may not fit wherever it lies.
                return least > most ? middle : (float)Math.Clamp(middle, least, most);
            }
        }

        private static Vector2 rounded(Vector2 v, int digits) => new Vector2(MathF.Round(v.X, digits), MathF.Round(v.Y, digits));
    }

    /// <summary>
    /// Rewind Trainer: one click for a circle, in osu! playfield units on the screen, from the middle of the screen.
    /// </summary>
    /// <param name="Target">The middle of the circle.</param>
    /// <param name="At">Where the cursor was.</param>
    /// <param name="From">Where the cursor came from: the end of the note before.</param>
    /// <param name="Radius">The circle's radius.</param>
    public readonly record struct AimClick(Vector2 Target, Vector2 At, Vector2 From, float Radius);
}
