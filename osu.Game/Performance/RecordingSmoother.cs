// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Threading;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Configuration;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Screens.Play;

namespace osu.Game.Performance
{
    /// <summary>
    /// Makes OBS recordings of the game smooth by itself: while OBS captures it, it's drawn at a rate that fits both the video and the screen (<see cref="RecordingFrameRate"/>).
    /// </summary>
    /// <remarks>
    /// The player's words (2026-12-23): "it should be automaticaly working so the recording dosent look dogshit". On their 50 Hz screen the game draws 100 frames a second,
    /// and a video of 60 then moves by 20, 20 and 10 ms over and over.
    /// </remarks>
    [SupportedOSPlatform("windows")]
    public partial class RecordingSmoother : Component
    {
        protected virtual double TimeBetweenChecks => 1000;

        /// <summary>
        /// How many times a second the screen shows a picture.
        /// </summary>
        protected virtual double ScreenRate => host.Window?.CurrentDisplayMode.Value.RefreshRate ?? 0;

        /// <summary>
        /// How many frames a second the game really draws, or null while it's behind another window, where it draws less on purpose.
        /// </summary>
        protected virtual double? FramesDrawn => host.IsActive.Value ? host.DrawThread.Clock.FramesPerSecond : null;

        [Resolved]
        private GameHost host { get; set; } = null!;

        [Resolved]
        private FrameworkConfigManager config { get; set; } = null!;

        [Resolved]
        private ILocalUserPlayInfo? playInfo { get; set; }

        private IBindable<LocalUserPlayingState>? playing;
        private bool newMap;

        /// <summary>
        /// How many frames a second there were in the map that's played: all checks together, how many, and the fewest.
        /// </summary>
        private (double sum, int checks, double least) inMap;

        private RecordingFrameRate? recording;

        protected override void LoadComplete()
        {
            base.LoadComplete();

            playing = playInfo?.PlayingState.GetBoundCopy();
            playing?.BindValueChanged(state =>
            {
                if (state.NewValue == LocalUserPlayingState.NotPlaying)
                    mapEnded();
            }, true);

            Scheduler.AddDelayed(check, TimeBetweenChecks, true);
        }

        private void check()
        {
            // With vertical sync the screen decides when the game draws.
            double? video = config.Get<FrameSync>(FrameworkSetting.FrameSync) == FrameSync.VSync ? null : VideoRateOf(Environment.ProcessId);

            if (video is not double fps)
            {
                stop();
                return;
            }

            double screen = ScreenRate;

            if (recording == null || !recording.IsFor(screen, fps))
            {
                stop();
                recording = new RecordingFrameRate(screen, fps);
                Logger.Log($"[recording] OBS captures the game for a video of {fps:0.##} fps, on a screen of {screen:0.##} Hz: drawing {recording.Rate:0.##} frames a second");
            }

            // The game sets its own rate again when the frame limiter or the screen changes.
            var own = recording.Before(host.MaximumDrawHz, host.MaximumUpdateHz);

            // Song select and loading a map are slow for a while, which says nothing about how it goes while playing: in the player's first recording that left a whole map at 120.
            if (playing?.Value == LocalUserPlayingState.Playing && FramesDrawn is double drawn)
            {
                if (newMap)
                {
                    recording.StartOver();
                    newMap = false;
                }

                inMap = (inMap.sum + drawn, inMap.checks + 1, inMap.checks == 0 ? drawn : Math.Min(inMap.least, drawn));

                if (recording.Drawn(drawn))
                    Logger.Log($"[recording] only {drawn:0} frames a second: drawing {recording.Rate:0.##} for the rest of this map");
            }

            (host.MaximumDrawHz, host.MaximumUpdateHz) = recording.Limits(own.draw, own.update);
        }

        private void mapEnded()
        {
            if (inMap.checks > 0)
                Logger.Log($"[recording] {inMap.sum / inMap.checks:0} frames a second in this map, {inMap.least:0} at least");

            inMap = default;
            newMap = true;
        }

        private void stop()
        {
            if (recording == null)
                return;

            (host.MaximumDrawHz, host.MaximumUpdateHz) = recording.Before(host.MaximumDrawHz, host.MaximumUpdateHz);
            recording = null;
            Logger.Log($"[recording] OBS no longer captures the game: drawing {host.MaximumDrawHz:0.##} frames a second again");
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);

            if (recording != null)
                (host.MaximumDrawHz, host.MaximumUpdateHz) = recording.Before(host.MaximumDrawHz, host.MaximumUpdateHz);
        }

        /// <summary>
        /// The frame rate of the video OBS captures a program for, or null if it doesn't.
        /// </summary>
        internal static double? VideoRateOf(int process)
        {
            // OBS keeps this one open for as long as it captures (WINDOW_HOOK_KEEPALIVE in its graphics-hook-info.h).
            try
            {
                if (!Mutex.TryOpenExisting($"CaptureHook_KeepAlive{process}", out var alive))
                    return null;

                alive.Dispose();
            }
            catch (UnauthorizedAccessException)
            {
                // It's there, but OBS runs as administrator.
            }
            catch (IOException)
            {
                return null;
            }

            try
            {
                using (var file = MemoryMappedFile.OpenExisting($"CaptureHook_HookInfo{process}", MemoryMappedFileRights.Read))
                using (var info = file.CreateViewAccessor(hook_info_frame_interval, sizeof(ulong), MemoryMappedFileAccess.Read))
                    return RecordingFrameRate.VideoRate(info.ReadUInt64(0));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return RecordingFrameRate.USUAL_VIDEO;
            }
        }

        /// <summary>
        /// Where "frame_interval" is in OBS's "struct hook_info", which it keeps the same so that old and new versions work together.
        /// </summary>
        private const int hook_info_frame_interval = 56;
    }
}
