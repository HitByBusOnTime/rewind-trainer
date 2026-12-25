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
using osu.Game.Rulesets.Objects;
using osu.Game.Screens.Play;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Says how accurate the player has to be in a part of a Practice map (<see cref="PracticePart.Accuracy"/>), while its music plays before the first note
    /// (2026-12-24: "when a section uses this to tell at the start of it like accuracy incresed to 50% or something"). Under where a map of several key layouts says which one is next.
    /// </summary>
    public partial class AccuracySign : CompositeDrawable
    {
        /// <summary>
        /// The least it can be read for, and how long before the first note it starts to go, in real milliseconds.
        /// </summary>
        private const double least = 700, before_first = 300;

        /// <summary>
        /// When it's said for each part that has a level, and until when, in the song's time.
        /// </summary>
        private readonly (double from, double until, double level)[] signs;

        private readonly OsuSpriteText text;

        private readonly Func<double, bool> isDoneUntil;

        private int said;

        [Resolved(CanBeNull = true)]
        private GameplayClockContainer? gameplayClock { get; set; }

        /// <param name="beatmap">The map.</param>
        /// <param name="isDoneUntil">See <see cref="ModRewind.IsDoneUntil"/>.</param>
        public AccuracySign(IBeatmap beatmap, Func<double, bool> isDoneUntil)
        {
            this.isDoneUntil = isDoneUntil;

            // Shown by real time, not by the song's.
            Clock = new FramedClock(new StopwatchClock(true));
            signs = SignsOf(beatmap).ToArray();
            RelativeSizeAxes = Axes.Both;

            InternalChild = text = new OsuSpriteText
            {
                Anchor = Anchor.Centre,
                Origin = Anchor.Centre,
                Y = 60,
                Font = OsuFont.Default.With(size: 40, weight: FontWeight.Bold),
                Alpha = 0,
            };
        }

        public static IEnumerable<(double from, double until, double level)> SignsOf(IBeatmap beatmap) => beatmap.PracticeParts.Where(p => p.Accuracy != null).OrderBy(p => p.At).Select(p =>
        {
            var timing = beatmap.ControlPointInfo.TimingPointAt(p.At);
            double musicStarts = p.At - timing.BeatLength * (p.CountIn ?? timing.TimeSignature.Numerator);

            // Not while the part before is still played.
            double beforeEnds = beatmap.HitObjects.Where(h => h.StartTime < p.At - 1).Select(h => h.GetEndTime()).DefaultIfEmpty(double.NegativeInfinity).Max();

            return (Math.Max(musicStarts, beforeEnds), p.At, p.Accuracy!.Value);
        });

        /// <summary>
        /// What's said now, or null.
        /// </summary>
        public string? Shown => text.Alpha > 0 ? text.Text.ToString() : null;

        protected override void Update()
        {
            base.Update();

            if (gameplayClock == null || !gameplayClock.IsRunning || gameplayClock.IsRewinding)
                return;

            double now = gameplayClock.CurrentTime;
            int here = signs.Count(s => s.from <= now);

            // Only the first time it gets there, not when a rewind went back over it.
            if (here <= said)
                return;

            // Not while the part before can still go back.
            if (!isDoneUntil(signs[here - 1].until))
                return;

            said = here;

            var (_, until, level) = signs[here - 1];

            // Skipped to somewhere after it.
            if (now > until)
                return;

            double left = (until - now) / Math.Max(gameplayClock.GetTrueGameplayRate(), 0.01);

            text.ClearTransforms();
            text.Text = PracticeAccuracy.Describe(level);
            text.FadeIn(100).Delay(Math.Max(least, left - before_first)).FadeOut(200);
        }
    }
}
