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
    /// Says what's different in a part of a Practice map while its music plays before the first note: how accurate the player has to be (<see cref="PracticePart.Accuracy"/>,
    /// 2026-12-24: "when a section uses this to tell at the start of it like accuracy incresed to 50% or something") and whether it's played with Hidden (<see cref="PracticePart.Hidden"/>).
    /// Under where a map of several key layouts says which one is next.
    /// </summary>
    public partial class PartSign : CompositeDrawable
    {
        /// <summary>
        /// The least it can be read for, and how long before the first note it starts to go, in real milliseconds.
        /// </summary>
        private const double least = 700, before_first = 300;

        /// <summary>
        /// When it's said for each part that has something to say, and until when, in the song's time.
        /// </summary>
        private readonly (double from, double until, string text)[] signs;

        private readonly OsuSpriteText text;

        private readonly Func<double, bool> isDoneUntil;

        private int said;

        [Resolved(CanBeNull = true)]
        private GameplayClockContainer? gameplayClock { get; set; }

        /// <param name="beatmap">The map.</param>
        /// <param name="says">What's said at each part (<see cref="TextFor"/>), or null for nothing.</param>
        /// <param name="isDoneUntil">See <see cref="ModRewind.IsDoneUntil"/>.</param>
        public PartSign(IBeatmap beatmap, IEnumerable<(PracticePart part, string? text)> says, Func<double, bool> isDoneUntil)
        {
            this.isDoneUntil = isDoneUntil;

            // Shown by real time, not by the song's.
            Clock = new FramedClock(new StopwatchClock(true));
            signs = says.Where(s => s.text != null).OrderBy(s => s.part.At).Select(s => (StartOf(beatmap, s.part), s.part.At, s.text!)).ToArray();
            RelativeSizeAxes = Axes.Both;

            InternalChild = text = CreateText();
        }

        /// <summary>
        /// Where and how it's said, also when a hard spot comes back after the map.
        /// </summary>
        public static OsuSpriteText CreateText() => new OsuSpriteText
        {
            Anchor = Anchor.Centre,
            Origin = Anchor.Centre,
            Y = 60,
            Font = OsuFont.Default.With(size: 40, weight: FontWeight.Bold),
            Alpha = 0,
        };

        /// <summary>
        /// What's said about a part, or null if there's nothing to say.
        /// </summary>
        /// <param name="part">The part.</param>
        /// <param name="hides">Whether parts are played with Hidden (<see cref="HiddenParts"/>).</param>
        /// <param name="accurate">Whether it matters how accurate the player is.</param>
        public static string? TextFor(PracticePart part, bool hides, bool accurate)
        {
            string? accuracy = accurate && part.Accuracy is double level ? PracticeAccuracy.Describe(level) : null;

            if (!hides || part.Hidden != true)
                return accuracy;

            return accuracy == null ? HiddenSigns.SAYS : $"{accuracy} {HiddenSigns.SAYS}";
        }

        /// <summary>
        /// When the music of a part starts before its first note, but not while the part before is still played.
        /// </summary>
        public static double StartOf(IBeatmap beatmap, PracticePart part)
        {
            var timing = beatmap.ControlPointInfo.TimingPointAt(part.At);
            double musicStarts = part.At - timing.BeatLength * (part.CountIn ?? timing.TimeSignature.Numerator);
            double beforeEnds = beatmap.HitObjects.Where(h => h.StartTime < part.At - 1).Select(h => h.GetEndTime()).DefaultIfEmpty(double.NegativeInfinity).Max();

            return Math.Max(musicStarts, beforeEnds);
        }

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

            var (_, until, says) = signs[here - 1];

            // Skipped to somewhere after it.
            if (now > until)
                return;

            double left = (until - now) / Math.Max(gameplayClock.GetTrueGameplayRate(), 0.01);

            text.ClearTransforms();
            text.Text = says;
            text.FadeIn(100).Delay(Math.Max(least, left - before_first)).FadeOut(200);
        }
    }
}
