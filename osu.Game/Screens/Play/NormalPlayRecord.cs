// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;

namespace osu.Game.Screens.Play
{
    /// <summary>
    /// Rewind Trainer: a play without a rewind mod goes into the practice record too, so the Practice map learns from every play, whatever the mods
    /// (2026-12-19: "make it get data for pratice maps using all the mods not just rewind oveload and just normal plays").
    /// Each miss is written as a slip: the map plays on, at its own speed. The lines are kept until the play pauses or ends, as a play with many misses
    /// would otherwise open the file again for each one.
    /// </summary>
    public partial class NormalPlayRecord : Component
    {
        private readonly DrawableRuleset drawableRuleset;
        private readonly GameplayClockContainer gameplay;
        private readonly ScoreProcessor scoreProcessor;
        private readonly List<Mode> modes = new List<Mode>();

        [Resolved]
        private Storage? storage { get; set; }

        /// <summary>
        /// First tries and misses of the play, in all modes, for the game's log.
        /// </summary>
        public int Tried { get; private set; }

        public int Missed { get; private set; }

        private bool ended;

        private class Mode
        {
            public readonly DrawableRuleset Ruleset;
            public readonly HashSet<HitObject> Notes;
            public PracticeLog? Log;

            public Mode(DrawableRuleset ruleset)
            {
                Ruleset = ruleset;
                Notes = ruleset.Objects.ToHashSet();
            }
        }

        public NormalPlayRecord(DrawableRuleset drawableRuleset, GameplayClockContainer gameplay, ScoreProcessor scoreProcessor)
        {
            this.drawableRuleset = drawableRuleset;
            this.gameplay = gameplay;
            this.scoreProcessor = scoreProcessor;
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            // A map of every mode: each records its own play, as the rewind mods do in it.
            var rulesets = drawableRuleset is DrawableAllModesRuleset allModes ? allModes.Modes : new[] { drawableRuleset };

            // The rewind mods record their own play, also each mode's in a map of every mode.
            foreach (var ruleset in rulesets.Where(r => !r.Mods.OfType<ModRewind>().Any()))
            {
                var mode = new Mode(ruleset);
                modes.Add(mode);
                ruleset.Playfield.NewResult += (_, result) => onNewResult(mode, result);
            }

            scoreProcessor.HasCompleted.BindValueChanged(completed =>
            {
                if (completed.NewValue)
                    end();
            });

            gameplay.IsPaused.BindValueChanged(paused =>
            {
                if (paused.NewValue)
                    flush();
            });
        }

        private void onNewResult(Mode mode, JudgementResult result)
        {
            var ruleset = mode.Ruleset;

            if (ended || storage == null || drawableRuleset.HasReplayLoaded.Value || ruleset.PlayedBeatmap is not IBeatmap beatmap)
                return;

            mode.Log ??= new PracticeLog(storage, beatmap, ruleset.Ruleset, ruleset.Mods) { WritesAtEnd = true };

            // Why it was missed, told now from the presses up to this moment (see MissCauses).
            string? cause = result.IsHit ? ModRewind.MissesTheBest(beatmap, result) ? "timing" : null : ruleset.CauseOf(result);

            // The map's own speed: the mods that change it are with the play.
            bool first = mode.Log.Tried(result, 1, false, cause);

            if (first && result.Judgement.MaxResult.IsBasic())
                Tried++;

            // What the rewind mods count as a miss in every mode, also a hit that isn't the best in a part for timing. Catch's droplets aren't.
            if (!ModRewind.IsMiss(result) && !ModRewind.MissesTheBest(beatmap, result) || result.Judgement.MaxResult == HitResult.SmallTickHit)
                return;

            var hitObject = result.HitObject;
            double now = ruleset.FrameStableClock.CurrentTime;

            // A note is missed where it is, even if clicked too early. The rest of a long one goes wrong where it's let go of.
            double missed = mode.Notes.Contains(hitObject) ? hitObject.StartTime : System.Math.Min(hitObject.StartTime, now);

            mode.Log.Slipped(now, missed, 1, first, false, cause);

            if (first)
                Missed++;
        }

        protected override void Update()
        {
            base.Update();

            if (ended || !gameplay.IsRunning || gameplay.IsPaused.Value)
                return;

            // Capped, so a stall isn't counted as practice. Only the mode being played, in a map of every mode.
            var playing = drawableRuleset is DrawableAllModesRuleset allModes ? allModes.Modes[allModes.Playing.Value] : drawableRuleset;

            modes.FirstOrDefault(m => m.Ruleset == playing)?.Log?.AddTime(System.Math.Min(Time.Elapsed, 100));
        }

        private void flush()
        {
            foreach (var mode in modes)
                mode.Log?.Flush();
        }

        private void end()
        {
            if (ended)
                return;

            ended = true;

            if (modes.All(m => m.Log == null))
                return;

            foreach (var mode in modes)
                mode.Log?.End(mode.Log.AllTried);

            Logger.Log($"[record] played without rewinding: {Tried} first tries, {Missed} missed; the Practice map learns from it");
        }

        protected override void Dispose(bool isDisposing)
        {
            end();
            base.Dispose(isDisposing);
        }
    }
}
