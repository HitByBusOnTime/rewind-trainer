// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Diagnostics;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Performance;
using osu.Game.Rulesets.Objects;
using osuTK;

namespace osu.Game.Rulesets.Osu.Objects.Drawables.Connections
{
    public class FollowPointLifetimeEntry : LifetimeEntry
    {
        public event Action? Invalidated;
        public readonly OsuHitObject Start;

        public FollowPointLifetimeEntry(OsuHitObject start)
        {
            Start = start;
            LifetimeStart = Start.StartTime;
        }

        private OsuHitObject? end;

        public OsuHitObject? End
        {
            get => end;
            set
            {
                UnbindEvents();

                end = value;

                bindEvents();

                refreshLifetimes();
            }
        }

        private bool wasBound;

        private void bindEvents()
        {
            UnbindEvents();

            if (End == null)
                return;

            // Note: Positions are bound for instantaneous feedback from positional changes from the editor, before ApplyDefaults() is called on hitobjects.
            Start.DefaultsApplied += onDefaultsApplied;
            Start.PositionBindable.ValueChanged += onPositionChanged;

            End.DefaultsApplied += onDefaultsApplied;
            End.PositionBindable.ValueChanged += onPositionChanged;

            wasBound = true;
        }

        public void UnbindEvents()
        {
            if (!wasBound)
                return;

            Debug.Assert(End != null);

            Start.DefaultsApplied -= onDefaultsApplied;
            Start.PositionBindable.ValueChanged -= onPositionChanged;

            End.DefaultsApplied -= onDefaultsApplied;
            End.PositionBindable.ValueChanged -= onPositionChanged;

            wasBound = false;
        }

        private void onDefaultsApplied(HitObject obj) => refreshLifetimes();

        private void onPositionChanged(ValueChangedEvent<Vector2> obj) => refreshLifetimes();

        /// <summary>
        /// Rewind Trainer: whether to show nothing, as the object it starts from isn't there.
        /// </summary>
        private bool hidden;

        /// <summary>
        /// Rewind Trainer: the earliest time to show anything at.
        /// </summary>
        public double EarliestFadeIn { get; private set; } = double.NegativeInfinity;

        /// <summary>
        /// Rewind Trainer: call when a rewind goes back, as objects from before the place to play on from don't come back with it. Nothing should point from or to a circle that isn't there.
        /// </summary>
        /// <param name="start">Objects from here on are played again.</param>
        /// <param name="time">Where the music goes back to, and stands still for a moment.</param>
        public void PlayAgainFrom(double start, double time)
        {
            bool hide = Start.StartTime < start && Start.GetEndTime() <= start;

            // Usually shown a little before the circle they lead to, which is hard to see while everything moves. When it stands still, they'd lead to nothing.
            double appears = End == null ? double.NegativeInfinity : End.StartTime - End.TimePreempt;
            double earliest = End != null && !hide && appears > time && firstFadeIn(End) <= time ? appears : double.NegativeInfinity;

            if (hide == hidden && earliest == EarliestFadeIn)
                return;

            hidden = hide;
            EarliestFadeIn = earliest;
            refreshLifetimes();
        }

        private void refreshLifetimes()
        {
            if (hidden || End == null || End.NewCombo || Start is Spinner || End is Spinner)
            {
                LifetimeEnd = LifetimeStart;
                return;
            }

            LifetimeStart = Math.Max(firstFadeIn(End), EarliestFadeIn);
            LifetimeEnd = double.MaxValue; // This will be set by the connection.

            Invalidated?.Invoke();
        }

        private double firstFadeIn(OsuHitObject end)
        {
            Vector2 startPosition = Start.StackedEndPosition;
            Vector2 endPosition = end.StackedPosition;
            Vector2 distanceVector = endPosition - startPosition;

            // The lifetime start will match the fade-in time of the first follow point.
            float fraction = (int)(FollowPointConnection.SPACING * 1.5) / distanceVector.Length;
            FollowPointConnection.GetFadeTimes(Start, end, fraction, out double fadeInTime, out _);

            return fadeInTime;
        }
    }
}
