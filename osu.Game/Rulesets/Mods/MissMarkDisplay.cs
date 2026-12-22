// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Lines;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Utils;
using osu.Game.Rulesets.UI;
using osuTK;
using osuTK.Graphics;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: one <see cref="MissMark"/> on the screen: a ring where it should have been, a dot where it was, and a line between them.
    /// </summary>
    internal partial class MissMarkDisplay : Container
    {
        private static readonly Color4 mark_colour = Color4Extensions.FromHex("ffb13d");

        /// <summary>
        /// How long it takes to show or go, in real milliseconds.
        /// </summary>
        private const double fade = 120;

        /// <summary>
        /// When the note is, in the song.
        /// </summary>
        public readonly double NoteTime;

        /// <summary>
        /// Whether it moves with its note, and not only stays where the miss was.
        /// </summary>
        public bool Follows => follow != null;

        /// <summary>
        /// Whether its section is played through, so it only has to fade out.
        /// </summary>
        public bool Done;

        private MissMark mark;

        private readonly Func<MissMark>? follow;

        private readonly CircularContainer ring;
        private readonly Circle dot;
        private readonly Box line;
        private readonly SmoothPath? path;

        public MissMarkDisplay(MissMark mark, double noteTime)
        {
            this.mark = mark;
            follow = mark.Follow;
            NoteTime = noteTime;

            RelativeSizeAxes = Axes.Both;
            Alpha = 0;
            AlwaysPresent = true;

            // A slider: the way its ball went, from a moment before to a moment after the cursor left it (2026-12-21: "how its this usefull on sliders, it needs to be more specific").
            if (mark.BallPath is { Count: > 1 })
                Add(path = new SmoothPath { PathRadius = 3, Colour = mark_colour, Alpha = 0.6f });

            AddRange(new Drawable[]
            {
                line = new Box
                {
                    Origin = Anchor.CentreLeft,
                    Colour = mark_colour,
                    Alpha = 0.8f,
                    Height = 3,
                },
                ring = new CircularContainer
                {
                    Origin = Anchor.Centre,
                    Masking = true,
                    BorderThickness = 4,
                    BorderColour = mark_colour,
                    Child = new Box
                    {
                        RelativeSizeAxes = Axes.Both,
                        Alpha = 0,
                        AlwaysPresent = true,
                    },
                },
                dot = new Circle
                {
                    Origin = Anchor.Centre,
                    Colour = mark_colour,
                },
            });
        }

        /// <summary>
        /// Puts it where its note is now, and closer to how visible it should be.
        /// </summary>
        public void Show(float visibility, double elapsed)
        {
            if (follow != null)
                mark = follow();

            place();
            Alpha = (float)Interpolation.Lerp(Alpha, visibility, Math.Clamp(Math.Abs(elapsed) / fade, 0, 1));

            if (visibility == 0 && Alpha < 0.02f)
                Alpha = 0;
        }

        /// <summary>
        /// Where the dot and the ring are, on the screen.
        /// </summary>
        public (Vector2 dot, Vector2 ring, float radius) Shown => (dot.ScreenSpaceDrawQuad.Centre, ring.ScreenSpaceDrawQuad.Centre, ring.ScreenSpaceDrawQuad.Width / 2);

        private void place()
        {
            Vector2 target = ToLocalSpace(mark.Target);
            Vector2 pressed = ToLocalSpace(mark.Pressed);
            float radius = (ToLocalSpace(mark.Target + new Vector2(mark.Radius, 0)) - target).Length;

            ring.Position = target;
            ring.Size = new Vector2(radius * 2);

            if (path != null && path.Vertices.Count == 0)
            {
                var vertices = mark.BallPath!.Select(p => ToLocalSpace(p)).ToList();
                path.Vertices = vertices;
                path.Position = vertices[0] - path.PositionInBoundingBox(vertices[0]);
            }

            dot.Position = pressed;
            dot.Size = new Vector2(Math.Clamp(radius * 0.35f, 10, 22));

            // From the dot to the edge of the note.
            Vector2 between = target - pressed;
            line.Position = pressed;
            line.Width = Math.Max(0, between.Length - radius);
            line.Rotation = MathHelper.RadiansToDegrees(MathF.Atan2(between.Y, between.X));
        }
    }
}
