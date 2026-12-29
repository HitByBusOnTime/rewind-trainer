// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Diagnostics;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Game.Database;

namespace osu.Game.Screens.Play
{
    /// <summary>
    /// Rewind Trainer: how smoothly a song played, written to the log when the player is gone (2026-12-19: "its lag in osu on any map actualy"). A frame that took
    /// longer than <see cref="STUTTER_MS"/> is a stutter; each is told apart by whether the game stopped for a memory clean-up in it, and whether the Practice maps were being made.
    /// </summary>
    public partial class PlayWatch : Component
    {
        /// <summary>
        /// A frame longer than this is seen as a stutter: under 40 frames a second.
        /// </summary>
        public const double STUTTER_MS = 25;

        private readonly GameplayClockContainer gameplay;
        private readonly PracticeMapUpdater? updater;

        public int Frames { get; private set; }
        public int Stutters { get; private set; }
        public int StuttersWithCleanUp { get; private set; }
        public int StuttersWhileMaking { get; private set; }
        public double Worst { get; private set; }

        private double played;
        private int lastCollections = -1;
        private int[]? collectionsAtStart;
        private TimeSpan pausedAtStart;

        public PlayWatch(GameplayClockContainer gameplay, PracticeMapUpdater? updater, Guid map)
        {
            this.gameplay = gameplay;
            this.updater = updater;

            updater?.PlayerComing(this, map);
        }

        protected override void Update()
        {
            base.Update();

            // Every clean-up counts for generation 0 as well.
            int collections = GC.CollectionCount(0);
            bool cleanedUp = lastCollections >= 0 && collections != lastCollections;
            lastCollections = collections;

            if (!gameplay.IsRunning || gameplay.IsPaused.Value)
                return;

            if (collectionsAtStart == null)
            {
                collectionsAtStart = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
                pausedAtStart = GC.GetTotalPauseDuration();
                return;
            }

            double ms = Clock.ElapsedFrameTime;

            Frames++;
            played += ms;

            if (ms <= STUTTER_MS)
                return;

            Stutters++;
            Worst = Math.Max(Worst, ms);

            if (cleanedUp)
                StuttersWithCleanUp++;

            if (updater?.Working == true)
                StuttersWhileMaking++;
        }

        public string Report()
        {
            if (collectionsAtStart == null || Frames == 0)
                return "[lag] nothing played";

            string cleanUps = $"{GC.CollectionCount(0) - collectionsAtStart[0]}/{GC.CollectionCount(1) - collectionsAtStart[1]}/{GC.CollectionCount(2) - collectionsAtStart[2]}";
            double paused = (GC.GetTotalPauseDuration() - pausedAtStart).TotalMilliseconds;

            using var game = Process.GetCurrentProcess();

            return $"[lag] {played / 1000:N0} s played at {Frames / (played / 1000):N0} frames a second: {Stutters} over {STUTTER_MS:N0} ms (worst {Worst:N0} ms), "
                   + $"{StuttersWithCleanUp} of them with a memory clean-up, {StuttersWhileMaking} while Practice maps were made; clean-ups {cleanUps} (generation 0/1/2), "
                   + $"{paused:N0} ms stopped for them in all; memory {GC.GetTotalMemory(false) / 1048576:N0} MB, the game {game.WorkingSet64 / 1048576:N0} MB";
        }

        protected override void Dispose(bool isDisposing)
        {
            if (isDisposing)
            {
                Logger.Log(Report());
                updater?.PlayerGone(this);
            }

            base.Dispose(isDisposing);
        }
    }
}
