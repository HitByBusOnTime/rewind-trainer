// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Timing;
using osu.Game.Beatmaps;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Rulesets.AllModes;
using osu.Game.Screens.Play;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Says that an SS is needed from here on, in the short pause a Practice map makes before a foundation (<see cref="PracticePart.Foundation"/>, 2026-12-24: "just to be a small pause and to be
    /// writhen just SS"). A map that switches between modes says it with the mode's name (<see cref="DrawableAllModesRuleset"/>).
    /// </summary>
    public partial class FoundationSign : CompositeDrawable
    {
        public const string SS = "SS";

        private readonly IBeatmap beatmap;

        /// <summary>
        /// Where each foundation begins that doesn't follow another one like it: once the music of the part before is over. And what's said there.
        /// </summary>
        private readonly (double from, string text)[] starts;

        private readonly OsuSpriteText text;

        private readonly Func<double, bool> isDoneUntil;

        private int said;

        [Resolved(CanBeNull = true)]
        private GameplayClockContainer? gameplayClock { get; set; }

        /// <param name="beatmap">The map.</param>
        /// <param name="hides">Whether parts are played with Hidden (<see cref="HiddenParts"/>).</param>
        /// <param name="isDoneUntil">See <see cref="ModRewind.IsDoneUntil"/>.</param>
        public FoundationSign(IBeatmap beatmap, bool hides, Func<double, bool> isDoneUntil)
        {
            this.beatmap = beatmap;
            this.isDoneUntil = isDoneUntil;
            starts = startsOf(beatmap, hides).ToArray();
            RelativeSizeAxes = Axes.Both;

            // The song is stopped for it, and by its time the sign would never go.
            Clock = new FramedClock(new StopwatchClock(true));

            InternalChild = text = new OsuSpriteText
            {
                Anchor = Anchor.Centre,
                Origin = Anchor.Centre,
                Font = OsuFont.Default.With(size: 64, weight: FontWeight.Bold),
                Alpha = 0,
            };
        }

        private static IEnumerable<(double from, string text)> startsOf(IBeatmap beatmap, bool hides)
            => DrawableAllModesRuleset.Turns(beatmap.PracticeParts.Select(p => (p.At, PracticeMapBuilder.EndOfMusic(beatmap, p), (int)KindOf(p, hides)))).Where(t => t.mode != (int)Kind.Any)
                                      .Select(t => (t.from, TextOf((Kind)t.mode)));

        /// <summary>
        /// What's asked for in a part.
        /// </summary>
        public enum Kind
        {
            Any,
            SS,
            HiddenSS
        }

        /// <param name="part">The part.</param>
        /// <param name="hides">Whether parts are played with Hidden (<see cref="HiddenParts"/>).</param>
        public static Kind KindOf(PracticePart part, bool hides) => !part.Foundation ? Kind.Any : hides && part.Hidden == true ? Kind.HiddenSS : Kind.SS;

        /// <summary>
        /// What's said for it: "SS hiden" (2026-12-26).
        /// </summary>
        public static string TextOf(Kind kind) => kind switch
        {
            Kind.SS => SS,
            Kind.HiddenSS => $"{SS} {HiddenSigns.SAYS}",
            _ => string.Empty
        };

        /// <summary>
        /// What's said now, if anything.
        /// </summary>
        public string? Shown => text.Alpha > 0 ? text.Text.ToString() : null;

        protected override void Update()
        {
            base.Update();

            if (gameplayClock == null || !gameplayClock.IsRunning || gameplayClock.IsRewinding)
                return;

            double now = gameplayClock.CurrentTime;
            int here = starts.Count(s => s.from <= now);

            // Only the first time it gets there, not when a rewind went back over it.
            if (here <= said)
                return;

            // Not while the part before can still go back.
            if (!isDoneUntil(starts[here - 1].from))
                return;

            said = here;
            text.Text = starts[here - 1].text;

            // Nothing plays yet before the first part.
            bool hold = !double.IsNegativeInfinity(starts[here - 1].from);
            var timing = beatmap.ControlPointInfo.TimingPointAt(beatmap.HitObjects.Select(h => h.StartTime).Where(t => t >= now).DefaultIfEmpty(now).Min());

            // Once the playfield has this frame's time (see DrawableAllModesRuleset).
            ScheduleAfterChildren(() =>
            {
                if (hold)
                    gameplayClock.HoldClock();

                text.FadeIn(100);

                Scheduler.AddDelayed(() =>
                {
                    text.FadeOut(300);

                    if (hold)
                        gameplayClock.ReleaseClock();
                }, timing.BeatLength * timing.TimeSignature.Numerator);
            });
        }
    }
}
