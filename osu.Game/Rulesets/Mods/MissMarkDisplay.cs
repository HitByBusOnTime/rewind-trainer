// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Lines;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Graphics.UserInterface;
using osu.Framework.Utils;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Rulesets.UI;
using osuTK;
using osuTK.Graphics;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: one <see cref="MissMark"/> on the screen: a ring where it should have been, a small cursor where it was, and a line between them.
    /// Orange is what had to be hit, white is what the player did. All of it is drawn thin and at its real size, a slider as the whole slider
    /// (2026-12-22: "make it look more precise visualy", "my problem its how the info looks": it was one colour, with thick lines and a big dot).
    /// </summary>
    internal partial class MissMarkDisplay : Container
    {
        private static readonly Color4 mark_colour = Color4Extensions.FromHex("ffb13d");

        private static readonly Color4 player_colour = Color4.White;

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

        public MissMark Mark => mark;

        /// <summary>
        /// The mark as it was given, with what was wrong. Where the note is now (<see cref="MissMark.Follow"/>) comes without that.
        /// </summary>
        public readonly MissMark Given;

        /// <inheritdoc cref="LeadUp"/>
        public LeadUp? Lead => lead;

        /// <summary>
        /// How much of it is hidden, from 0 to 1, as something lies over it that it isn't about.
        /// </summary>
        public float Hidden { get; private set; }

        /// <summary>
        /// How visible it is when nothing hides it.
        /// </summary>
        private float visible;

        /// <summary>
        /// Takes <see cref="Hidden"/> a step up or down, and never over the most it can be (see <see cref="MissCauses.AnotherNoteOver"/>).
        /// </summary>
        public void Hide(bool under, float most, double step)
        {
            // Nothing to fade from, and it shouldn't show for a moment before it hides.
            if (visible == 0)
                step = 1;

            Hidden = (float)Math.Min(most, Math.Clamp(Hidden + (under ? step : -step), 0, 1));
        }

        private readonly Func<MissMark>? follow;

        private readonly CircularContainer ring;
        private readonly CircularContainer dot;
        private readonly Box line;
        private readonly Circle centre;
        private readonly OutlinePath? slider;
        private readonly CircularContainer? sliderStart, followCircle;

        /// <summary>
        /// How far a slider was held that was let go of.
        /// </summary>
        private readonly SmoothPath? held;

        /// <summary>
        /// How big the closing ring still was at a click that came too early.
        /// </summary>
        private readonly CircularContainer? closing;

        /// <summary>
        /// The circle that was missed, if the mark is on the one before, where it went wrong. Only while the rewind waits: in play there's one mark, on the note to leave earlier.
        /// </summary>
        private readonly CircularContainer? missed;

        /// <summary>
        /// The part of a spinner or drum roll that was done, over the ring that's all of it.
        /// </summary>
        private readonly CircularProgress? finished;

        /// <summary>
        /// Whether there was nothing to hit, so there's no ring.
        /// </summary>
        private readonly bool nothingThere;

        /// <summary>
        /// Kept, as where the note is now (<see cref="MissMark.Follow"/>) comes without what was wrong with it.
        /// </summary>
        private readonly bool saysSomething;

        /// <summary>
        /// What led up to it: only while the rewind waits.
        /// </summary>
        private readonly Container before;

        private readonly LeadUp? lead;
        private readonly SmoothPath? way;
        private readonly OsuSpriteText says;
        private readonly Container label;

        /// <summary>
        /// Whether what was wrong could be read when the rewind stopped waiting, as the mark was on the screen.
        /// </summary>
        private bool wasSaid;

        /// <summary>
        /// One for each of the notes before: how far from it the press was, and "early" or "late" if it wasn't as good as can be, with the circle that's about
        /// (2026-12-23: "late from what?", "shouldn't it show the circle it came from?").
        /// </summary>
        private readonly (Box line, Circle dot, OsuSpriteText text, CircularContainer circle, Box plate)[] signs;

        /// <summary>
        /// For each of <see cref="signs"/>, how visible it is, and whether all of it was on the screen when the rewind stopped waiting. On a fast map the notes are often still outside
        /// it then (2026-12-25: "the early late things disapear but are outside of what i can see").
        /// </summary>
        private readonly (float shown, bool wasSeen)[] signStates;

        private Vector2[] shownWay = Array.Empty<Vector2>();

        private readonly MissCauses? causes;

        public MissMarkDisplay(MissMark mark, double noteTime, LeadUp? lead = null, MissCauses? causes = null)
        {
            this.lead = lead;
            this.causes = causes ?? lead?.Causes;
            this.mark = Given = mark;
            follow = mark.Follow;
            nothingThere = mark.NothingThere;
            saysSomething = mark.Says != null;
            NoteTime = noteTime;

            RelativeSizeAxes = Axes.Both;
            Alpha = 0;
            AlwaysPresent = true;

            Add(before = new Container { RelativeSizeAxes = Axes.Both, Alpha = 0 });

            if (lead?.Way.Count > 1)
                before.Add(way = new SmoothPath { PathRadius = 1.5f, Colour = player_colour, Alpha = 0.5f });

            signs = (lead?.Notes ?? Array.Empty<(Objects.HitObject note, double offBy)>()).Select(n => (
                new Box { Origin = Anchor.CentreLeft, Colour = player_colour, Alpha = 0.6f, Height = 1, EdgeSmoothness = new Vector2(1) },
                new Circle { Origin = Anchor.Centre, Colour = player_colour, Size = new Vector2(7) },
                new OsuSpriteText
                {
                    Origin = Anchor.CentreLeft,
                    Font = OsuFont.Default.With(size: 15, weight: FontWeight.Bold),
                    Shadow = true,
                    Text = isBest(n.note, n.offBy) ? string.Empty : n.offBy < 0 ? "early" : "late",
                },
                createRing(2, mark_colour),
                new Box { Colour = Color4.Black, Alpha = 0 })).ToArray();

            signStates = new (float, bool)[signs.Length];

            foreach (var (signLine, signDot, text, circle, plate) in signs)
                AddRange(new Drawable[] { circle, signLine, signDot, plate, text });

            Add(label = new Container
            {
                Origin = Anchor.TopCentre,
                AutoSizeAxes = Axes.Both,
                Masking = true,
                CornerRadius = 4,
                Alpha = 0,
                Children = new Drawable[]
                {
                    new Box { RelativeSizeAxes = Axes.Both, Colour = Color4.Black, Alpha = 0.65f },
                    says = new OsuSpriteText
                    {
                        Margin = new MarginPadding { Horizontal = 6, Vertical = 2 },
                        Font = OsuFont.Default.With(size: 17, weight: FontWeight.Bold),
                        Colour = mark_colour,
                        Text = mark.Says == null ? string.Empty : mark.Times > 1 ? $"{mark.Says} ×{mark.Times}" : mark.Says,
                    },
                },
            });

            // A slider: all of it, with the circle it starts at, so it's clear what the ring in the middle of it is on (2026-12-21: "how its this usefull on sliders, it needs to be
            // more specific", 2026-12-22: "why its not the circle where the slider begins").
            if (mark.BallPath is { Count: > 1 })
            {
                Add(slider = new OutlinePath { Colour = mark_colour, Alpha = 0.6f });
                Add(sliderStart = createRing(2, mark_colour));
                Add(followCircle = createRing(1.5f, mark_colour));

                if (mark.HeldPath is { Count: > 1 })
                    Add(held = new SmoothPath { PathRadius = 2, Colour = player_colour, Alpha = 0.7f });

                sliderStart.Alpha = 0.6f;
                followCircle.Alpha = 0.45f;
            }

            AddRange(new Drawable[]
            {
                line = new Box
                {
                    Origin = Anchor.CentreLeft,
                    Colour = player_colour,
                    Height = 1,
                    EdgeSmoothness = new Vector2(1),
                },
                ring = createRing(2.5f, mark_colour),
                centre = new Circle { Origin = Anchor.Centre, Colour = mark_colour, Size = new Vector2(5) },
                dot = createRing(2, player_colour),
            });

            if (nothingThere)
                ring.Alpha = centre.Alpha = 0;

            if (mark.ClosingRadius != null)
            {
                // Only while nothing has to be played: next to the real one it could be taken for it.
                before.Add(closing = createRing(2, player_colour));
                closing.Alpha = 0.7f;
            }

            if (mark.Missed != null)
            {
                before.Add(missed = createRing(2, mark_colour));
                missed.Alpha = 0.6f;
            }

            if (mark.Finished is double share)
                Add(finished = new CircularProgress { Origin = Anchor.Centre, Colour = player_colour, Progress = Math.Clamp(share, 0, 1) });

            dot.Size = new Vector2(14);
            dot.Add(new Circle { Anchor = Anchor.Centre, Origin = Anchor.Centre, Colour = player_colour, Size = new Vector2(4) });
        }

        private static CircularContainer createRing(float thickness, Color4 colour) => new CircularContainer
        {
            Origin = Anchor.Centre,
            Masking = true,
            BorderThickness = thickness,
            BorderColour = colour,
            Child = new Box
            {
                RelativeSizeAxes = Axes.Both,
                Alpha = 0,
                AlwaysPresent = true,
            },
        };

        /// <summary>
        /// Only the edge of a path, as a slider looks, with next to nothing inside so the slider itself can be seen.
        /// </summary>
        private partial class OutlinePath : SmoothPath
        {
            private const float thickness = 2;

            // From 0 at the edge to 1 in the middle.
            protected override Color4 ColourAt(float position)
            {
                float fromEdge = position * PathRadius;
                return Color4.White.Opacity(fromEdge < thickness ? Math.Min(1, fromEdge) : Math.Max(0.05f, 1 - (fromEdge - thickness)));
            }
        }

        /// <summary>
        /// Puts it where its note is now.
        /// </summary>
        public void Follow()
        {
            if (follow != null)
                mark = follow();

            place();
        }

        /// <summary>
        /// Takes it closer to how visible it should be.
        /// </summary>
        /// <param name="visibility">How visible that is.</param>
        /// <param name="withLeadUp">Whether the rewind waits, so there's time for what led up to it.</param>
        /// <param name="elapsed">How long it was since the last time, in real milliseconds.</param>
        /// <param name="now">The song's time.</param>
        /// <param name="isPlayed">Whether a note was hit or missed already.</param>
        public void Show(float visibility, bool withLeadUp, double elapsed, double now, Func<Objects.HitObject, bool> isPlayed)
        {
            double step = Math.Clamp(Math.Abs(elapsed) / fade, 0, 1);
            visible = (float)Interpolation.Lerp(visible, visibility, step);

            if (visibility == 0 && visible < 0.02f)
                visible = 0;

            Alpha = visible * (1 - (float)Interpolation.ApplyEasing(Easing.InOutSine, Hidden));
            say(visibility > 0, withLeadUp, step);
            before.Alpha = (float)Interpolation.Lerp(before.Alpha, withLeadUp ? 1 : 0, step);

            if (before.Alpha > 0.02f)
                placeWay();
            else if (!withLeadUp)
                before.Alpha = 0;

            placeSigns(withLeadUp, now, step, isPlayed);
        }

        /// <summary>
        /// What was wrong in words, and only where it's seen what they're about (2026-12-24: "it says the mistake but its off screen"). On a fast map the mark of a note that scrolls is
        /// often still outside the screen for as long as the rewind waits: then they come in with it, and stay until it's passed.
        /// </summary>
        private void say(bool shown, bool waiting, double step)
        {
            bool there = !Follows || DrawRectangle.Contains(ToLocalSpace(mark.Target)) && causes?.WordsAt(mark) != null;

            if (waiting)
                wasSaid = there;

            bool saying = saysSomething && shown && there && (waiting || Follows && !wasSaid);
            label.Alpha = (float)Interpolation.Lerp(label.Alpha, saying ? 1 : 0, step);

            if (!saying && label.Alpha < 0.02f)
                label.Alpha = 0;

            if (label.Alpha > 0)
                placeWords();
        }

        private void placeWords()
        {
            const float gap = 6;

            // Beside what the notes move in, as they can still be there while it's played.
            if (causes?.WordsAt(mark) is var (at, origin))
            {
                label.Origin = origin;
                label.Position = ToLocalSpace(at) + gap * new Vector2(origin.HasFlag(Anchor.x0) ? 1 : origin.HasFlag(Anchor.x2) ? -1 : 0, origin.HasFlag(Anchor.y0) ? 1 : 0);
            }
            else
            {
                float size = Math.Max((nothingThere ? dot : ring).Height, closing?.Height ?? 0);
                label.Position = ToLocalSpace(mark.Target) + new Vector2(0, size / 2 + gap);

                // The cursor can come from under the circle, or go on from it there to the one that was missed.
                if (slider == null && goesThrough(boundsOf(label)))
                {
                    var above = label.Position - new Vector2(0, size + 2 * gap + label.DrawHeight);

                    if (above.Y > 4 && !goesThrough(boundsOf(label).Offset(above - label.Position)))
                        label.Position = above;
                }
            }

            // All of them to be read, also next to the edge.
            if (label.DrawWidth + 8 < DrawWidth && label.DrawHeight + 8 < DrawHeight)
            {
                Vector2 topLeft = label.Position - label.OriginPosition;
                label.Position += Vector2.Clamp(topLeft, new Vector2(4), DrawSize - label.DrawSize - new Vector2(4)) - topLeft;
            }
        }

        /// <summary>
        /// Whether the way of the cursor that's shown goes through a place.
        /// </summary>
        private bool goesThrough(RectangleF place)
        {
            for (int i = 1; i < shownWay.Length; i++)
            {
                // It can be far between two of its points where it was fast.
                int steps = 1 + (int)((shownWay[i] - shownWay[i - 1]).Length / 4);

                for (int s = 0; s <= steps; s++)
                {
                    if (place.Contains(Vector2.Lerp(shownWay[i - 1], shownWay[i], (float)s / steps)))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The words, and where they are on the screen, while they can be seen. For tests.
        /// </summary>
        public (RectangleF at, string words)? WordsShown => Alpha > 0 && label.Alpha > 0 ? (label.ScreenSpaceDrawQuad.AABBFloat, says.Text.ToString()) : null;

        /// <summary>
        /// Where the dot and the ring are, on the screen.
        /// </summary>
        public (Vector2 dot, Vector2 ring, float radius) Shown => (dot.ScreenSpaceDrawQuad.Centre, ring.ScreenSpaceDrawQuad.Centre, ring.ScreenSpaceDrawQuad.Width / 2);

        /// <summary>
        /// What of the lead-up shows now: the way on the screen, and the signs on the notes before with what they say. For tests.
        /// </summary>
        public (Vector2[] way, (Vector2 dot, string text)[] signs, string says)? LeadUpShown => Alpha > 0 && (before.Alpha > 0 || signStates.Any(s => s.shown > 0))
            ? (before.Alpha > 0 ? shownWay.Select(v => ToScreenSpace(v)).ToArray() : Array.Empty<Vector2>(), signs.Where(s => s.dot.Alpha > 0).Select(s => (s.dot.ScreenSpaceDrawQuad.Centre, s.text.Text.ToString())).ToArray(), label.Alpha > 0 ? says.Text.ToString() : string.Empty)
            : null;

        /// <summary>
        /// The circles before the miss that something is said about, on the screen, with what's said and where. For tests.
        /// </summary>
        public (Vector2 at, float radius, string text, Vector2 textAt)[] CirclesShown => Alpha > 0 && before.Alpha > 0
            ? signs.Where(s => s.circle.Alpha > 0).Select(s => (s.circle.ScreenSpaceDrawQuad.Centre, s.circle.ScreenSpaceDrawQuad.Width / 2, s.text.Text.ToString(), s.text.ScreenSpaceDrawQuad.Centre)).ToArray()
            : Array.Empty<(Vector2, float, string, Vector2)>();

        /// <summary>
        /// Whether nothing better could be scored on a note this far off.
        /// </summary>
        private static bool isBest(Objects.HitObject note, double offBy)
        {
            if (note.HitWindows is not Scoring.HitWindows windows || windows == Scoring.HitWindows.Empty)
                return true;

            var best = new[] { Scoring.HitResult.Perfect, Scoring.HitResult.Great }.FirstOrDefault(windows.IsHitResultAllowed);
            return best == Scoring.HitResult.None || Math.Abs(offBy) <= windows.WindowFor(best);
        }

        private void placeWay()
        {
            if (lead == null)
                return;

            if (way != null)
            {
                var vertices = lead.Way.Where(w => w.time >= lead.ShownFrom).Select(w => ToLocalSpace(lead.Causes.PointerOnScreen(w.at, w.time))).ToArray();

                // Drawing it again takes time, and in osu! it stays where it is.
                if (vertices.Length > 1 && (vertices.Length != shownWay.Length || (vertices[0] - shownWay[0]).Length > 0.5f || (vertices[^1] - shownWay[^1]).Length > 0.5f))
                {
                    way.Vertices = vertices;
                    way.Position = vertices[0] - way.PositionInBoundingBox(vertices[0]);
                    shownWay = vertices;
                }
            }
        }

        /// <summary>
        /// The signs on the notes before: all of them while the rewind waits, and then the words that couldn't be seen whole come in with their notes, until those are passed.
        /// </summary>
        private void placeSigns(bool waiting, double now, double step, Func<Objects.HitObject, bool> isPlayed)
        {
            if (lead == null)
                return;

            for (int i = 0; i < signs.Length; i++)
            {
                var (note, offBy) = lead.Notes[i];
                var (signLine, signDot, text, circle, plate) = signs[i];

                // On its note where notes scroll, else on the way, where the cursor was at the click.
                Vector2? onNote = lead.Causes.PressOnScreen(note, note.StartTime);
                Vector2? pressed = onNote != null ? lead.Causes.PressOnScreen(note, note.StartTime + offBy)
                    : note.StartTime >= lead.ShownFrom - 1 && lead.WayAt(note.StartTime + offBy) is Vector2 at ? lead.Causes.PointerOnScreen(at, note.StartTime + offBy)
                    : null;

                var (shown, wasSeen) = signStates[i];

                if (waiting)
                    wasSeen = onNote == null || pressed == null || (isSeen(onNote.Value) && isSeen(pressed.Value));

                bool comesIn = !wasSeen && text.Text.ToString().Length > 0 && now <= note.StartTime && onNote != null && pressed != null && (isSeen(onNote.Value) || isSeen(pressed.Value));

                shown = (float)Interpolation.Lerp(shown, waiting || comesIn ? 1 : 0, step);

                // Once it's hit there's nothing there any more that it would be about.
                if (!waiting && ((!comesIn && shown < 0.02f) || isPlayed(note)))
                    shown = 0;

                signStates[i] = (shown, wasSeen);

                signLine.Alpha = onNote != null ? 0.6f * shown : 0;
                signDot.Alpha = text.Alpha = pressed != null ? shown : 0;
                circle.Alpha = plate.Alpha = 0;

                if (pressed == null || shown == 0)
                    continue;

                signDot.Position = ToLocalSpace(pressed.Value);
                text.Origin = Anchor.CentreLeft;
                text.Position = signDot.Position + new Vector2(8, 0);

                // Where notes scroll it isn't over those in other lanes.
                if (onNote != null && lead.Causes.WordAtPress(onNote.Value, pressed.Value) is var (at2, origin))
                {
                    text.Origin = origin;
                    text.Position = ToLocalSpace(at2) + new Vector2(0, origin.HasFlag(Anchor.y0) ? 6 : -6);
                }

                // Only where something is said about it: the others were fine.
                if (text.Text.ToString().Length > 0 && lead.Causes.CircleOnScreen(note) is var (middle, radius))
                {
                    circle.Alpha = 0.6f * shown;
                    circle.Position = ToLocalSpace(middle);
                    circle.Size = new Vector2((ToLocalSpace(middle + new Vector2(radius, 0)) - circle.Position).Length * 2);

                    // Under it, where the circle itself doesn't cover it when it appears again. Over it if there's a word already, as for circles on top of each other.
                    text.Origin = Anchor.TopCentre;
                    text.Position = circle.Position + new Vector2(0, circle.Height / 2 + 4);

                    if (signs.Take(i).Where(s => s.circle.Alpha > 0).Select(s => s.text).Append<Drawable>(label).Any(other => boundsOf(other).IntersectsWith(boundsOf(text))))
                        text.Position = circle.Position - new Vector2(0, circle.Height / 2 + 4 + text.DrawHeight);

                    // The way of the cursor can go through it.
                    var bounds = boundsOf(text).Inflate(new Vector2(4, 0));
                    plate.Alpha = 0.65f * shown;
                    plate.Position = bounds.TopLeft;
                    plate.Size = bounds.Size;
                }

                if (onNote != null)
                {
                    Vector2 between = signDot.Position - ToLocalSpace(onNote.Value);
                    signLine.Position = ToLocalSpace(onNote.Value);
                    signLine.Width = between.Length;
                    signLine.Rotation = MathHelper.RadiansToDegrees(MathF.Atan2(between.Y, between.X));
                }
            }
        }

        /// <summary>
        /// Whether somewhere on the screen is where notes that scroll are seen.
        /// </summary>
        private bool isSeen(Vector2 place) => DrawRectangle.Contains(ToLocalSpace(place)) && causes?.WordsAt(new MissMark(place, 0, place)) != null;

        private static RectangleF boundsOf(Drawable word) => new RectangleF(word.Position - word.OriginPosition, word.DrawSize);

        /// <summary>
        /// Puts the mark itself where it is now.
        /// </summary>
        private void place()
        {
            float shown = missed == null ? 1 : before.Alpha;
            dot.Alpha = mark.NotPressed ? 0 : shown;
            line.Alpha = mark.NotPressed || mark.OnIt || nothingThere ? 0 : 0.7f * shown;

            Vector2 target = ToLocalSpace(mark.Target);
            Vector2 pressed = ToLocalSpace(mark.Pressed);
            float radius = (ToLocalSpace(mark.Target + new Vector2(mark.Radius, 0)) - target).Length;

            ring.Position = target;
            ring.Size = new Vector2(radius * 2);

            centre.Position = target;

            // The line goes to the one it was for.
            Vector2 aimedFor = target;

            if (missed != null && mark.Missed is var (missedAt, missedRadius))
            {
                missed.Position = aimedFor = ToLocalSpace(missedAt);
                missed.Size = new Vector2((ToLocalSpace(missedAt + new Vector2(missedRadius, 0)) - aimedFor).Length * 2);
            }

            if (closing != null)
            {
                closing.Position = target;
                closing.Size = new Vector2(radius * 2 * (mark.ClosingRadius ?? mark.Radius) / Math.Max(mark.Radius, 1e-3f));
            }

            if (finished != null)
            {
                const float thickness = 5;
                finished.Position = target;
                finished.Size = new Vector2(radius * 2 + thickness);
                finished.InnerRadius = thickness * 2 / finished.Width;
            }

            if (slider != null && slider.Vertices.Count == 0)
            {
                var vertices = mark.BallPath!.Select(p => ToLocalSpace(p)).ToList();
                slider.PathRadius = radius;
                slider.Vertices = vertices;
                slider.Position = vertices[0] - slider.PositionInBoundingBox(vertices[0]);
                sliderStart!.Position = vertices[0];
                sliderStart.Size = new Vector2(radius * 2);
                followCircle!.Position = target;
                followCircle.Size = new Vector2((ToLocalSpace(mark.Target + new Vector2(mark.FollowRadius ?? 0, 0)) - target).Length * 2);

                if (held != null)
                {
                    var heldWay = mark.HeldPath!.Select(p => ToLocalSpace(p)).ToList();
                    held.Vertices = heldWay;
                    held.Position = heldWay[0] - held.PositionInBoundingBox(heldWay[0]);
                }
            }

            dot.Position = pressed;

            // From the edge of the cursor to the middle of what had to be hit.
            Vector2 between = aimedFor - pressed;
            line.Position = between.Length > 0 ? pressed + between / between.Length * dot.Width / 2 : pressed;
            line.Width = Math.Max(0, between.Length - dot.Width / 2);
            line.Rotation = MathHelper.RadiansToDegrees(MathF.Atan2(between.Y, between.X));
        }
    }
}
