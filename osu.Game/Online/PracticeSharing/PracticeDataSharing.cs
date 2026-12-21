// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Development;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Configuration;
using osu.Game.Overlays;
using osu.Game.Screens.Play;

namespace osu.Game.Online.PracticeSharing
{
    /// <summary>
    /// Shares the practice record of players who said yes, so the trainer can be made better from more than one player's plays
    /// (2026-12-20: "can you make it colect data from the people that have this so i can use it to improve it").
    /// </summary>
    /// <remarks>
    /// Asked once, nothing is sent before a yes, never while a map is played, and turning it off deletes what was sent.
    /// </remarks>
    public partial class PracticeDataSharing : Component
    {
        /// <summary>
        /// The server that collects it, ending with a slash (a Cloudflare Worker). Without one nothing is asked or sent.
        /// </summary>
        public static readonly Uri? ENDPOINT = new Uri("https://rewind-trainer-data.rewind-trainer.workers.dev/");

        /// <summary>
        /// How often to look for something new to send, in milliseconds.
        /// </summary>
        private const double check_every = 60_000;

        /// <summary>
        /// How long to wait after the server couldn't be reached, in milliseconds.
        /// </summary>
        private const double after_failing = 10 * 60_000;

        [Resolved]
        private Storage storage { get; set; } = null!;

        [Resolved]
        private OsuConfigManager config { get; set; } = null!;

        [Resolved]
        private OsuGameBase game { get; set; } = null!;

        [Resolved]
        private IDialogOverlay? dialogs { get; set; }

        [Resolved]
        private ILocalUserPlayInfo? playInfo { get; set; }

        [Resolved]
        private IOverlayManager? overlays { get; set; }

        /// <summary>
        /// The question while it's up, and when it went up.
        /// </summary>
        private ShareDataDialog? asking;

        private double askedAt;

        /// <summary>
        /// The question was seen and closed without an answer: asked again at the next start, not now.
        /// </summary>
        private bool notNow;

        private readonly Uri? endpoint;
        private Bindable<bool> share = null!;
        private PracticeDataUploader? uploader;
        private Task? running;
        private double waitUntil;

        /// <param name="endpoint">Another server; tests that don't give one ask nothing and send nothing.</param>
        public PracticeDataSharing(Uri? endpoint = null)
        {
            this.endpoint = endpoint ?? (DebugUtils.IsNUnitRunning ? null : ENDPOINT);
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            if (endpoint == null)
                return;

            uploader = new PracticeDataUploader(storage, endpoint, game.Version);
            share = config.GetBindable<bool>(OsuSetting.SharePracticeData);
            share.BindValueChanged(e =>
            {
                waitUntil = 0;

                if (e.OldValue && !e.NewValue)
                    start(() => uploader.DeleteAsync());
            });

            // Asked once the menu can show it. Pushed at a fixed 3 s after the start, it came during the intro, which closes every
            // pop-up at once: nobody was ever asked, and nothing was shared (found 2026-12-21, 0 uploads after v1.22 and v1.23).
            if (!config.Get<bool>(OsuSetting.SharePracticeDataAsked))
                Scheduler.AddDelayed(askWhenItCanBeSeen, 500, true);

            Scheduler.AddDelayed(check, 10_000);
            Scheduler.AddDelayed(check, check_every, true);
        }

        private void askWhenItCanBeSeen()
        {
            if (notNow || dialogs == null || config.Get<bool>(OsuSetting.SharePracticeDataAsked))
                return;

            if (asking != null)
            {
                if (asking.State.Value == Visibility.Visible)
                    return;

                // Closed the moment it came up (a screen that allows no pop-ups came first): it wasn't seen, so ask again.
                // Closed later without an answer (Esc, a click outside): that's "not now".
                notNow = Time.Current - askedAt > 1000;
                asking = null;
                return;
            }

            if (overlays?.OverlayActivationMode.Value is OverlayActivation.Disabled or OverlayActivation.UserTriggered
                || playInfo?.PlayingState.Value is LocalUserPlayingState.Playing or LocalUserPlayingState.Break)
                return;

            dialogs.Push(asking = new ShareDataDialog());
            askedAt = Time.Current;
        }

        private void check()
        {
            if (uploader == null || running?.IsCompleted == false || Time.Current < waitUntil || playInfo?.PlayingState.Value is LocalUserPlayingState.Playing or LocalUserPlayingState.Break)
                return;

            if (uploader.DeletePending)
                start(() => uploader.DeletePendingAsync());
            else if (share.Value)
                start(() => uploader.UploadAsync());
        }

        private void start(Func<Task<bool>> work)
        {
            if (running?.IsCompleted == false)
            {
                // Turned off while sending: delete once that's done.
                Scheduler.AddDelayed(() => start(work), 1000);
                return;
            }

            running = Task.Run(async () =>
            {
                try
                {
                    if (!await work().ConfigureAwait(false))
                        Schedule(() => waitUntil = Time.Current + after_failing);
                }
                catch (Exception e)
                {
                    Logger.Log($"[share] {e.Message}");
                    Schedule(() => waitUntil = Time.Current + after_failing);
                }
            });
        }
    }
}
