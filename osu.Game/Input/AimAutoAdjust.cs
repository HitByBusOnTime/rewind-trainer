// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Handlers.Mouse;
using osu.Framework.Input.Handlers.Tablet;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Overlays;
using osu.Game.Overlays.Notifications;
using osu.Game.Screens.Play;
using osuTK;

namespace osu.Game.Input
{
    /// <summary>
    /// Rewind Trainer: keeps the tablet's area and the mouse's sensitivity fitted to where the player's clicks land, by itself
    /// (2026-12-22: "auto adjust should be automatic, not a button that you can turn on and off").
    /// </summary>
    /// <remarks>
    /// After each osu! play <see cref="AimAdjust"/> looks at all plays with the settings it was played with. Nothing changes while a map is played, and the player is told what changed.
    /// Settings it changed once are never changed again: whoever puts them back by hand wants them, and it can't go back and forth between two.
    /// Tried on made-up players (2026-12-22): settings that fit stayed in all but 1% of 128 plays each, others were right after one or two changes, most within 16 plays.
    /// </remarks>
    public partial class AimAutoAdjust : Component
    {
        [Resolved]
        private GameHost host { get; set; } = null!;

        [Resolved]
        private Storage storage { get; set; } = null!;

        [Resolved]
        private INotificationOverlay? notifications { get; set; }

        [Resolved]
        private ILocalUserPlayInfo? playInfo { get; set; }

        private readonly ITabletHandler? givenTablet;
        private readonly MouseHandler? givenMouse;

        private AimSettings? playedWith;
        private Task<(AimSettings settings, AimSettings? change, AimAdjust.Advice advice)>? working;

        /// <summary>
        /// The settings of the last play, if they weren't looked at yet. For tests.
        /// </summary>
        internal AimSettings? Waiting => playedWith;

        /// <summary>
        /// How often it was worked out whether the settings fit. For tests.
        /// </summary>
        internal int Looked { get; private set; }

        /// <param name="tablet">Another tablet than the game's, for tests.</param>
        /// <param name="mouse">Another mouse than the game's, for tests.</param>
        public AimAutoAdjust(ITabletHandler? tablet = null, MouseHandler? mouse = null)
        {
            givenTablet = tablet;
            givenMouse = mouse;
        }

        private ITabletHandler? tablet => givenTablet ?? AimSettings.TabletOf(host);

        private MouseHandler? mouse => givenMouse ?? AimSettings.MouseOf(host);

        /// <summary>
        /// The clicks of a play were added to the <see cref="AimRecord"/>. Can be called from any thread.
        /// </summary>
        public void PlayRecorded(AimSettings settings) => Interlocked.Exchange(ref playedWith, settings);

        protected override void Update()
        {
            base.Update();

            if (playInfo != null && playInfo.PlayingState.Value != LocalUserPlayingState.NotPlaying)
                return;

            if (working != null)
            {
                if (!working.IsCompleted)
                    return;

                var done = working;
                working = null;
                Looked++;

                if (done.IsFaulted)
                    Logger.Error(done.Exception, "Couldn't work out the tablet or mouse settings");
                else if (done.GetResultSafely() is (var settings, AimSettings change, var advice))
                    adjust(settings, change, advice);
            }
            else if (Interlocked.Exchange(ref playedWith, null) is AimSettings played && now(played.Tablet)?.SameAs(played) == true)
            {
                Vector2? size = played.Tablet ? tablet?.Tablet.Value?.Size : null;

                working = Task.Run(() =>
                {
                    var (settings, plays, changedBefore) = AimRecord.Read(storage, played);
                    var advice = changedBefore ? new AimAdjust.Advice() : AimAdjust.For(settings, plays, size);
                    return (played, advice.Change, advice);
                });
            }
        }

        /// <summary>
        /// The settings now, as <see cref="AimSettings.Now"/> but without the screen, which is only known in a play.
        /// </summary>
        private AimSettings? now(bool withTablet)
        {
            if (withTablet)
                return tablet is ITabletHandler t && t.Tablet.Value != null ? AimSettings.Of(t, Vector2.One) : null;

            return mouse is MouseHandler m ? AimSettings.Of(m) : null;
        }

        private void adjust(AimSettings settings, AimSettings change, AimAdjust.Advice advice)
        {
            // Changed by hand in the meantime: it was worked out for something else.
            if (now(settings.Tablet)?.SameAs(settings) != true)
                return;

            if (settings.Tablet)
            {
                var t = tablet!;
                t.AreaSize.Value = change.Area;
                t.AreaOffset.Value = change.Middle;
                t.Rotation.Value = change.Rotation;
            }
            else
                mouse!.Sensitivity.Value = change.Sensitivity;

            // As the device took it.
            if (now(settings.Tablet) is not AimSettings changed || changed.SameAs(settings))
                return;

            AimRecord.WriteChanged(storage, settings);

            string text = textFor(settings, changed, advice);
            Logger.Log($"[adjust] {text.ReplaceLineEndings(" ")} ({advice.Clicks} clicks)");

            notifications?.Post(new SimpleNotification
            {
                Icon = settings.Tablet ? FontAwesome.Solid.PenFancy : FontAwesome.Solid.MousePointer,
                Text = text,
            });
        }

        private static string textFor(AimSettings from, AimSettings to, AimAdjust.Advice advice)
            => $"{(from.Tablet ? "Your tablet area" : "Your mouse sensitivity")} was adjusted to where your clicks land: {string.Join(", ", differences(from, to))}. "
               + $"In your {advice.Plays:N0} plays with the old settings about {advice.MoreOnCircle:N0} more clicks would have been on the circle.\n\n"
               + "It can feel a little different at first. If you set the old values again in the settings, they stay.";

        private static IEnumerable<string> differences(AimSettings from, AimSettings to)
        {
            if (!from.Tablet)
            {
                yield return $"{from.Sensitivity:0.##}x to {to.Sensitivity:0.##}x";
                yield break;
            }

            if (from.Area.X != to.Area.X) yield return $"width {from.Area.X:0.#} to {to.Area.X:0.#}";
            if (from.Area.Y != to.Area.Y) yield return $"height {from.Area.Y:0.#} to {to.Area.Y:0.#}";
            if (from.Middle.X != to.Middle.X) yield return $"X offset {from.Middle.X:0.#} to {to.Middle.X:0.#}";
            if (from.Middle.Y != to.Middle.Y) yield return $"Y offset {from.Middle.Y:0.#} to {to.Middle.Y:0.#}";
            if (from.Rotation != to.Rotation) yield return $"rotation {from.Rotation:0.#} to {to.Rotation:0.#}";
        }
    }
}
