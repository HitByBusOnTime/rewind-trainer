// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.Events;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Framework.Timing;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Online.API;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Screens.Play;
using osuTK;
using osuTK.Graphics;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewinds the map a little (visibly, in reverse) after a result the mod doesn't accept,
    /// holds for a moment to get ready, then resumes with a burst effect. Shared by every ruleset.
    /// </summary>
    public abstract class ModRewind : Mod, IApplicableFailOverride
    {
        public override IconUsage? Icon => FontAwesome.Solid.History;
        public override ModType Type => ModType.DifficultyReduction;
        public override bool ValidForMultiplayer => false;
        public override bool ValidForMultiplayerAsFreeMod => false;

        public override Type[] IncompatibleMods => new[]
        {
            typeof(ModAutoplay), typeof(ModCinema), typeof(ModRelax),
            typeof(ModSuddenDeath), typeof(ModPerfect), typeof(ModAccuracyChallenge), typeof(ModRewind),
        };

        [SettingSource("Rewind distance", "How many seconds before the missed object to rewind to.")]
        public BindableDouble RewindSeconds { get; } = new BindableDouble(0.5)
        {
            MinValue = 0.5,
            MaxValue = 5,
            Precision = 0.5,
        };

        [SettingSource("Rewind animation length", "How many seconds the visible rewind takes.")]
        public BindableDouble AnimationSeconds { get; } = new BindableDouble(0.5)
        {
            MinValue = 0.25,
            MaxValue = 3,
            Precision = 0.25,
        };

        [SettingSource("Get-ready pause", "How many seconds to hold after the rewind so you can get ready.")]
        public BindableDouble HoldSeconds { get; } = new BindableDouble(0.75)
        {
            MinValue = 0,
            MaxValue = 3,
            Precision = 0.25,
        };

        /// <summary>
        /// Whether getting stuck at a spot slows it down until it's learnt (see <see cref="StuckSpots"/>).
        /// A mod which does this also shows the four settings below.
        /// </summary>
        protected virtual bool SlowsDownWhenStuck => false;

        public virtual BindableInt RewindsBeforeSlowing { get; } = new BindableInt(5)
        {
            MinValue = 2,
            MaxValue = 20,
        };

        public virtual BindableBool MeasureSlowSpeed { get; } = new BindableBool(true);

        public virtual BindableDouble SlowSpeed { get; } = new BindableDouble(0.75)
        {
            MinValue = StuckSpots.SLOWEST_SPEED,
            MaxValue = 0.95,
            Precision = 0.05,
        };

        public virtual BindableInt CleanPasses { get; } = new BindableInt(2)
        {
            MinValue = 1,
            MaxValue = 5,
        };

        /// <summary>
        /// Whether a map that's going well speeds up, to the speed at which the player would miss once in <see cref="NotesBetweenMisses"/> notes (see <see cref="MeasuredMapSpeed"/>).
        /// Only for mods with <see cref="SlowsDownWhenStuck"/>.
        /// </summary>
        public virtual BindableBool SpeedUpEasyParts { get; } = new BindableBool(true);

        public virtual BindableInt NotesBetweenMisses { get; } = new BindableInt(30)
        {
            MinValue = 10,
            MaxValue = 100,
            Precision = 5,
        };

        /// <summary>
        /// The speed of the music, which is lower while a spot is slowed down and higher while the map is easy. Its pitch stays the same.
        /// </summary>
        public BindableDouble Speed { get; } = new BindableDouble(1);

        /// <summary>
        /// For limits meant in real time, like how long a key may stay down: how much longer they are in the song's time when it plays faster.
        /// </summary>
        protected double RealTime => Math.Max(1, Speed.Value);

        /// <summary>
        /// Whether a result should trigger a rewind.
        /// </summary>
        public abstract bool ShouldRewind(JudgementResult result);

        /// <summary>
        /// Anything missed which the game counts as a miss. Not only combo breaks: dropping the end of a slider or a hold
        /// is a miss which may leave the combo alone. Bonuses and display-only results aren't things that can be missed.
        /// </summary>
        public static bool IsMiss(JudgementResult result)
            => !result.IsHit && !result.Judgement.MaxResult.IsBonus() && result.Judgement.MaxResult != HitResult.IgnoreHit;

        /// <summary>
        /// The same rule as the Perfect mod ("SS or quit"): exactly what would cost an SS.
        /// </summary>
        public static bool CostsSS(JudgementResult result)
            => (costsSS(result.Judgement.MinResult) || costsSS(result.Judgement.MaxResult) || costsSS(result.Type))
               && result.Type != result.Judgement.MaxResult;

        private static bool costsSS(HitResult result) => result.AffectsAccuracy() || result.AffectsCombo();

        // Misses are undone by the rewind, so the run never fails.
        public bool PerformFail() => false;

        /// <summary>
        /// How many times this play rewound. Saved with the score (see <see cref="SETTINGS_KEY"/>) and shown on the results and leaderboard.
        /// </summary>
        public int Rewinds { get; internal set; }

        /// <summary>
        /// The key the rewind count is saved under, among this mod's settings in the score. It isn't a setting, so loading the mod ignores it.
        /// </summary>
        public const string SETTINGS_KEY = "rewinds";

        /// <summary>
        /// The mods to save with a score, with the rewind count among the rewind mod's settings.
        /// </summary>
        public static APIMod[] WithRewindCounts(IEnumerable<Mod> mods)
            => mods.Select(m =>
            {
                var apiMod = new APIMod(m);

                if (m is ModRewind rewind)
                    apiMod.Settings[SETTINGS_KEY] = rewind.Rewinds;

                return apiMod;
            }).ToArray();

        /// <summary>
        /// How many times a saved play rewound, or null if it wasn't played with a rewind mod (or before rewinds were counted).
        /// </summary>
        public static int? RewindsIn(ScoreInfo score)
        {
            foreach (var mod in score.APIMods)
            {
                if (mod.Settings.TryGetValue(SETTINGS_KEY, out object? value))
                {
                    try
                    {
                        return Convert.ToInt32(value);
                    }
                    catch
                    {
                        return null;
                    }
                }
            }

            return null;
        }

        public bool RestartOnFail => false;

        /// <summary>
        /// The most warning the next object is promised after a rewind. Otherwise it gets the rewind distance.
        /// </summary>
        private const double max_warning = 1000;

        /// <summary>
        /// Lands this long after the previous object at the very least, when its own hit window isn't known.
        /// An object hit late has its result undone by landing before that hit, which brings it back with almost no time left.
        /// </summary>
        private const double late_hit_margin = 200;

        /// <summary>
        /// How much further back than the rewind distance to look when nothing usable has been found.
        /// </summary>
        private const double max_extra_search = 6000;

        /// <summary>
        /// How much further back to look for more warning when what's been found is already usable.
        /// A pause in the map a few seconds back shouldn't pull every rewind back to it.
        /// </summary>
        private const double near_extra_search = 1000;

        /// <summary>
        /// The least warning which counts as usable for a single-hit object. There's a pause to get ready in before play resumes.
        /// </summary>
        private const double usable_short_object_warning = 50;

        /// <summary>
        /// The least warning which counts as usable for a long object like a slider, spinner, hold note or drumroll.
        /// </summary>
        private const double usable_long_object_warning = 400;

        private static readonly HitResult[] hit_results_late_first = { HitResult.Meh, HitResult.Ok, HitResult.Good, HitResult.Great, HitResult.Perfect };

        /// <summary>
        /// Finds where to rewind to: <paramref name="rewindBy"/> before the missed object, moved further back
        /// if needed so that the next object isn't about to be hit, and never inside a long object.
        /// </summary>
        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="missedTime">The start time of the object that was missed, which may be a tick inside a long object.</param>
        /// <param name="rewindBy">The rewind distance.</param>
        /// <param name="earlierLandings">Where earlier rewinds in this play landed. A rewind never goes back past the latest one
        /// of these which is still before it: those were already fine places to restart, and going further back than one feels random.</param>
        public static double GetRewindTarget(IEnumerable<HitObject> objects, double missedTime, double rewindBy, IEnumerable<double>? earlierLandings = null)
        {
            double landing = findRewindTarget(objects, missedTime, rewindBy, out double ideal);

            double latestEarlierLanding = earlierLandings?.Where(l => l <= ideal).DefaultIfEmpty(double.NegativeInfinity).Max() ?? double.NegativeInfinity;

            return Math.Max(landing, latestEarlierLanding);
        }

        /// <summary>
        /// Where the object containing <paramref name="time"/> starts: a long object's start for anything inside it.
        /// </summary>
        public static double StartOfContaining(IEnumerable<HitObject> objects, double time)
            => objects.Where(o => o.StartTime <= time && o.GetEndTime() >= time)
                      .Select(o => o.StartTime)
                      .DefaultIfEmpty(time)
                      .Min();

        /// <summary>
        /// How late after its time an object can still be hit, or the general margin when that isn't known.
        /// </summary>
        internal static double LateHitMargin(HitObject hitObject)
        {
            if (hitObject.GetEndTime() > hitObject.StartTime || hitObject.HitWindows == null)
                return late_hit_margin;

            foreach (var result in hit_results_late_first)
            {
                if (hitObject.HitWindows.IsHitResultAllowed(result))
                    return hitObject.HitWindows.WindowFor(result) + 10;
            }

            return late_hit_margin;
        }

        private static double findRewindTarget(IEnumerable<HitObject> objects, double missedTime, double rewindBy, out double ideal)
        {
            var sorted = objects.OrderBy(o => o.StartTime).ToList();

            // Missing a tick means retrying the whole long object, so count from where it starts.
            double missedStart = StartOfContaining(sorted, missedTime);

            double target = ideal = missedStart - rewindBy;

            // The end of everything before each object, so overlapping objects are never landed inside.
            double[] previousEnd = new double[sorted.Count];
            double latestEnd = double.NegativeInfinity;

            for (int i = 0; i < sorted.Count; i++)
            {
                previousEnd[i] = latestEnd;
                latestEnd = Math.Max(latestEnd, sorted[i].GetEndTime());
            }

            double? best = null;
            double bestWarning = 0;
            bool bestIsUsable = false;

            // Latest first, looking at each gap between objects for the one closest to the target which fits.
            for (int i = sorted.Count - 1; i >= 0; i--)
            {
                double margin = i > 0 ? LateHitMargin(sorted[i - 1]) : late_hit_margin;

                double earliest = previousEnd[i] + margin;

                if (earliest > target)
                    continue;

                double objectStart = sorted[i].StartTime;

                if (best != null && objectStart < target - (bestIsUsable ? near_extra_search : max_extra_search))
                    break;

                double needed = Math.Min(rewindBy, max_warning);

                // In non-stop streams there's no room for the margin, so settle for the middle of the gap.
                double landing = earliest < objectStart
                    ? Math.Max(earliest, objectStart - needed)
                    : (previousEnd[i] + objectStart) / 2;

                landing = Math.Min(landing, target);

                double warning = objectStart - landing;

                if (warning >= needed)
                    return landing;

                if (warning > bestWarning)
                {
                    best = landing;
                    bestWarning = warning;
                    bestIsUsable = warning >= (sorted[i].GetEndTime() > objectStart ? usable_long_object_warning : usable_short_object_warning);
                }
            }

            return best ?? target;
        }
    }

    /// <summary>
    /// The rewind for one ruleset: its objects, and the gameplay keys to ignore while a rewind is happening.
    /// </summary>
    public abstract class ModRewind<TObject, TAction> : ModRewind, IApplicableToDrawableRuleset<TObject>
        where TObject : HitObject
        where TAction : struct
    {
        /// <summary>
        /// Whether a key is ignored during a rewind. By default every gameplay key is, so nothing gets hit while time stands still,
        /// apart from just before play resumes.
        /// </summary>
        protected virtual bool IgnoreDuringRewind(TAction action) => true;

        /// <summary>
        /// Whether a press should get through anyway, for example because the game is waiting for it after resuming.
        /// </summary>
        protected virtual bool LetPressThrough(DrawableRuleset<TObject> drawableRuleset) => false;

        /// <summary>
        /// Called when a rewind lands and again when play resumes, to tidy up anything the trip back in time left behind.
        /// </summary>
        protected virtual void OnRewindSettled(DrawableRuleset<TObject> drawableRuleset)
        {
        }

        /// <summary>
        /// Whether pressing a key with nothing to hit counts as a miss. Needs <see cref="LaneOf(TAction, DrawableRuleset{TObject})"/>.
        /// </summary>
        protected virtual bool CountStrayPresses => false;

        /// <summary>
        /// Whether holding a key down with no long note to hold counts as a miss. Needs both <c>LaneOf</c> overloads.
        /// </summary>
        protected virtual bool CountHeldKeys => false;

        /// <summary>
        /// How long, in milliseconds, a key may stay down after the press for a normal note when <see cref="CountHeldKeys"/> is on.
        /// </summary>
        protected virtual double NormalNoteHoldLimit => 300;

        /// <summary>
        /// The lane a key plays, so a press can be matched with what it hit. Null for keys that don't hit anything.
        /// </summary>
        protected virtual int? LaneOf(TAction action, DrawableRuleset<TObject> drawableRuleset) => null;

        /// <summary>
        /// The lane an object is in.
        /// </summary>
        protected virtual int? LaneOf(HitObject hitObject) => null;

        /// <summary>
        /// The ruleset this mod was applied to, for rules that need to look at the whole map.
        /// </summary>
        protected DrawableRuleset<TObject>? AppliedRuleset { get; private set; }

        public void ApplyToDrawableRuleset(DrawableRuleset<TObject> drawableRuleset)
        {
            AppliedRuleset = drawableRuleset;

            var stuckSpots = SlowsDownWhenStuck
                ? new StuckSpots(drawableRuleset.Objects.ToList(), drawableRuleset.Beatmap.Breaks.ToList(), RewindSeconds.Value * 1000, RewindsBeforeSlowing.Value, SlowSpeed.Value, CleanPasses.Value,
                    MeasureSlowSpeed.Value)
                : null;

            var overlay = new RewindOverlay<TObject, TAction>(drawableRuleset, ShouldRewind,
                a => IgnoreDuringRewind(a), () => LetPressThrough(drawableRuleset), () => OnRewindSettled(drawableRuleset),
                RewindSeconds.Value * 1000, AnimationSeconds.Value * 1000, HoldSeconds.Value * 1000,
                a => LaneOf(a, drawableRuleset), LaneOf, CountStrayPresses, CountHeldKeys, NormalNoteHoldLimit, () => Rewinds++,
                stuckSpots, Speed, SlowsDownWhenStuck && SpeedUpEasyParts.Value ? NotesBetweenMisses.Value : null);

            drawableRuleset.Overlays.Add(overlay);
            drawableRuleset.NewResult += overlay.OnNewResult;
            drawableRuleset.RevertResult += overlay.OnRevertResult;
        }
    }

    internal partial class RewindOverlay<TObject, TAction> : CompositeDrawable, IKeyBindingHandler<TAction>
        where TObject : HitObject
        where TAction : struct
    {
        private const double max_seek_lead = 200;

        private enum Phase
        {
            Idle,
            Rewinding,
            Holding,
        }

        private readonly DrawableRuleset<TObject> drawableRuleset;
        private readonly Func<JudgementResult, bool> shouldRewind;
        private readonly Func<TAction, bool> ignoreDuringRewind;
        private readonly Func<bool> letPressThrough;
        private readonly Action settled;
        private readonly double rewindBy;
        private readonly double animationLength;
        private readonly double holdLength;
        private readonly Func<TAction, int?> laneOfAction;
        private readonly Func<HitObject, int?> laneOfObject;
        private readonly bool countStrayPresses;
        private readonly bool countHeldKeys;

        /// <summary>
        /// How long a key may stay down after the press for a normal note.
        /// </summary>
        private readonly double normalNoteHoldLimit;

        /// <summary>
        /// How far from a long note's start a press can be and still be the one that starts it.
        /// </summary>
        private const double long_note_press_window = 250;

        /// <summary>
        /// How late a long note may be let go of. The game itself only misses its end at about twice this, and gives a lower judgement before that.
        /// </summary>
        private const double long_note_release_allowance = 100;

        /// <summary>
        /// Keys held down since a press during play, by lane: when the press was, and when the key has to be let go of by.
        /// </summary>
        private readonly Dictionary<int, (double pressed, double letGoBy)> heldKeys = new Dictionary<int, (double pressed, double letGoBy)>();

        /// <summary>
        /// How long before play resumes a press already counts. People time the note sitting on the line by the closing ring,
        /// and a press a moment too early used to be swallowed, which missed that note. It's judged at the time the rewind landed on.
        /// </summary>
        private const double early_press_window = 150;

        private bool nudged;

        /// <summary>
        /// A press waiting to see whether it hit anything, checked once the input it came with has been handled.
        /// </summary>
        private (int lane, double time, long frame)? pendingPress;

        private long frame;

        [Resolved]
        private GameplayClockContainer gameplayClock { get; set; } = null!;

        private Phase phase = Phase.Idle;
        private readonly Action rewound;
        private readonly List<double> landings = new List<double>();
        private double fromTime;
        private double toTime;
        private double elapsed;

        [Resolved]
        private Storage? storage { get; set; }

        private PracticeLog? practiceLog;

        private readonly StuckSpots? stuckSpots;
        private readonly BindableDouble speed;

        /// <summary>
        /// How many notes between misses to speed the map up to, or null to never speed it up.
        /// </summary>
        private readonly int? notesBetweenMisses;

        private MeasuredMapSpeed? mapSpeed;
        private bool atTopSpeed;
        private readonly HashSet<HitObject> topLevelObjects;

        private double currentSpeed => stuckSpots?.Repeating == true ? stuckSpots.Speed : mapSpeed?.Speed ?? 1;

        /// <summary>
        /// For limits meant in real time.
        /// </summary>
        private double realTime => Math.Max(1, speed.Value);

        private static readonly Color4 rewind_colour = Color4Extensions.FromHex("3d7cff");
        private static readonly Color4 clean_pass_colour = Color4Extensions.FromHex("3dff8a");

        private Box tint = null!;
        private Box flash = null!;
        private CircularContainer ring = null!;
        private OsuSpriteText speedText = null!;
        private OsuSpriteText mapSpeedText = null!;

        public RewindOverlay(DrawableRuleset<TObject> drawableRuleset, Func<JudgementResult, bool> shouldRewind, Func<TAction, bool> ignoreDuringRewind,
                             Func<bool> letPressThrough, Action settled, double rewindBy, double animationLength, double holdLength,
                             Func<TAction, int?> laneOfAction, Func<HitObject, int?> laneOfObject, bool countStrayPresses, bool countHeldKeys,
                             double normalNoteHoldLimit, Action rewound, StuckSpots? stuckSpots, BindableDouble speed, int? notesBetweenMisses)
        {
            this.notesBetweenMisses = notesBetweenMisses;
            topLevelObjects = drawableRuleset.Objects.ToHashSet<HitObject>();
            this.rewound = rewound;
            this.stuckSpots = stuckSpots;
            this.speed = speed;
            this.drawableRuleset = drawableRuleset;
            this.shouldRewind = shouldRewind;
            this.ignoreDuringRewind = ignoreDuringRewind;
            this.letPressThrough = letPressThrough;
            this.settled = settled;
            this.rewindBy = rewindBy;
            this.animationLength = animationLength;
            this.holdLength = holdLength;
            this.laneOfAction = laneOfAction;
            this.laneOfObject = laneOfObject;
            this.countStrayPresses = countStrayPresses;
            this.countHeldKeys = countHeldKeys;
            this.normalNoteHoldLimit = normalNoteHoldLimit;

            RelativeSizeAxes = Axes.Both;

            // Overlays live on the frame-stable gameplay clock, which runs backwards during the rewind.
            // Give the effects their own real-time clock so they always animate forwards.
            Clock = new FramedClock(new StopwatchClock(true));
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            InternalChildren = new Drawable[]
            {
                tint = new Box
                {
                    RelativeSizeAxes = Axes.Both,
                    Colour = rewind_colour,
                    Alpha = 0,
                },
                ring = new CircularContainer
                {
                    Anchor = Anchor.Centre,
                    Origin = Anchor.Centre,
                    Size = new Vector2(200),
                    Masking = true,
                    BorderThickness = 10,
                    BorderColour = Color4.White,
                    Alpha = 0,
                    Child = new Box
                    {
                        RelativeSizeAxes = Axes.Both,
                        Alpha = 0,
                        AlwaysPresent = true,
                    },
                },
                speedText = new OsuSpriteText
                {
                    Anchor = Anchor.Centre,
                    Origin = Anchor.Centre,
                    Font = OsuFont.Default.With(size: 34, weight: FontWeight.Bold),
                    Alpha = 0,
                },
                mapSpeedText = new OsuSpriteText
                {
                    Anchor = Anchor.TopCentre,
                    Origin = Anchor.TopCentre,
                    Y = 50,
                    Font = OsuFont.Default.With(size: 24, weight: FontWeight.Bold),
                    Alpha = 0,
                },
                flash = new Box
                {
                    RelativeSizeAxes = Axes.Both,
                    Colour = Color4.White,
                    Alpha = 0,
                },
            };

            if (notesBetweenMisses == null || storage == null || drawableRuleset.HasReplayLoaded.Value)
                return;

            var earlier = PracticeHistory.LastMapSpeed(storage, drawableRuleset.Beatmap.BeatmapInfo.MD5Hash, drawableRuleset.Ruleset.ShortName, drawableRuleset.Mods);
            mapSpeed = new MeasuredMapSpeed(drawableRuleset.Objects, notesBetweenMisses.Value, earlier.estimate, earlier.keptUp);
        }

        /// <summary>
        /// Changes the speed if it should be another one now.
        /// </summary>
        private void updateSpeed()
        {
            bool isAtTop = mapSpeed?.AtTopSpeed == true;

            if (stuckSpots == null || (speed.Value == currentSpeed && atTopSpeed == isAtTop))
                return;

            bool changed = speed.Value != currentSpeed;
            speed.Value = currentSpeed;
            atTopSpeed = isAtTop;

            if (stuckSpots.Repeating || mapSpeed == null)
            {
                mapSpeedText.FadeOut(100);
                return;
            }

            if (changed)
                practiceLog?.SpeedChanged(drawableRuleset.FrameStableClock.CurrentTime, speed.Value);

            mapSpeedText.Text = $"{Math.Round(speed.Value * 100)}%" + (isAtTop ? " (your top speed)" : string.Empty);
            mapSpeedText.FadeTo(speed.Value > 1 ? 0.5f : 0, 100);
        }

        public void OnNewResult(JudgementResult result)
        {
            bool firstTry = false;

            if (!drawableRuleset.HasReplayLoaded.Value && storage != null)
            {
                if (practiceLog == null)
                {
                    practiceLog = new PracticeLog(storage, drawableRuleset.Beatmap, drawableRuleset.Ruleset, drawableRuleset.Mods, mapSpeed != null);

                    // The map may have started faster than normal.
                    if (speed.Value > 1)
                        practiceLog.SpeedChanged(drawableRuleset.Objects.Min(o => o.StartTime), speed.Value);
                }

                firstTry = practiceLog.Tried(result, speed.Value);
            }

            // Anything judged in the lane of a press means the press was for something.
            if (pendingPress is { } press && laneOfObject(result.HitObject) == press.lane)
                pendingPress = null;

            if (phase != Phase.Idle || drawableRuleset.HasReplayLoaded.Value)
                return;

            if (!shouldRewind(result))
            {
                if (stuckSpots?.Repeating != true && topLevelObjects.Contains(result.HitObject))
                    mapSpeed?.Hit(result.HitObject.StartTime);

                return;
            }

            rewindFor(result.HitObject.StartTime, $"{result.Type} on {describe(result.HitObject)}, judged at {result.TimeAbsolute:N0} ({result.TimeOffset:+0;-0;0} ms)", firstTry);
        }

        private string describe(HitObject hitObject)
            => $"{hitObject.GetType().Name} at {hitObject.StartTime:N0}" + (laneOfObject(hitObject) is int lane ? $" in column {lane + 1}" : string.Empty);

        /// <param name="missedTime">The time of what was missed.</param>
        /// <param name="reason">Why, written to the game's log so a rewind in play can be explained afterwards.</param>
        /// <param name="firstTry">Whether this was the first try at it in this play.</param>
        private void rewindFor(double missedTime, string reason, bool firstTry)
        {
            fromTime = gameplayClock.CurrentTime;
            missedTime = Math.Min(missedTime, fromTime);

            bool wasRepeating = stuckSpots?.Repeating == true;

            // Someone who keeps up 140% gets a spot they're stuck at slower than that and back up to it, as others do with 100%.
            double? target = stuckSpots?.Missed(missedTime, speed.Value, mapSpeed?.KeptUp ?? mapSpeed?.Speed ?? 1);

            if (!wasRepeating)
                mapSpeed?.Missed(missedTime);

            if (target == null)
            {
                // As much time to get ready in as at normal speed.
                target = ModRewind.GetRewindTarget(drawableRuleset.Objects, missedTime, rewindBy * Math.Max(1, currentSpeed), landings);
                target = stuckSpots?.FromStartOfLearnt(target.Value) ?? target;
            }

            toTime = Math.Max(target.Value, gameplayClock.StartTime);

            if (toTime >= fromTime)
                return;

            landings.Add(toTime);
            stuckSpots?.Landed(toTime);
            Logger.Log($"[rewind] {fromTime:N0} -> {toTime:N0}: {reason}" + (stuckSpots?.Repeating == true ? $", next pass at {stuckSpots.Description}" : speed.Value > 1 ? $", {speed.Value:P0} -> {currentSpeed:P0}" : string.Empty));
            rewound();
            practiceLog?.Rewound(fromTime, missedTime, toTime, speed.Value, firstTry, stuckSpots?.HalfCleanSpeed);

            if (stuckSpots?.Repeating == true && !wasRepeating)
                practiceLog?.Stuck(stuckSpots.Spot.start, stuckSpots.Spot.end, stuckSpots.Speed, stuckSpots.HalfCleanSpeed, stuckSpots.FullSpeed);

            hideDone(toTime);
            tint.Colour = rewind_colour;
            beginRewind();
        }

        /// <summary>
        /// Goes back for another pass at a spot being repeated, once it's been played to its end without a miss. Not counted as a rewind.
        /// </summary>
        private void repeatStuckSpot()
        {
            if (stuckSpots?.Repeating != true || gameplayClock.IsPaused.Value || drawableRuleset.HasReplayLoaded.Value)
                return;

            fromTime = gameplayClock.CurrentTime;
            double? target = stuckSpots.Played(drawableRuleset.FrameStableClock.CurrentTime);

            if (target == null)
            {
                if (!stuckSpots.Repeating)
                {
                    mapSpeed?.Learnt(stuckSpots.FullSpeed);
                    Logger.Log($"[slow] {fromTime:N0}: learnt, playing on");
                    practiceLog?.Passed(fromTime, null, speed.Value, null, null);
                }

                return;
            }

            toTime = Math.Max(target.Value, gameplayClock.StartTime);
            Logger.Log($"[slow] {fromTime:N0} -> {toTime:N0}: clean, next pass at {stuckSpots.Description}");
            practiceLog?.Passed(fromTime, toTime, speed.Value, stuckSpots.Speed, stuckSpots.HalfCleanSpeed);
            pendingPress = null;
            hideDone(toTime);
            tint.Colour = clean_pass_colour;
            beginRewind();
        }

        /// <summary>
        /// Whether a press at this time could be a stray one: during the map, not before its first object, after its last or in a break.
        /// </summary>
        private bool duringPlay(double time)
        {
            if (!drawableRuleset.Objects.Any())
                return false;

            double first = drawableRuleset.Objects.Min(o => o.StartTime);
            double last = drawableRuleset.Objects.Max(o => o.GetEndTime());

            return time >= first - 500 && time <= last + 500
                   && !drawableRuleset.Beatmap.Breaks.Any(b => time >= b.StartTime && time <= b.EndTime);
        }

        /// <summary>
        /// Objects already done before where a rewind lands would show again on the way back and while it holds there,
        /// frozen as they were hit or missed, some with their approach circles, though they can't be pressed.
        /// They end where it lands instead. One that a later rewind goes back before gets its whole lifetime again,
        /// because coming back sets it afresh.
        /// </summary>
        private void hideDone(double landing)
        {
            foreach (var entry in drawableRuleset.Playfield.TopLevelEntries)
            {
                if (entry.AllJudged && entry.Result!.TimeAbsolute <= landing && entry.LifetimeEnd > landing)
                    entry.LifetimeEnd = landing;
            }
        }

        /// <summary>
        /// What was done after the landing has to be done again: a spinner kept its spins, so it showed and scored the same count
        /// however much it was spun after the rewind. Again on resuming, in case anything was spun while it held.
        /// </summary>
        private void forgetLaterInput()
        {
            foreach (var entry in drawableRuleset.Playfield.TopLevelEntries)
                entry.Result?.RewindTo(toTime);
        }

        /// <summary>
        /// An undone result's mark would otherwise wait to play when time reaches it again, even if the object is hit this time.
        /// </summary>
        public void OnRevertResult(JudgementResult result)
        {
            foreach (var mark in drawableRuleset.Playfield.ChildrenOfType<DrawableJudgement>().Where(j => j.Result == result))
                mark.LifetimeEnd = mark.LifetimeStart;
        }

        private void beginRewind()
        {
            phase = Phase.Rewinding;
            elapsed = 0;
            heldKeys.Clear();

            gameplayClock.HoldClock();

            tint.ClearTransforms();
            tint.FadeTo(0.18f, 150);

            ring.ClearTransforms();
            ring.FadeOut();
        }

        private void beginHold()
        {
            phase = Phase.Holding;
            elapsed = 0;
            nudged = false;

            forgetLaterInput();
            settled();

            // Anything that changes the speed a lot happens here, with the music stopped. During play it only goes up, a hair at a time.
            if (stuckSpots != null)
            {
                updateSpeed();
                speedText.Text = stuckSpots.Repeating ? stuckSpots.Description : $"{Math.Round(speed.Value * 100)}%";
                speedText.FadeTo(stuckSpots.Repeating || speed.Value > 1 ? 0.8f : 0, 100);
            }

            tint.FadeTo(0.08f, 200);

            // A ring that closes in for the whole hold, like a countdown.
            ring.ClearTransforms();
            ring.ResizeTo(520).FadeTo(0.6f).ResizeTo(110, Math.Max(holdLength, 1), Easing.InQuad);
        }

        private void release()
        {
            phase = Phase.Idle;

            forgetLaterInput();
            settled();
            gameplayClock.ReleaseClock();

            tint.FadeOut(250);
            speedText.FadeOut(250);
            flash.ClearTransforms();
            flash.FadeTo(0.45f).FadeOut(400, Easing.OutQuint);

            ring.ClearTransforms();
            ring.ResizeTo(110).FadeTo(1).ResizeTo(900, 500, Easing.OutQuint).FadeOut(500, Easing.OutQuint);
        }

        // Gameplay keys are ignored during a rewind, so nothing gets hit while time stands still.
        // They used to be switched off entirely instead. In osu!, clicking the orange circle to resume tells the game to ignore
        // that same click when it arrives in gameplay; with keys switched off it never arrived, so the game ignored
        // the next real hit instead. Presses while paused, and ones the ruleset says the game is waiting for, go through.
        public bool OnPressed(KeyBindingPressEvent<TAction> e)
        {
            if ((countStrayPresses || countHeldKeys) && phase == Phase.Idle && !gameplayClock.IsPaused.Value && !drawableRuleset.HasReplayLoaded.Value
                && laneOfAction(e.Action) is int lane)
            {
                double time = drawableRuleset.FrameStableClock.CurrentTime;

                if (duringPlay(time))
                {
                    if (countStrayPresses)
                        pendingPress = (lane, time, frame);

                    if (countHeldKeys)
                        heldKeys[lane] = (time, letGoBy(lane, time));
                }
            }

            if (phase == Phase.Idle || gameplayClock.IsPaused.Value || !ignoreDuringRewind(e.Action))
                return false;

            if (phase == Phase.Holding && elapsed >= holdLength - early_press_window)
                return false;

            return !letPressThrough();
        }

        public void OnReleased(KeyBindingReleaseEvent<TAction> e)
        {
            if (laneOfAction(e.Action) is int lane)
                heldKeys.Remove(lane);
        }

        /// <summary>
        /// When a key pressed at this time has to be let go of by: just after the end of a long note in its lane that the press could start,
        /// otherwise a little after the press.
        /// </summary>
        private double letGoBy(int lane, double pressTime)
        {
            double? longNoteEnd = null;

            foreach (var hitObject in drawableRuleset.Objects)
            {
                if (hitObject.GetEndTime() > hitObject.StartTime && laneOfObject(hitObject) == lane
                                                                 && Math.Abs(hitObject.StartTime - pressTime) <= long_note_press_window)
                    longNoteEnd = Math.Max(longNoteEnd ?? double.NegativeInfinity, hitObject.GetEndTime());
            }

            return longNoteEnd + long_note_release_allowance * realTime ?? pressTime + normalNoteHoldLimit * realTime;
        }

        protected override void Update()
        {
            base.Update();

            // Input is handled before this updates, so by now anything a press hit has been judged.
            frame++;

            // Capped, so time spent in the pause menu isn't counted as practice.
            if (!gameplayClock.IsPaused.Value)
                practiceLog?.AddTime(Math.Min(Time.Elapsed, 100));

            if (pendingPress is { } press && press.frame < frame)
            {
                pendingPress = null;

                if (phase == Phase.Idle)
                    rewindFor(press.time, $"stray press in column {press.lane + 1} at {press.time:N0}", practiceLog?.IsNew(press.time) == true);
            }

            // A pause may end with a key let go of where gameplay doesn't see it, so start afresh after one.
            if (gameplayClock.IsPaused.Value)
                heldKeys.Clear();

            if (countHeldKeys && phase == Phase.Idle && heldKeys.Count > 0)
            {
                double now = drawableRuleset.FrameStableClock.CurrentTime;

                foreach (var (lane, held) in heldKeys)
                {
                    if (now > held.letGoBy && duringPlay(now))
                    {
                        heldKeys.Clear();
                        rewindFor(held.pressed, $"key in column {lane + 1} pressed at {held.pressed:N0} still down past {held.letGoBy:N0}", practiceLog?.IsNew(held.pressed) == true);
                        break;
                    }
                }
            }

            if (phase == Phase.Idle)
                repeatStuckSpot();

            if (phase == Phase.Idle)
            {
                if (!gameplayClock.IsPaused.Value)
                    updateSpeed();

                // Leaving the results comes much later, or never if the game is closed there.
                if (practiceLog?.AllTried == true && stuckSpots?.Repeating != true && drawableRuleset.Playfield.TopLevelEntries.All(e => e.AllJudged))
                    practiceLog.End(true, mapSpeed?.Estimate, mapSpeed?.KeptUp);

                return;
            }

            // The player may pause and resume mid-rewind, which restarts the music; keep it frozen.
            if (gameplayClock.IsRunning)
                gameplayClock.HoldClock();

            // Cap the step so time spent in the pause menu doesn't jump the animation.
            elapsed += Math.Min(Time.Elapsed, 50);

            switch (phase)
            {
                case Phase.Rewinding:
                    double progress = Math.Clamp(elapsed / animationLength, 0, 1);
                    double eased = 1 - Math.Pow(1 - progress, 2);
                    double target = fromTime + (toTime - fromTime) * eased;

                    // Release builds ignore the clock if it gets more than 500 ms from where gameplay is,
                    // which would freeze a long rewind. Never get ahead of gameplay by more than this.
                    double frameStableTime = drawableRuleset.FrameStableClock.CurrentTime;
                    target = Math.Max(target, frameStableTime - max_seek_lead);

                    if (Math.Abs(target - gameplayClock.CurrentTime) > 0.5)
                        gameplayClock.Seek(target);

                    bool arrived = Math.Abs(frameStableTime - toTime) < 20;

                    if ((progress >= 1 && arrived) || elapsed > animationLength + 5000)
                        beginHold();
                    break;

                case Phase.Holding:
                    // Time stopped while it was going backwards, so the game still thinks it's rewinding, and judges nothing until it moves forwards.
                    // Step forwards a hair once gameplay has caught up, so a press just before play resumes can hit.
                    if (!nudged && drawableRuleset.FrameStableClock.IsRewinding
                                && Math.Abs(drawableRuleset.FrameStableClock.CurrentTime - gameplayClock.CurrentTime) < 1)
                    {
                        nudged = true;
                        gameplayClock.Seek(gameplayClock.CurrentTime + 1);
                    }

                    if (elapsed >= holdLength)
                        release();
                    break;
            }
        }

        protected override void Dispose(bool isDisposing)
        {
            // Leaving in the middle of a rewind isn't finishing the map, even if its last object has been tried.
            practiceLog?.End(phase == Phase.Idle && practiceLog.AllTried, mapSpeed?.Estimate, mapSpeed?.KeptUp);
            base.Dispose(isDisposing);
        }
    }
}
