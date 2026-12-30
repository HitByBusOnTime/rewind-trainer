// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Audio;
using osu.Framework.Graphics.Containers;
using osu.Framework.Timing;
using osu.Game.Beatmaps;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.UI;
using osu.Game.Rulesets.UI.Scrolling;
using osu.Game.Rulesets.UI.Scrolling.Algorithms;
using osu.Game.Scoring;
using osu.Game.Screens.Play;

namespace osu.Game.Rulesets.AllModes
{
    /// <summary>
    /// Plays a map that switches between game modes. Each mode has its own playfield, keys and mods, and plays only its own parts:
    /// only the one whose part it is can be seen and pressed, so a press meant for one never counts in another.
    /// </summary>
    public partial class DrawableAllModesRuleset : DrawableRuleset
    {
        public override event Action<JudgementResult>? NewResult;
        public override event Action<JudgementResult>? RevertResult;

        /// <summary>
        /// Each mode, with only its parts.
        /// </summary>
        public readonly IReadOnlyList<DrawableRuleset> Modes;

        /// <summary>
        /// Which of <see cref="Modes"/> plays now.
        /// </summary>
        public readonly BindableInt Playing = new BindableInt();

        private readonly IReadOnlyList<(double from, int mode)> turns;

        /// <summary>
        /// What's asked for in each of <see cref="turns"/>, as some have to be done perfectly (<see cref="PracticePart.Foundation"/>): "mania SS part for all the mods for exemple 6 K SS" (2026-12-24).
        /// </summary>
        private readonly FoundationSign.Kind[] asks;

        /// <summary>
        /// A map of one mode, played through whole in each mode in turn (see <see cref="AllModesRuleset.SplitIntoModes"/>), not parts of maps in their modes.
        /// </summary>
        private readonly bool laps;

        private readonly int[] judged;
        private readonly int[] expected;
        private readonly OsuSpriteText modeName;
        private readonly ModeContainer[] containers;
        private readonly AudioContainer audio;
        private readonly AllModesPlayfield playfield;
        private readonly PlayfieldAdjustmentContainer adjustment;
        private readonly Container overlays;
        private readonly Container frameStableComponents;

        public DrawableAllModesRuleset(Ruleset ruleset, IBeatmap beatmap, IReadOnlyList<Mod>? mods)
            : base(ruleset)
        {
            Mods = mods ?? Array.Empty<Mod>();
            RelativeSizeAxes = Axes.Both;

            var modes = new List<DrawableRuleset>();
            var modsOfModes = new List<Mod[]>();
            var parts = new List<(double start, double end, double musicEnd, int mode)>();
            var foundations = new Dictionary<double, FoundationSign.Kind>();

            foreach (var (modeRuleset, playable, modeMods) in AllModesRuleset.PlayableModes(beatmap, Mods))
            {
                int index = modes.Count;
                parts.AddRange(playable.PracticeParts.Select(p => (p.At, EndOf(p, playable), PracticeMapBuilder.EndOfMusic(playable, p), index)));

                if (modeMods.OfType<ModRewind>().Any(m => m.NeedsFoundations))
                {
                    bool hides = HiddenParts.ModFor(modeRuleset, playable, modeMods) != null;

                    foreach (var part in playable.PracticeParts)
                        foundations[part.At] = FoundationSign.KindOf(part, hides);
                }

                modes.Add(modeRuleset.CreateDrawableRulesetWith(playable, modeMods));
                playableMaps.Add(playable);
                modsOfModes.Add(modeMods);
            }

            Modes = modes;
            keys = AllModesRuleset.KeysOf(beatmap);
            names = NamesOf(beatmap);
            laps = beatmap.ModeBeatmaps.Count > 1 && beatmap.ModeBeatmaps.All(m => m.PlaysIn != null);

            // Where an SS is needed is said as another mode is, and so is where it no longer is.
            int kinds = Enum.GetValues<FoundationSign.Kind>().Length;
            var signs = laps ? new[] { (from: double.NegativeInfinity, mode: 0) } : Turns(parts.Select(p => (p.start, p.musicEnd, p.mode * kinds + (int)foundations.GetValueOrDefault(p.start))));
            turns = signs.Select(s => (s.from, s.mode / kinds)).ToArray();
            asks = signs.Select(s => (FoundationSign.Kind)(s.mode % kinds)).ToArray();
            doneBefore = turns.Select(t => parts.Where(p => p.end <= t.from).Select(p => p.end).DefaultIfEmpty(t.from).Max()).ToArray();
            judged = new int[modes.Count];
            expected = playableMaps.Select(m => m.HitObjects.Sum(resultsOf)).ToArray();

            // The first part's mode from the start, not first another one for a frame.
            Playing.Value = ModeAt(turns, double.NegativeInfinity);

            for (int i = 0; i < modes.Count; i++)
            {
                foreach (var rewind in modsOfModes[i].OfType<ModRewind>())
                {
                    rewind.EarliestStart = time => TurnStart(turns, time);

                    if (laps)
                        continue;

                    rewind.MayLeaveSpots = true;
                    rewind.InTurn = comingBack;
                    rewind.NameInTurn = names[i];
                }
            }

            containers = modes.Select(m => new ModeContainer { Child = m }).ToArray();

            InternalChild = audio = new AudioContainer
            {
                RelativeSizeAxes = Axes.Both,
                Children = new Drawable[]
                {
                    adjustment = new PlayfieldAdjustmentContainer { Child = playfield = new AllModesPlayfield() },
                    modesLayer = new Container { RelativeSizeAxes = Axes.Both },
                    frameStableComponents = new Container { RelativeSizeAxes = Axes.Both },
                    overlays = new Container { RelativeSizeAxes = Axes.Both },
                }
            };

            // Each mode's time stands still until its lap.
            for (int i = 1; i < containers.Length && laps; i++)
                containers[i].GameTime.Freeze();

            audio.Add(modeName = new OsuSpriteText
            {
                Anchor = Anchor.Centre,
                Origin = Anchor.Centre,
                Font = OsuFont.Default.With(size: 64, weight: FontWeight.Bold),
                Alpha = 0,
            });

            for (int i = 0; i < modes.Count; i++)
            {
                int index = i;
                var mode = modes[i];

                mode.NewResult += r =>
                {
                    judged[index]++;
                    NewResult?.Invoke(r);
                };
                mode.RevertResult += r =>
                {
                    judged[index]--;
                    RevertResult?.Invoke(r);
                };
                mode.IsPaused.BindTo(IsPaused);
                mode.HasReplayLoaded.BindTo(HasReplayLoaded);
            }
        }

        private readonly Container modesLayer;
        private readonly List<IBeatmap> playableMaps = new List<IBeatmap>();

        /// <summary>
        /// Which of the map's modes each of <see cref="Modes"/> is (<see cref="AllModesRuleset.KeysOf"/>).
        /// </summary>
        private readonly IReadOnlyList<string> keys;

        /// <summary>
        /// What's shown when each of <see cref="Modes"/> takes over.
        /// </summary>
        private readonly IReadOnlyList<string> names;

        /// <summary>
        /// What's shown when each of a map's modes takes over: the mode's name, with the keys for mania ("osu!mania 7K"), and only the keys ("7K") in a map of
        /// one mode's key layouts. Mania says its keys also where it has only one layout (2026-12-19: "in the practice map from all modes gamemode dose make it show K on
        /// mania maps as well").
        /// </summary>
        public static IReadOnlyList<string> NamesOf(IBeatmap beatmap)
        {
            var keys = AllModesRuleset.KeysOf(beatmap);
            var modes = beatmap.ModeBeatmaps.Select(AllModesRuleset.ModeOf).ToList();
            bool oneMode = modes.Select(m => m.ShortName).Distinct().Count() == 1;

            return beatmap.ModeBeatmaps.Select((map, i) => keys[i] == modes[i].ShortName && modes[i].ShortName != "mania" ? modes[i].CreateInstance().Description
                : oneMode ? AllModesRuleset.LayoutOf(map)
                : $"{modes[i].CreateInstance().Description} {AllModesRuleset.LayoutOf(map)}").ToList();
        }

        [BackgroundDependencyLoader]
        private void load(IBindable<WorkingBeatmap> working)
        {
            // The score and health processors and the break tracker go by the song's time, as they do in a mode's own frame-stable part.
            // Without this they ran on the game's clock: health drained by real time, through pauses and rewinds, and never came back.
            frameStableComponents.Clock = gameplayClock;
            frameStableComponents.ProcessCustomClock = false;

            // Each mode in the player's skin as that mode shows it.
            modesLayer.Children = containers.Select((c, i) => new ModeSkinProvidingContainer(Modes[i].Ruleset, playableMaps[i], working.Value?.Skin) { Child = c }).ToArray();

            Playing.BindValueChanged(p =>
            {
                for (int i = 0; i < containers.Length; i++)
                    containers[i].IsPlaying = i == p.NewValue;

                foreach (var mod in Mods.OfType<IHasModeMods>())
                    mod.Playing(keys.ElementAtOrDefault(p.NewValue) ?? string.Empty);

                scrollingInfo.Follow((Modes.ElementAtOrDefault(p.NewValue) as IDrawableScrollingRuleset)?.ScrollingInfo);
            }, true);
        }

        // The song's time: this drawable's own clock is the game's, which runs on during pauses and loading.
        [Resolved]
        private IGameplayClock gameplayClock { get; set; } = null!;

        [Resolved(CanBeNull = true)]
        private GameplayClockContainer? clockContainer { get; set; }

        protected override void Update()
        {
            base.Update();

            if (laps)
                updateLaps();
            else
                updateTurns();
        }

        /// <summary>
        /// Once the map is over, whose hard spots it goes back to.
        /// </summary>
        private readonly ComingBackInTurn comingBack = new ComingBackInTurn();

        private int furthestTurn;
        private bool startSaid;

        /// <summary>
        /// For each turn, where the part before it is over.
        /// </summary>
        private readonly double[] doneBefore;

        // The Practice map's parts take turns in their modes. Going on into a part of another mode, the song stops for a measure with the mode's name shown, as between laps:
        // only the first time it gets there, not when a rewind went back over it.
        private void updateTurns()
        {
            double now = gameplayClock.CurrentTime;

            if (comingBack.MapIsOver && !HasReplayLoaded.Value)
            {
                // One that a skip left behind does nothing at all, so it would never go back to its spots, nor say that it has none, and the results would wait for it.
                if (!comingBack.IsBusy)
                {
                    foreach (var m in Modes)
                        catchUp(m, now);
                }

                // The mode that goes back to a spot is there until another one does.
                if (comingBack.Spots > 0)
                {
                    if (comingBack.Up is string up)
                        Playing.Value = names.ToList().IndexOf(up);

                    return;
                }
            }

            int turn = turns.Count(t => t.from <= now) - 1;

            // Once it took over, the new keys stay where nothing of the part before is left. Stopping the song to say their name puts its time back where the music is,
            // a little before what was shown, so the last layout came back for the whole measure (2026-12-19: "its still spases when it changes K, i can see bouth 4K and 7K").
            if (turn == furthestTurn - 1 && now >= doneBefore[furthestTurn])
                turn = furthestTurn;

            // Nothing of the next part shows while the one before can still go back: a spot at its end is repeated right where its music is over
            // (2026-12-25: "it goes to another gamemode and then rewinds", "when it rewinds at the end i see the 4K mania or taiko"), or the whole map is made again.
            if (turn > furthestTurn && !isDone(turn))
                turn = furthestTurn;

            Playing.Value = turns[Math.Max(turn, 0)].mode;

            catchUp(Modes[Playing.Value], now);

            // The first part's mode is there to see, but not that only an SS will do. Nothing plays yet, so there's nothing to hold.
            if (asks[0] != FoundationSign.Kind.Any && !startSaid && clockContainer != null && gameplayClock.IsRunning)
            {
                startSaid = true;

                if (turn <= 0)
                {
                    var first = playableMaps[turns[0].mode];
                    var start = first.ControlPointInfo.TimingPointAt(first.HitObjects.Select(h => h.StartTime).DefaultIfEmpty(0).Min());
                    showModeFor(turns[0].mode, start.BeatLength * start.TimeSignature.Numerator, asks[0], false);
                }
            }

            if (turn <= furthestTurn)
                return;

            furthestTurn = turn;

            if (clockContainer == null || !gameplayClock.IsRunning || gameplayClock.IsRewinding)
                return;

            int mode = Playing.Value;
            var map = playableMaps[mode];
            var timing = map.ControlPointInfo.TimingPointAt(map.HitObjects.Select(h => h.StartTime).Where(t => t >= now).DefaultIfEmpty(now).Min());

            // Once the playfields have this frame's time: a jump that brought it here (auto-skip) has to reach them before the song stops, or the mode stands still.
            ScheduleAfterChildren(() =>
            {
                clockContainer.HoldClock();
                showModeFor(mode, timing.BeatLength * timing.TimeSignature.Numerator, asks[turn]);
            });
        }

        /// <summary>
        /// The game refuses a jump of more than half a second while play is frame-stable: a mode left behind by one stood still while the song played on.
        /// </summary>
        private void catchUp(DrawableRuleset mode, double now)
        {
            if (mode.FrameStablePlayback && Math.Abs(mode.FrameStableClock.CurrentTime - now) > 500)
            {
                mode.FrameStablePlayback = false;
                ScheduleAfterChildren(() => mode.FrameStablePlayback = true);
            }
        }

        /// <summary>
        /// The mode's name for a measure, then the held song plays on.
        /// </summary>
        /// <param name="mode">Which of <see cref="Modes"/>.</param>
        /// <param name="measure">How long, in milliseconds.</param>
        /// <param name="asked">Whether it has to be done perfectly.</param>
        /// <param name="held">Whether the song is held for it.</param>
        private void showModeFor(int mode, double measure, FoundationSign.Kind asked = FoundationSign.Kind.Any, bool held = true)
        {
            Debug.Assert(clockContainer != null);

            modeName.Text = asked == FoundationSign.Kind.Any ? names[mode] : $"{names[mode]} {FoundationSign.TextOf(asked)}";
            modeName.FadeIn(100);

            Scheduler.AddDelayed(() =>
            {
                modeName.FadeOut(300);

                if (held)
                    clockContainer.ReleaseClock();
            }, measure);
        }

        /// <summary>
        /// Every result a map's objects give, as the score counts them.
        /// </summary>
        private static int resultsOf(HitObject hitObject) => 1 + hitObject.NestedHitObjects.Sum(resultsOf);

        /// <summary>
        /// Whether the mode that plays now is done with everything before a turn. Without a rewind mod nothing goes back.
        /// </summary>
        private bool isDone(int turn)
        {
            var rewinds = Modes[Playing.Value].Mods.OfType<ModRewind>().ToArray();
            return rewinds.Length == 0 || HasReplayLoaded.Value || (gameplayClock.IsRunning && rewinds.All(m => m.IsDoneUntil(turns[turn].from)));
        }

        private double? doneSince;
        private bool arriving;
        private bool wasFrameStable;

        private void updateLaps()
        {
            int lap = Playing.Value;

            if (arriving)
            {
                // Back to frame-stable play once the new lap's playfield has caught up with the jump.
                if (Math.Abs(Modes[lap].FrameStableClock.CurrentTime - gameplayClock.CurrentTime) < 1)
                {
                    Modes[lap].FrameStablePlayback = wasFrameStable;
                    arriving = false;
                }

                return;
            }

            if (clockContainer == null || lap + 1 >= Modes.Count)
                return;

            // Done once every note has its result, and a beat of the song has gone by since with nothing taken back: a rewind for the last note stops the music at once.
            if (judged[lap] < expected[lap] || !gameplayClock.IsRunning)
            {
                if (judged[lap] < expected[lap])
                    doneSince = null;
                return;
            }

            double now = gameplayClock.CurrentTime;
            doneSince ??= now;

            if (now - doneSince < playableMaps[lap].ControlPointInfo.TimingPointAt(now).BeatLength)
                return;

            doneSince = null;
            startLap(lap + 1);
        }

        /// <summary>
        /// The next mode plays the map from the start: the song stops for a measure with the mode's name shown, then plays from just before the first note, so it comes in as usual.
        /// </summary>
        private void startLap(int lap)
        {
            Debug.Assert(clockContainer != null);

            var map = playableMaps[lap];
            double first = map.HitObjects.Min(h => h.StartTime);
            var timing = map.ControlPointInfo.TimingPointAt(first);
            double measure = timing.BeatLength * timing.TimeSignature.Numerator;
            double comesIn = Modes[lap] is IDrawableScrollingRuleset scrolling
                ? scrolling.ScrollingInfo.TimeRange.Value
                : map.HitObjects.OfType<IHasTimePreempt>().Select(h => h.TimePreempt).DefaultIfEmpty(measure).First();

            containers[lap - 1].GameTime.Freeze(gameplayClock.CurrentTime);
            clockContainer.HoldClock();

            wasFrameStable = Modes[lap].FrameStablePlayback;
            Modes[lap].FrameStablePlayback = false;
            arriving = true;
            containers[lap].GameTime.Unfreeze();
            Playing.Value = lap;
            clockContainer.Seek(Math.Max(first - comesIn, clockContainer.StartTime));

            showModeFor(lap, measure);
        }

        /// <summary>
        /// When each mode takes over: where the music of the part before is over and that of the next one starts, so all of a part's music plays in its mode, also after a rewind to just before it.
        /// It was halfway between the notes, 0.2 to 1 s into the next song: that was heard, stopped for the mode's name, and then went on (2026-12-25: "its a sound from another song then the one
        /// im curently in it plays a bit"). After a part with a slow beat it was before the music was over instead.
        /// </summary>
        /// <param name="parts">When the first note of each part is, when its music is over (<see cref="PracticeMapBuilder.EndOfMusic"/>), and its mode.</param>
        public static IReadOnlyList<(double from, int mode)> Turns(IEnumerable<(double start, double musicEnd, int mode)> parts)
        {
            var sorted = parts.OrderBy(p => p.start).ToList();
            var result = new List<(double from, int mode)>();

            for (int i = 0; i < sorted.Count; i++)
            {
                if (result.Count > 0 && result[^1].mode == sorted[i].mode)
                    continue;

                result.Add((i == 0 ? double.NegativeInfinity : Math.Min(sorted[i - 1].musicEnd, sorted[i].start), sorted[i].mode));
            }

            return result;
        }

        /// <summary>
        /// Where a part's last note ends. A part ends where the last one starts, and a long one goes on after that: it has to be seen until it's done.
        /// </summary>
        public static double EndOf(PracticePart part, IBeatmap playable)
            => playable.HitObjects.Where(o => part.Contains(o.StartTime)).Select(o => o.GetEndTime()).Append(part.End + part.Shift).Max();

        internal IReadOnlyList<(double from, int mode)> TurnList => turns;

        /// <summary>
        /// When the turn that a time is in starts.
        /// </summary>
        public static double TurnStart(IReadOnlyList<(double from, int mode)> turns, double time)
            => turns.LastOrDefault(t => time >= t.from, (from: double.NegativeInfinity, mode: 0)).from;

        public static int ModeAt(IReadOnlyList<(double from, int mode)> turns, double time)
            => turns.Count == 0 ? 0 : turns.LastOrDefault(t => time >= t.from, turns[0]).mode;

        public override IAdjustableAudioComponent Audio => audio;

        /// <summary>
        /// How the mode that plays now scrolls, for what's shown around its playfield (mania's combo counter, in the mania map of every key layout).
        /// </summary>
        public IScrollingInfo ScrollingInfo => scrollingInfo;

        private readonly PlayingScrollingInfo scrollingInfo = new PlayingScrollingInfo();

        private sealed class PlayingScrollingInfo : IScrollingInfo
        {
            private readonly Bindable<ScrollingDirection> direction = new Bindable<ScrollingDirection>();
            private readonly BindableDouble timeRange = new BindableDouble(1000);
            private readonly Bindable<IScrollAlgorithm> algorithm = new Bindable<IScrollAlgorithm>(new osu.Game.Rulesets.UI.Scrolling.Algorithms.ConstantScrollAlgorithm());

            public IBindable<ScrollingDirection> Direction => direction;
            public IBindable<double> TimeRange => timeRange;
            public IBindable<IScrollAlgorithm> Algorithm => algorithm;

            public void Follow(IScrollingInfo? info)
            {
                direction.UnbindBindings();
                timeRange.UnbindBindings();
                algorithm.UnbindBindings();

                if (info == null)
                    return;

                ((IBindable<ScrollingDirection>)direction).BindTo(info.Direction);
                ((IBindable<double>)timeRange).BindTo(info.TimeRange);
                ((IBindable<IScrollAlgorithm>)algorithm).BindTo(info.Algorithm);
            }
        }

        public override Playfield Playfield => playfield;

        public override PlayfieldAdjustmentContainer PlayfieldAdjustmentContainer => adjustment;

        public override Container Overlays => overlays;

        public override Container FrameStableComponents => frameStableComponents;

        public override IFrameStableClock FrameStableClock => Modes[Math.Clamp(Playing.Value, 0, Modes.Count - 1)].FrameStableClock;

        internal override bool FrameStablePlayback
        {
            get => Modes[0].FrameStablePlayback;
            set
            {
                foreach (var mode in Modes)
                    mode.FrameStablePlayback = value;
            }
        }

        public override IReadOnlyList<Mod> Mods { get; }

        // In order of time, as from one map: the song's progress bar counts on it.
        public override IEnumerable<HitObject> Objects => Modes.SelectMany(m => m.Objects).OrderBy(o => o.StartTime);

        public override double GameplayStartTime => Modes.Count == 0 ? 0 : Modes.Min(m => m.GameplayStartTime);

        public override GameplayCursorContainer? Cursor => null;

        // Replays would mix the inputs of four modes: not kept.
        public override void SetReplayScore(Score replayScore) => ReplayScore = replayScore;

        public override void SetRecordTarget(Score? score)
        {
        }

        public override void RequestResume(Action continueResume) => continueResume();

        public override void CancelResume()
        {
        }

        /// <summary>
        /// A mode, which is only seen and pressed while it plays. It always keeps its time, so taking over later is no jump.
        /// </summary>
        private partial class ModeContainer : Container
        {
            private bool isPlaying = true;

            public bool IsPlaying
            {
                set
                {
                    isPlaying = value;
                    Alpha = value ? 1 : 0;
                }
            }

            /// <summary>
            /// The song's time as this mode sees it: it stands still while another mode has its lap.
            /// </summary>
            public readonly LapClock GameTime = new LapClock();

            public ModeContainer()
            {
                RelativeSizeAxes = Axes.Both;
                AlwaysPresent = true;
            }

            protected override IReadOnlyDependencyContainer CreateChildDependencies(IReadOnlyDependencyContainer parent)
            {
                var dependencies = new DependencyContainer(base.CreateChildDependencies(parent));

                if (parent.Get<IGameplayClock>() is IGameplayClock real)
                {
                    GameTime.Real = real;
                    dependencies.CacheAs<IGameplayClock>(GameTime);
                }

                return dependencies;
            }

            public override bool PropagatePositionalInputSubTree => isPlaying && base.PropagatePositionalInputSubTree;

            public override bool PropagateNonPositionalInputSubTree => isPlaying && base.PropagateNonPositionalInputSubTree;
        }

        /// <summary>
        /// Nothing of its own to show: each mode has its playfield.
        /// </summary>
        private partial class AllModesPlayfield : Playfield
        {
            protected override GameplayCursorContainer? CreateCursor() => null;
        }

        /// <summary>
        /// The song's time, or a time standing still: a mode waiting for its lap mustn't see the notes go by.
        /// </summary>
        private class LapClock : IGameplayClock
        {
            public IGameplayClock? Real { get; set; }

            public bool Frozen { get; private set; }

            private double? frozenAt;

            /// <param name="at">Where it stands still: before the map starts if not given.</param>
            public void Freeze(double? at = null)
            {
                Frozen = true;
                frozenAt = at;
            }

            public void Unfreeze() => Frozen = false;

            private IGameplayClock real => Real ?? throw new InvalidOperationException("Not loaded yet.");

            private double frozenTime => frozenAt ?? real.StartTime;

            public double CurrentTime => Frozen ? frozenTime : real.CurrentTime;
            public double Rate => real.Rate;
            public bool IsRunning => !Frozen && real.IsRunning;
            public double ElapsedFrameTime => Frozen ? 0 : real.ElapsedFrameTime;
            public double FramesPerSecond => real.FramesPerSecond;
            public FrameTimeInfo TimeInfo => Frozen ? new FrameTimeInfo { Current = frozenTime, Elapsed = 0 } : real.TimeInfo;

            public void ProcessFrame()
            {
            }

            public double StartTime => real.StartTime;
            public double GameplayStartTime => real.GameplayStartTime;
            public IAdjustableAudioComponent AdjustmentsFromMods => real.AdjustmentsFromMods;
            public IBindable<bool> IsPaused => real.IsPaused;
            public bool IsRewinding => !Frozen && real.IsRewinding;
        }
    }
}
