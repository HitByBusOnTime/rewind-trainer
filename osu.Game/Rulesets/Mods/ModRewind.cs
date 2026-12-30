// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.Events;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Framework.Timing;
using osu.Framework.Utils;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Timing;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Online.API;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Screens.Play;
using osu.Game.Utils;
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

        [SettingSource("Run-up", "How many notes before the missed one to go back. Further if the pattern starts a bit earlier, and fewer where the notes are far apart.")]
        public BindableInt RunUpNotes { get; } = new BindableInt(4)
        {
            MinValue = 1,
            MaxValue = 16,
        };

        [SettingSource("Rewind animation length", "How many seconds the visible rewind takes.")]
        public BindableDouble AnimationSeconds { get; } = new BindableDouble(0.5)
        {
            MinValue = 0.25,
            MaxValue = 3,
            Precision = 0.25,
        };

        [SettingSource("Get-ready pause", "How many seconds to hold after a rewind so you can get ready. It gets longer, up to twice this, when you keep missing the first note after it.")]
        public BindableDouble HoldSeconds { get; } = new BindableDouble(0.75)
        {
            MinValue = 0,
            MaxValue = 3,
            Precision = 0.25,
        };

        /// <summary>
        /// Whether getting stuck at a spot slows it down until it's learnt (see <see cref="StuckSpots"/>).
        /// A mod which does this also shows the settings for it below.
        /// </summary>
        protected virtual bool SlowsDownWhenStuck => false;

        public virtual BindableInt RewindsBeforeSlowing { get; } = new BindableInt(5)
        {
            MinValue = 2,
            MaxValue = 20,
        };

        /// <summary>
        /// How much effort an object takes, given the one before it. Only how they compare with each other counts.
        /// </summary>
        public abstract double MeasureEffort(HitObject hitObject, HitObject? previous);

        /// <summary>
        /// How hard each note of a map is by its shape alone, as a share of the map's speed (1 = nothing special), or null if nothing is known.
        /// </summary>
        public virtual Func<double, double>? HardnessByMap(IEnumerable<HitObject> objects) => null;

        private RunUpChoice? runUps;

        /// <summary>
        /// Chooses how far to go back at each place by what the player learns from the most. Null if it's always <see cref="RunUpNotes"/>.
        /// </summary>
        internal RunUpChoice? RunUps => SlowsDownWhenStuck ? runUps ??= new RunUpChoice((AnimationSeconds.Value + HoldSeconds.Value) * 1000 + RunUp.LEAST_LEAD, NotesBetweenMisses.Value) : null;

        /// <summary>
        /// Starts a new play, with the settings as they are now.
        /// </summary>
        private protected void ForgetRunUps() => runUps = null;

        /// <summary>
        /// Where to rewind to after a miss (see <see cref="RunUp"/>).
        /// </summary>
        /// <param name="objects">The beatmap's top-level objects.</param>
        /// <param name="missedTime">The start time of the object that was missed.</param>
        /// <param name="speed">The speed of the music.</param>
        /// <param name="earlierLandings">Where earlier rewinds in this play landed.</param>
        /// <param name="staysDone">Whether a long object doesn't have to be played again.</param>
        internal double FindLanding(IEnumerable<HitObject> objects, double missedTime, double speed, IEnumerable<double>? earlierLandings = null, Func<HitObject, bool>? staysDone = null)
        {
            double gap = RunUps == null ? 0 : RunUp.UsualGap(objects, missedTime, NotesBetweenMisses.Value);

            if (RunUps != null)
                return landingWith(RunUps.NotesFor(missedTime, landingWith, gap, speed));

            // Playing up to the missed note shouldn't take longer than going back there did.
            double longest = Math.Max(1000, (AnimationSeconds.Value + HoldSeconds.Value) * 1000);

            return RunUp.GetRewindTarget(objects, missedTime, RunUpNotes.Value, longest, speed, earlierLandings, staysDone, isSpinner: IsSpinner);

            double landingWith(int notes) => RunUp.GetRewindTarget(objects, missedTime, notes, double.PositiveInfinity, speed, earlierLandings, staysDone, false, gap * RunUp.REST, IsSpinner);
        }

        /// <summary>
        /// Whether an object is a spinner, or what the mode has for one. A rewind never goes back past those (2026-12-24, "make so rewinds cant go before a spinner"): once it's spun it's done,
        /// and spinning it again takes a long time and teaches nothing about the notes after it.
        /// </summary>
        protected internal virtual bool IsSpinner(HitObject hitObject) => false;

        /// <summary>
        /// Whether no spinner is between two notes, so one can be played on from the other. A spinner is by itself.
        /// </summary>
        internal bool NoSpinnerBetween(IEnumerable<HitObject> objects, double a, double b)
        {
            return objects.Where(IsSpinner).All(o => sideOf(o, a) == sideOf(o, b));

            static int sideOf(HitObject spinner, double time) => time < spinner.StartTime ? -1 : time >= spinner.GetEndTime() ? 1 : 0;
        }

        /// <summary>
        /// The objects a rewind can go back to: none from before the last break, which is skipped (2026-12-24: "make the rewind not rewind before a skip section"). Going back past one meant
        /// waiting for the skip again, and notes that have nothing to do with the one that was missed.
        /// </summary>
        internal static IEnumerable<HitObject> SinceLastBreak(IEnumerable<HitObject> objects, IEnumerable<BreakPeriod> breaks, double missedTime)
        {
            double since = breaks.Where(b => b.EndTime <= missedTime).Select(b => b.StartTime).DefaultIfEmpty(double.NegativeInfinity).Max();

            return objects.Where(o => o.StartTime > since);
        }

        /// <summary>
        /// Whether two notes are played without a break in between.
        /// </summary>
        internal static bool NoBreakBetween(IEnumerable<BreakPeriod> breaks, double a, double b) => !breaks.Any(p => p.StartTime >= Math.Min(a, b) && p.EndTime <= Math.Max(a, b));

        public virtual BindableBool MeasureSlowSpeed { get; } = new BindableBool(true);

        public virtual BindableDouble SlowSpeed { get; } = new BindableDouble(0.75)
        {
            MinValue = 0.05,
            MaxValue = 0.95,
            Precision = 0.05,
        };

        public virtual BindableInt CleanPasses { get; } = new BindableInt(2)
        {
            MinValue = 1,
            MaxValue = CleanPassChoice.MOST,
        };

        /// <summary>
        /// Whether each spot gets its own number of <see cref="CleanPasses"/> (see <see cref="CleanPassChoice"/>).
        /// </summary>
        public virtual BindableBool ChooseCleanPasses { get; } = new BindableBool(true);

        /// <summary>
        /// Whether the map follows the player, faster or slower than normal: to the speed at which they would miss once in <see cref="NotesBetweenMisses"/> notes (see <see cref="MeasuredMapSpeed"/>).
        /// Only for mods with <see cref="SlowsDownWhenStuck"/>.
        /// </summary>
        public virtual BindableBool SpeedUpEasyParts { get; } = new BindableBool(true);

        /// <summary>
        /// How hard the map pushes the player. By default it's as hard as a spot that's being repeated (see <see cref="MeasuredSpeed"/>): the notes before a miss and the missed one
        /// are all hit in about 6 of 10 tries, which is what's left of 5 notes when 1 in 10 is missed. Whoever hits nearly everything only goes through the motions.
        /// </summary>
        /// <remarks>
        /// At 1 in 30, the player it was made for really missed 1 in 64 first tries, and spent two thirds of the time on notes they could hit already.
        /// </remarks>
        public virtual BindableInt NotesBetweenMisses { get; } = new BindableInt(10)
        {
            MinValue = 5,
            MaxValue = 100,
        };

        /// <summary>
        /// The speed of the music, which is lower while a spot is slowed down and higher while the map is easy. Its pitch stays the same.
        /// </summary>
        public BindableDouble Speed { get; } = new BindableDouble(1);

        /// <summary>
        /// What the music plays at: <see cref="Speed"/>, but going there smoothly during play. With a step at every note, everything that moves kept changing its pace at once.
        /// </summary>
        public BindableDouble PlayedSpeed { get; } = new BindableDouble(1);

        /// <summary>
        /// The slowest the music is stretched to without changing its pitch. The audio library doesn't accept 5%, also together with Half Time,
        /// and it can't be recognised any more long before that, so anything slower is played lower too.
        /// </summary>
        private const double slowest_tempo = 0.2;

        private readonly BindableDouble playedTempo = new BindableDouble(1);
        private readonly BindableDouble playedFrequency = new BindableDouble(1);

        protected void AddSpeedTo(IAdjustableAudioComponent track)
        {
            PlayedSpeed.BindValueChanged(s =>
            {
                playedTempo.Value = Math.Max(slowest_tempo, s.NewValue);
                playedFrequency.Value = s.NewValue / playedTempo.Value;
            }, true);

            track.AddAdjustment(AdjustableProperty.Tempo, playedTempo);
            track.AddAdjustment(AdjustableProperty.Frequency, playedFrequency);
        }

        /// <summary>
        /// For limits meant in real time, like how long a key may stay down: how much longer they are in the song's time when it plays faster, and shorter when slower.
        /// Below full speed too: kept in the song's time there, 0.3 s held at half speed was let through as 0.6 s.
        /// </summary>
        protected double RealTime => PlayedSpeed.Value;

        /// <summary>
        /// Whether a result should trigger a rewind.
        /// </summary>
        public abstract bool ShouldRewind(JudgementResult result);

        /// <summary>
        /// Whether a rewind for a result was for one of the rules about how keys are pressed (a split chord, notes pressed together), not for missing the note.
        /// It still rewinds, but the map doesn't slow down for it, nor learn the player's speed from it: slowing down doesn't help those. In mania they were more frequent
        /// the slower the map played (2026-12-20: a split chord 1 in 4 below 70% of the speed, 1 in 21 at 85-100%), and the map sank to 60% on the user's 2-star maps:
        /// "it still gives me to easy stuff in mania for all modes practice".
        /// </summary>
        public bool BrokeARule(JudgementResult result) => RuleBroken(result) != null;

        /// <summary>
        /// The rule a result broke (<see cref="BrokeARule"/>), if it did, with the press that was wrong: every note was hit, so nothing else says why it goes back.
        /// </summary>
        public virtual BrokenRule? RuleBroken(JudgementResult result) => null;

        /// <summary>
        /// A rule about how keys are pressed that was broken.
        /// </summary>
        /// <param name="Press">The hit that was furthest from its time. It can be another note's than the one judged last.</param>
        /// <param name="Together">Whether notes were pressed together that weren't meant to be. Otherwise they were meant to be, and weren't.</param>
        public readonly record struct BrokenRule(JudgementResult Press, bool Together);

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

        /// <summary>
        /// Whether a result is missing in a part of a Practice map chosen for the player's timing (<see cref="PracticePart.Timing"/>): there a hit that isn't the best there is
        /// (osu!'s 300, taiko's GREAT, mania's best judgement) counts as a miss once a pass through the part has as many of them as the player usually has in so many notes
        /// (<see cref="PracticePart.UsualNotBest"/>, <see cref="PracticeSpots.AllowedNotBest"/>): they pass it by beating their usual timing there. Outside such parts it never is.
        /// Only what's judged by its timing: catch has none.
        /// </summary>
        /// <remarks>
        /// At first every hit that wasn't the best rewound there (2026-12-20, "do all of them" to "Accuracy, not only misses ... turning 100s into 300s"). The user: "the circles required
        /// SS presses nearly to count as hit", and to how hard it should be, "whathever its the best for improving the player". All the best is about one pass in 400 for ten notes at
        /// their timing, so it taught little but rewinds; only misses made the parts easy again. A pass starts where the latest rewind landed (<see cref="StartTimingPass"/>).
        /// The same result may be asked about more than once: the answer stays the same.
        /// Since 2026-12-24 only in the map of every mode: the others say how accurate each hit has to be (<see cref="PracticePart.Accuracy"/>).
        /// </remarks>
        /// <param name="beatmap">The map that's played, with its parts.</param>
        /// <param name="result">The result.</param>
        public static bool MissesTheBest(IBeatmap beatmap, JudgementResult result)
        {
            if (!result.IsHit || !result.Judgement.MaxResult.IsBasic() || !HitEventExtensions.AffectsUnstableRate(result.HitObject, result.Type)
                || beatmap.PracticeParts.PartAt(result.HitObject.StartTime) is not { Timing: true, Accuracy: null } part || !part.Contains(result.HitObject.StartTime))
                return false;

            var pass = timing_passes.GetValue(beatmap, _ => new TimingPass());
            double time = result.HitObject.StartTime;
            bool notBest = result.Type != result.Judgement.MaxResult;

            pass.NotBest[result.HitObject] = notBest;

            if (!notBest)
                return false;

            double from = Math.Max(pass.From, part.At - 1);
            int notes = beatmap.HitObjects.Count(h => h.StartTime >= from && part.Contains(h.StartTime));
            int offHere = pass.NotBest.Count(h => h.Value && h.Key.StartTime >= from && h.Key.StartTime <= time && part.Contains(h.Key.StartTime));

            return offHere > PracticeSpots.AllowedNotBest(part.UsualNotBest, notes);
        }

        /// <summary>
        /// Whether a result isn't good enough where a Practice map wants an SS (<see cref="PracticePart.Foundation"/>, 2026-12-24: "like a corner stone make it so it needs to be done SS").
        /// In mania a 300 is the best there is in this build.
        /// </summary>
        public static bool FailsFoundation(IBeatmap beatmap, JudgementResult result)
            => CostsSS(result) && beatmap.PracticeParts.PartAt(result.HitObject.StartTime) is { Foundation: true };

        /// <summary>
        /// Whether the foundations in a Practice map have to be done perfectly with this mod. Only where what's too hard gets slower: at normal speed all the best can take
        /// any number of tries.
        /// </summary>
        public bool NeedsFoundations => SlowsDownWhenStuck;

        /// <summary>
        /// A new pass through the parts for timing starts at a time: where a rewind landed. Hits before it don't count in the pass (<see cref="MissesTheBest"/>).
        /// </summary>
        public static void StartTimingPass(IBeatmap beatmap, double from) => timing_passes.GetValue(beatmap, _ => new TimingPass()).From = from;

        /// <summary>
        /// For each map that's played, which notes in parts for timing were last hit not the best there is, and where the latest pass started.
        /// </summary>
        private static readonly ConditionalWeakTable<IBeatmap, TimingPass> timing_passes = new ConditionalWeakTable<IBeatmap, TimingPass>();

        private class TimingPass
        {
            public readonly Dictionary<HitObject, bool> NotBest = new Dictionary<HitObject, bool>();
            public double From = double.MinValue;
        }

        // Misses are undone by the rewind, so the run never fails.
        public bool PerformFail() => false;

        /// <summary>
        /// How many times this play rewound. Saved with the score (see <see cref="SETTINGS_KEY"/>) and shown on the results and leaderboard.
        /// </summary>
        public int Rewinds { get; internal set; }

        /// <summary>
        /// Whether stuck spots may be left early, to come back to after the map. Where one map switches between game modes, only with <see cref="InTurn"/>:
        /// each mode would think the map is over after its own last part, while the others still have theirs to play.
        /// </summary>
        public bool MayLeaveSpots { get; set; } = true;

        /// <summary>
        /// Where one map switches between game modes, which of them goes back to its spots next once all of it is over. Null everywhere else.
        /// </summary>
        public ComingBackInTurn? InTurn { get; set; }

        /// <summary>
        /// This mode's name, for <see cref="InTurn"/>.
        /// </summary>
        public string NameInTurn { get; set; } = string.Empty;

        /// <summary>
        /// The earliest the music may start again for the note at a time, where something else decides it: in a map that switches between game modes, where this mode's turn starts.
        /// Before that another mode's playfield shows, and its last notes would come back to be played again.
        /// </summary>
        public Func<double, double>? EarliestStart { get; set; }

        /// <summary>
        /// The key the rewind count is saved under, among this mod's settings in the score. It isn't a setting, so loading the mod ignores it.
        /// </summary>
        public const string SETTINGS_KEY = "rewinds";

        /// <summary>
        /// The fastest speed the player kept up in this play, in whole percents, where 1 is normal speed (see <see cref="MeasuredMapSpeed.FastestPlayed"/>).
        /// Null if the mod doesn't change the speed, or for scores from before this was saved. The score is multiplied by it, so a slow play doesn't beat a faster one
        /// just for being easier. Saved with the score, shown on the results and leaderboard, and there again when the score's mods are loaded.
        /// </summary>
        public double? TopSpeed { get; internal set; }

        /// <summary>
        /// Whether there are spots to come back to after the map, or it's happening.
        /// </summary>
        public enum ComingBack
        {
            /// <summary>
            /// There is nothing to come back to, or not any more.
            /// </summary>
            Nothing,

            /// <summary>
            /// The results have to wait once the map is over.
            /// </summary>
            AfterTheMap,

            /// <summary>
            /// The map is over, and nothing that happens counts for the score any more.
            /// </summary>
            Now,
        }

        /// <summary>
        /// Says when the player has to hold back the results, and when to keep the score as it is. Setting it to <see cref="ComingBack.Nothing"/> ends it.
        /// </summary>
        public Bindable<ComingBack> ComesBack { get; } = new Bindable<ComingBack>();

        /// <summary>
        /// Called on a map made of parts of others when every note of one was played, with where it ends. Its music goes on, and if nothing in it is still to be repeated,
        /// <see cref="PartOver"/> comes after that. Again each time it went back into it since.
        /// </summary>
        public Action<double>? PartEnding { get; set; }

        /// <summary>
        /// Called after <see cref="PartEnding"/>, once the music of the part is over too and nothing in it is still to be repeated.
        /// </summary>
        public Action? PartOver { get; set; }

        /// <summary>
        /// What was played so far of a map made of parts, or null if nothing was yet.
        /// </summary>
        public Func<PracticeMapUpdate.Played?> PlayedSoFar { get; internal set; } = () => null;

        /// <summary>
        /// Ends the record of this play where it is, as the map is about to be made again from it (<see cref="PracticeMapUpdate"/>).
        /// </summary>
        public Action EndRecordForUpdate { get; internal set; } = () => { };

        /// <summary>
        /// On a map made of parts, whether every part that starts before a time is over for good, with its music: nothing in one can send the player back any more.
        /// </summary>
        public Func<double, bool> IsDoneUntil { get; internal set; } = _ => true;

        /// <summary>
        /// The key the top speed is saved under, next to the rewind count.
        /// </summary>
        public const string TOP_SPEED_KEY = "top_speed";

        /// <summary>
        /// Keeps the top speed, which isn't a setting, so a replay has the same score as the play.
        /// </summary>
        public override Mod DeepClone()
        {
            var clone = (ModRewind)base.DeepClone();
            clone.TopSpeed = TopSpeed;
            return clone;
        }

        /// <summary>
        /// A mod from a score to play with again: without what the player did in that play.
        /// </summary>
        public static Mod ForNewPlay(Mod mod)
        {
            if (mod is not ModRewind { TopSpeed: not null })
                return mod;

            var clone = (ModRewind)mod.DeepClone();
            clone.TopSpeed = null;
            return clone;
        }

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
        /// <summary>
        /// The rewind mods being played: also those each game mode plays in a map that switches between them.
        /// </summary>
        public static IEnumerable<ModRewind> In(IEnumerable<Mod> mods)
            => mods.SelectMany(m => m is AllModes.IHasModeMods modes ? modes.ModeMods : new[] { m }).OfType<ModRewind>();

        public static int? RewindsIn(ScoreInfo score) => (int?)score.APIMods.Select(m => Saved(m, SETTINGS_KEY)).FirstOrDefault(v => v != null);

        /// <summary>
        /// The <see cref="TopSpeed"/> of a saved play, or null if it wasn't played with a mod that changes the speed (or before this was saved).
        /// </summary>
        public static double? TopSpeedIn(ScoreInfo score) => score.APIMods.Select(m => Saved(m, TOP_SPEED_KEY)).FirstOrDefault(v => v != null);

        /// <summary>
        /// A number saved with a mod which isn't one of its settings.
        /// </summary>
        internal static double? Saved(APIMod mod, string key)
        {
            if (!mod.Settings.TryGetValue(key, out object? value))
                return null;

            try
            {
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return null;
            }
        }

        public bool RestartOnFail => false;

        /// <summary>
        /// Lands this long after the previous object at the very least, when its own hit window isn't known.
        /// An object hit late has its result undone by landing before that hit, which brings it back with almost no time left.
        /// </summary>
        private const double late_hit_margin = 200;

        private static readonly HitResult[] hit_results_late_first = { HitResult.Meh, HitResult.Ok, HitResult.Good, HitResult.Great, HitResult.Perfect };

        /// <summary>
        /// Where the object containing <paramref name="time"/> starts: a long object's start for anything inside it.
        /// </summary>
        public static double StartOfContaining(IEnumerable<HitObject> objects, double time)
            => objects.Where(o => o.StartTime <= time && o.GetEndTime() >= time)
                      .Select(o => o.StartTime)
                      .DefaultIfEmpty(time)
                      .Min();

        /// <summary>
        /// How early an object can be hit, or null if it isn't hit by pressing something at its time.
        /// </summary>
        internal static double? EarlyHitWindow(HitObject hitObject)
        {
            // A long object's start is an object of its own in some modes.
            foreach (var timed in hitObject.NestedHitObjects.Take(1).Prepend(hitObject))
            {
                foreach (var result in hit_results_late_first)
                {
                    if (timed.HitWindows is HitWindows windows && windows != HitWindows.Empty && windows.IsHitResultAllowed(result))
                        return windows.WindowFor(result);
                }
            }

            return null;
        }

        /// <summary>
        /// How early a press still counts for an object, as a miss if it's before its <see cref="EarlyHitWindow"/>. Null if it isn't hit by pressing.
        /// </summary>
        internal static double? EarlyMissWindow(HitObject hitObject)
        {
            foreach (var timed in hitObject.NestedHitObjects.Take(1).Prepend(hitObject))
            {
                if (timed.HitWindows is HitWindows windows && windows != HitWindows.Empty && windows.IsHitResultAllowed(HitResult.Miss))
                    return Math.Max(windows.WindowFor(HitResult.Miss), EarlyHitWindow(hitObject) ?? 0);
            }

            return EarlyHitWindow(hitObject);
        }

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
    }

    /// <summary>
    /// The rewind for one ruleset: its objects, and the gameplay keys to ignore while a rewind is happening.
    /// </summary>
    public abstract class ModRewind<TObject, TAction> : ModRewind, IApplicableToDrawableRuleset<TObject>, IApplicableToDrawableHitObject
        where TObject : HitObject
        where TAction : struct
    {
        /// <summary>
        /// Whether a key is ignored during a rewind. By default every gameplay key is, so nothing gets hit while time stands still,
        /// apart from just before play resumes.
        /// </summary>
        protected virtual bool IgnoreDuringRewind(TAction action) => true;

        /// <summary>
        /// Whether there's nothing to do for an object but hold a key once it has started, so it isn't worth waiting for or doing again.
        /// </summary>
        protected virtual bool IsOnlyHeld(HitObject hitObject) => false;

        /// <summary>
        /// Whether a press should get through anyway, for example because the game is waiting for it after resuming.
        /// </summary>
        protected virtual bool LetPressThrough(DrawableRuleset<TObject> drawableRuleset) => false;

        /// <summary>
        /// Called after each rewind with a <see cref="ModRewindRandom"/>, before <see cref="OnRewindSettled"/>.
        /// </summary>
        /// <param name="drawableRuleset">What the map is played in.</param>
        /// <param name="moved">Where the notes that are played again went, or null if nothing moved.</param>
        protected virtual void OnNotesMoved(DrawableRuleset<TObject> drawableRuleset, NotesMoved? moved)
        {
        }

        /// <summary>
        /// Called when a rewind lands and again when play resumes, to tidy up anything the trip back in time left behind.
        /// </summary>
        protected virtual void OnRewindSettled(DrawableRuleset<TObject> drawableRuleset)
        {
        }

        /// <summary>
        /// Whether pressing a key with nothing to hit counts as a miss. Needs <see cref="LaneOf(TAction, DrawableRuleset{TObject})"/>, or <see cref="MissCauses.ClickedForNothing"/> without lanes.
        /// </summary>
        protected virtual bool CountStrayPresses => false;

        /// <summary>
        /// Whether a press is for an object, although the game doesn't judge anything for it. It's never a stray one then.
        /// </summary>
        /// <param name="action">What was pressed.</param>
        /// <param name="time">When, in the song's time.</param>
        /// <param name="hitObject">One of the beatmap's top-level objects.</param>
        /// <param name="result">How it was hit, if it was already.</param>
        protected virtual bool IsFor(TAction action, double time, HitObject hitObject, JudgementResult? result) => false;

        /// <summary>
        /// Whether holding a key down with no long note to hold counts as a miss. Needs both <c>LaneOf</c> overloads.
        /// </summary>
        protected virtual bool CountHeldKeys => false;

        /// <summary>
        /// How long, in milliseconds, a key may stay down after the press for a normal note when <see cref="CountHeldKeys"/> is on.
        /// </summary>
        protected virtual double NormalNoteHoldLimit => 300;

        /// <summary>
        /// Whether the map plays on after a slip that isn't repeated (see <see cref="Slips"/>). It still counts against the player's speed.
        /// </summary>
        protected virtual bool ForgivesSlips => false;

        /// <summary>
        /// Whether a result which <see cref="ModRewind.ShouldRewind"/> is only a slip, as the note itself was hit.
        /// </summary>
        protected virtual bool IsSlip(JudgementResult result) => false;

        /// <summary>
        /// The lane a key plays, so a press can be matched with what it hit. Null for keys that don't hit anything.
        /// </summary>
        protected virtual int? LaneOf(TAction action, DrawableRuleset<TObject> drawableRuleset) => null;

        /// <summary>
        /// The lane an object is in.
        /// </summary>
        protected virtual int? LaneOf(HitObject hitObject) => null;

        /// <summary>
        /// Where on the screen an object has to be hit, and how big it is there, for modes where that's a different place each time.
        /// </summary>
        protected virtual (Vector2 centre, float radius)? PlaceOf(HitObject hitObject, DrawableRuleset<TObject> drawableRuleset) => null;

        /// <summary>
        /// How much effort an object takes next to the others of the map, to know its hard parts from (see <see cref="PartDifficulty"/>).
        /// Where all of them are hit in the same way, only how many there are counts.
        /// </summary>
        /// <param name="hitObject">A top-level object.</param>
        /// <param name="previous">The one before it, if there is one.</param>
        protected virtual double EffortOf(HitObject hitObject, HitObject? previous) => 1;

        public override double MeasureEffort(HitObject hitObject, HitObject? previous) => EffortOf(hitObject, previous);

        /// <summary>
        /// The effort of getting to an object in time, for modes where that's what is hard.
        /// </summary>
        /// <param name="distance">How far it is, where 1 is the size of what has to be reached.</param>
        /// <param name="hitObject">The object.</param>
        /// <param name="previous">The one before it, if there is one.</param>
        protected static double EffortOfReaching(double distance, HitObject hitObject, HitObject? previous)
        {
            // Hitting something in the same place again takes a little too.
            const double staying = 0.2;

            // The first one doesn't count, as nothing says where it's reached from.
            double time = previous == null ? 1000 : Math.Max(20, hitObject.StartTime - previous.StartTime);
            return (staying + distance) / (time / 1000);
        }

        /// <summary>
        /// The ruleset this mod was applied to, for rules that need to look at the whole map.
        /// </summary>
        protected DrawableRuleset<TObject>? AppliedRuleset { get; private set; }

        /// <summary>
        /// Plays the parts of a Practice map that are for it with the mod Hidden. Null if there are none.
        /// </summary>
        private HiddenParts? hiddenParts;

        public void ApplyToDrawableHitObject(DrawableHitObject drawable) => hiddenParts?.ApplyTo(drawable);

        public void ApplyToDrawableRuleset(DrawableRuleset<TObject> drawableRuleset)
        {
            AppliedRuleset = drawableRuleset;
            hiddenParts = HiddenParts.For(drawableRuleset);
            ForgetRunUps();

            var stuckSpots = SlowsDownWhenStuck
                ? new StuckSpots(drawableRuleset.Objects.ToList(), drawableRuleset.Beatmap.Breaks.ToList(),
                    (missed, speed) => FindLanding(togetherWith(missed), missed, speed, staysDone: staysDone), RewindsBeforeSlowing.Value, SlowSpeed.Value, CleanPasses.Value, MeasureSlowSpeed.Value)
                {
                    IsOnlyHeld = IsOnlyHeld,
                    RunUpNotes = RunUpNotes.Default,
                    CleanPassChoice = ChooseCleanPasses.Value && CleanPassChoice.Enabled ? new CleanPassChoice((AnimationSeconds.Value + HoldSeconds.Value) * 1000) : null,
                    IsSpinner = IsSpinner,
                    IsSamePart = (a, b) => drawableRuleset.Beatmap.PracticeParts.PartAt(a) == drawableRuleset.Beatmap.PracticeParts.PartAt(b) && NoSpinnerBetween(drawableRuleset.Objects, a, b)
                                           && NoBreakBetween(drawableRuleset.Beatmap.Breaks, a, b),
                    MusicEnd = time => drawableRuleset.Beatmap.PracticeParts.PartAt(time) is PracticePart part ? PracticeMapBuilder.EndOfMusic(drawableRuleset.Beatmap, part) : double.PositiveInfinity,
                    MayLeave = MayLeaveSpots,
                }
                : null;

            // Holding it once was enough. Going back before a long one only to hold it again takes longer than the notes after it.
            // A map made of parts of others has other music before each of them, which has nothing to do with the note.
            // Nor what's before a break: that's skipped.
            IEnumerable<HitObject> togetherWith(double time) => SinceLastBreak(drawableRuleset.Beatmap.PracticeParts.PartAt(time) is PracticePart part ? drawableRuleset.Objects.Where(o => part.Contains(o.StartTime)) : drawableRuleset.Objects, drawableRuleset.Beatmap.Breaks, time);

            bool staysDone(HitObject hitObject) => IsOnlyHeld(hitObject) && drawableRuleset.Playfield.TopLevelEntries.Any(e => e.HitObject == hitObject && e.AllJudged);

            var overlay = new RewindOverlay<TObject, TAction>(drawableRuleset, ShouldRewind, ForgivesSlips ? IsSlip : null,
                a => IgnoreDuringRewind(a), () => LetPressThrough(drawableRuleset), () => OnRewindSettled(drawableRuleset),
                (missed, speed, landings) => FindLanding(togetherWith(missed), missed, speed, landings, staysDone), IsOnlyHeld, AnimationSeconds.Value * 1000, HoldSeconds.Value * 1000,
                a => LaneOf(a, drawableRuleset), LaneOf, o => PlaceOf(o, drawableRuleset), EffortOf, CountStrayPresses, (a, time) => drawableRuleset.Playfield.TopLevelEntries.Any(e => IsFor(a, time, e.HitObject, e.Result)), CountHeldKeys, NormalNoteHoldLimit, () => Rewinds++, s => TopSpeed = s,
                stuckSpots, RunUps, ComesBack, Speed, PlayedSpeed, SlowsDownWhenStuck && SpeedUpEasyParts.Value ? NotesBetweenMisses.Value : null, RuleBroken);

            overlay.EarliestStart = time => EarliestStart?.Invoke(time) ?? double.NegativeInfinity;
            overlay.PartEnding = end => PartEnding?.Invoke(end);
            overlay.PartOver = () => PartOver?.Invoke();
            overlay.HidesParts = hiddenParts != null;
            overlay.SaysOf = saysOf;
            overlay.InTurn = InTurn;
            InTurn?.Add(NameInTurn, overlay);
            overlay.StartsAgainAt = hitObject => hiddenParts?.StartsAgainAt(hitObject);

            if (hiddenParts != null)
                drawableRuleset.Overlays.Add(hiddenParts);

            if (drawableRuleset.Mods.OfType<ModRewindRandom>().FirstOrDefault() is ModRewindRandom random)
            {
                overlay.MoveNotes = (from, to, missed, other) =>
                {
                    var moved = random.Move(drawableRuleset, drawableRuleset.Beatmap, from, to, missed, other);
                    OnNotesMoved(drawableRuleset, moved);
                    return moved;
                };
            }

            PlayedSoFar = () => overlay.PlayedSoFar;
            EndRecordForUpdate = overlay.EndRecordForUpdate;
            IsDoneUntil = overlay.IsDoneUntil;
            drawableRuleset.Overlays.Add(overlay);

            // Where one map switches between game modes, it's said with the mode's name.
            if (NeedsFoundations && MayLeaveSpots && InTurn == null && drawableRuleset.Beatmap.PracticeParts.Any(p => p.Foundation))
                drawableRuleset.Overlays.Add(new FoundationSign(drawableRuleset.Beatmap, hiddenParts != null, time => overlay.IsDoneUntil(time)));

            // With the mods that want an SS everywhere, that's what every hit has to be anyway.
            string? saysOf(PracticePart part) => PartSign.TextFor(part, hiddenParts != null, Acronym is not ("RS" or "OS"));

            // Where an SS is asked for, that sign says it all.
            var says = drawableRuleset.Beatmap.PracticeParts.Where(p => !p.Foundation || !NeedsFoundations).Select(p => (part: p, text: saysOf(p))).ToList();

            if (says.Any(s => s.text != null))
                drawableRuleset.Overlays.Add(new PartSign(drawableRuleset.Beatmap, says, time => overlay.IsDoneUntil(time)));

            drawableRuleset.NewResult += overlay.OnNewResult;
            drawableRuleset.RevertResult += overlay.OnRevertResult;
        }
    }

    internal partial class RewindOverlay<TObject, TAction> : CompositeDrawable, IKeyBindingHandler<TAction>, ComingBackInTurn.IMode
        where TObject : HitObject
        where TAction : struct
    {
        private const double max_seek_lead = 200;

        /// <summary>
        /// See <see cref="ModRewind.EarliestStart"/>.
        /// </summary>
        public Func<double, double> EarliestStart { get; set; } = _ => double.NegativeInfinity;

        /// <summary>
        /// See <see cref="ModRewind.PartEnding"/>.
        /// </summary>
        public Action<double> PartEnding { get; set; } = _ => { };

        /// <summary>
        /// See <see cref="ModRewind.PartOver"/>.
        /// </summary>
        public Action PartOver { get; set; } = () => { };

        /// <summary>
        /// Whether some parts are played with Hidden (<see cref="Mods.HiddenParts"/>).
        /// </summary>
        public bool HidesParts { get; set; }

        /// <summary>
        /// What's different in a part of a Practice map (<see cref="PartSign.TextFor"/>), or null if nothing is. It's said again when a hard spot in it comes back after the map
        /// (2026-12-30: "it says as well for practice the accuracy , SS ,hiden"). Parts that need an SS are done right away and never come back. In a map of several modes it comes after the mode's name.
        /// </summary>
        public Func<PracticePart, string?> SaysOf { get; set; } = _ => null;

        /// <summary>
        /// See <see cref="ModRewind.InTurn"/>.
        /// </summary>
        public ComingBackInTurn? InTurn { get; set; }

        // By the song's own time: in a map of several modes, one that isn't playing can stand still where a skip left it (DrawableAllModesRuleset.catchUp).
        public bool IsPastItsLastNote => gameplayClock.CurrentTime >= (lastStart ??= drawableRuleset.Objects.Max(o => o.StartTime));

        private double? lastStart;

        public bool IsPlayed => IsPastItsLastNote && !IsBusy && pendingPress == null && playedEntries.All(e => e.AllJudged);

        public bool IsBusy => phase != Phase.Idle || stuckSpots?.Repeating == true;

        public double? LatestLeft => stuckSpots?.LatestLeft;

        public int Left => stuckSpots?.LeftForLater ?? 0;

        /// <summary>
        /// Called with the first note there is after a rewind, before anything is played again.
        /// </summary>
        public Action<HitObject?> StartsAgainAt { get; set; } = _ => { };

        /// <summary>
        /// Puts the notes from one time to another somewhere else, before they're played again (<see cref="ModRewindRandom"/>). Null if they stay where they are.
        /// </summary>
        public Func<double, double, double, OtherWay?, NotesMoved?>? MoveNotes { get; set; }

        /// <summary>
        /// The note that went wrong last. A spot that's played again after a clean pass is still about that one.
        /// </summary>
        private double lastMissed = double.NaN;

        /// <summary>
        /// How many times in a row it went back for that note, and how far along the way to it the cursor was from it the last time, in its radii, if that's what went wrong.
        /// </summary>
        private int timesMissed;

        private double? lastOffBy;

        /// <summary>
        /// Whether the way into that note is another one than the map's now (<see cref="OtherWay"/>). It always takes another pass with the map's own to go on.
        /// </summary>
        private bool otherWayNow;

        private bool longerNext = Random.Shared.Next(2) == 0;

        /// <summary>
        /// The last note that was tried already, of those that are played again. What's after it is where the map has it: it's the first try at that.
        /// </summary>
        private double triedUntil = double.NegativeInfinity;

        private enum Phase
        {
            Idle,
            Rewinding,
            Holding,
        }

        private readonly DrawableRuleset<TObject> drawableRuleset;
        private readonly Func<JudgementResult, bool> shouldRewind;

        /// <summary>
        /// Whether a result to rewind for is only a slip. Null if those always rewind too.
        /// </summary>
        private readonly Func<JudgementResult, bool>? isSlip;

        /// <summary>
        /// Whether a result is only a mistake because it's in a foundation: anywhere else it would have been good enough for the mod.
        /// </summary>
        private readonly Func<JudgementResult, bool> isOnlyForSS;

        /// <summary>
        /// Whether something was hit further off than it may be in that part of a Practice map (<see cref="PracticePart.Accuracy"/>).
        /// </summary>
        private bool notAccurate(JudgementResult result)
        {
            double time = result.HitObject.StartTime;

            if (!result.IsHit || drawableRuleset.Beatmap.PracticeParts.PartAt(time) is not { Accuracy: double level, Foundation: false } part || !part.Contains(time))
                return false;

            if (part.AccurateAfterMiss == true)
            {
                if (!accuratePass.Counts(time, stuckSpots?.Repeating == true ? stuckSpots.NextCanBeLast : null) || firstNote.IsOnlyFirst(time))
                    return false;

                level = accuratePass.Now(level);
            }

            return PracticeAccuracy.IsTooFarOff(level, drawableRuleset.Causes?.OffBy(result));
        }

        /// <summary>
        /// Which hits have to be accurate in a part where that's for getting past what was missed.
        /// </summary>
        private readonly AccuratePass accuratePass = new AccuratePass();

        /// <summary>
        /// What the player's misses come from when the note before was late (null if that isn't followed).
        /// </summary>
        private LateLead? lateLead;

        /// <summary>
        /// Whether a note was late again that made them miss the next one, while its spot is repeated (<see cref="LateLead"/>).
        /// </summary>
        private bool lateAgain(JudgementResult result)
            => result.IsHit && stuckSpots?.Repeating == true && lateLead != null && HitEventExtensions.AffectsUnstableRate(result.HitObject, result.Type)
               && lateLead.IsLateAgain(result.HitObject.StartTime, result.TimeOffset, speed.Value);

        private bool failsFoundation(JudgementResult result) => stuckSpots != null && ModRewind.FailsFoundation(drawableRuleset.Beatmap, result);

        /// <summary>
        /// The rule about how keys are pressed that a rewind for a result was for, if it was for one (see <see cref="ModRewind.RuleBroken"/>).
        /// </summary>
        private readonly Func<JudgementResult, ModRewind.BrokenRule?>? ruleBroken;

        private readonly Slips? slips;
        private readonly RunUpChoice? runUps;

        private readonly Func<TAction, bool> ignoreDuringRewind;
        private readonly Func<bool> letPressThrough;
        private readonly Action settled;
        private readonly Func<double, double, IEnumerable<double>, double> findLanding;
        private readonly Func<HitObject, bool> isOnlyHeld;
        private readonly double animationLength;
        private readonly double holdLength;
        private readonly Func<TAction, int?> laneOfAction;
        private readonly Func<HitObject, int?> laneOfObject;
        private readonly Func<HitObject, (Vector2 centre, float radius)?> placeOf;
        private readonly Func<HitObject, HitObject?, double> effortOf;
        private readonly bool countStrayPresses;
        private readonly Func<TAction, double, bool> isForSomething;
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
        /// How long before play resumes a press already counts. People time the note sitting on the line by how long the pause usually is,
        /// and a press a moment too early used to be swallowed, which missed that note. It's judged at the time the rewind landed on.
        /// </summary>
        private const double early_press_window = 150;

        private bool nudged;

        private double lagBehind;
        private int animationFrames;
        private double shownTarget;
        private double lastShown = double.NaN;
        private double biggestStep;
        private double biggestStepAt;

        private void noteShownStep(double shown)
        {
            if (!double.IsNaN(lastShown) && Math.Abs(shown - lastShown) > biggestStep)
            {
                biggestStep = Math.Abs(shown - lastShown);
                biggestStepAt = Math.Clamp(elapsed / animationLength, 0, 1);
            }

            lastShown = shown;
        }

        /// <summary>
        /// A press waiting to see whether it hit anything, checked once the input it came with has been handled.
        /// </summary>
        private (int? lane, double time, long frame)? pendingPress;

        private long frame;

        [Resolved]
        private GameplayClockContainer gameplayClock { get; set; } = null!;

        private Phase phase = Phase.Idle;
        private readonly Action rewound;

        /// <summary>
        /// Tells the mod its <see cref="ModRewind.TopSpeed"/>.
        /// </summary>
        private readonly Action<double?> topSpeedChanged;

        private double? topSpeed;

        [Resolved]
        private ScoreProcessor? scoreProcessor { get; set; }

        private readonly List<double> landings = new List<double>();
        private double fromTime;
        private double toTime;

        /// <summary>
        /// Objects from here on are played again. The music can start a bit earlier, at <see cref="toTime"/>.
        /// </summary>
        private double landing;

        /// <summary>
        /// The first object to play after a rewind, until it's over.
        /// </summary>
        private HitObject? firstObject;

        /// <summary>
        /// Whether there's nothing left to do before <see cref="firstObject"/>.
        /// </summary>
        private bool startsWithTheFirst;
        private double elapsed;

        [Resolved]
        private Storage? storage { get; set; }

        [Resolved(CanBeNull = true)]
        private BeatmapManager? beatmaps { get; set; }

        /// <summary>
        /// Other maps the player has played which have a part of this one, or which this one is a part of, by their hash.
        /// </summary>
        private Dictionary<string, SharedNotes> sharedNotes = new Dictionary<string, SharedNotes>();

        private PracticeLog? practiceLog;

        private readonly StuckSpots? stuckSpots;
        private readonly BindableDouble speed;
        private readonly BindableDouble playedSpeed;

        private readonly Bindable<ModRewind.ComingBack> comesBack;

        /// <summary>
        /// Whether the map was played to its end and the score is done. Only the spots being come back to still rewind.
        /// </summary>
        private bool mapIsOver;

        /// <summary>
        /// Whether coming back to spots is over too, because there are no more or the player wanted to see the results.
        /// </summary>
        private bool resultsAreNext => mapIsOver && comesBack.Value == ModRewind.ComingBack.Nothing;

        /// <summary>
        /// How many spots to come back to there were, to tell the player how many are left.
        /// </summary>
        private int spotsToComeBackTo;

        /// <summary>
        /// Whether the rewind goes straight to where it lands instead of visibly back through the map, which is too far.
        /// </summary>
        private bool jumping;

        private bool jumped;
        private bool wasFrameStable;

        /// <summary>
        /// How long the screen takes to get covered before a jump.
        /// </summary>
        private const double jump_cover = 250;

        /// <summary>
        /// The least time to get ready in after a jump, as it's another place than where the player just was.
        /// </summary>
        private const double least_hold_after_jump = 1500;

        private double currentHold;

        /// <summary>
        /// How often the clock was put back to where it should wait during this pause.
        /// </summary>
        private int corrections;

        private const int most_corrections = 10;

        /// <summary>
        /// How much of the pause is left at least when the first note takes long to come.
        /// </summary>
        private const double least_hold = 2 / 3d;

        /// <summary>
        /// Works out how long to hold. Null for a replay, which never rewinds.
        /// </summary>
        private GetReadyPause? pause;

        /// <summary>
        /// How many notes between misses to speed the map up to, or null to never speed it up.
        /// </summary>
        private readonly int? notesBetweenMisses;

        /// <summary>
        /// How many there should be on this map.
        /// </summary>
        private int? between;


        private MeasuredMapSpeed? mapSpeed;

        /// <summary>
        /// What was learnt in an earlier play and is come back to for the first time in this one.
        /// </summary>
        private readonly List<(string map, double start, double end, double speed, bool slower)> firstReturns = new List<(string map, double start, double end, double speed, bool slower)>();

        /// <summary>
        /// Tells the misses that are down to the rewind before them, and not to the speed.
        /// </summary>
        private readonly FirstNote firstNote;

        private readonly HashSet<HitObject> topLevelObjects;

        /// <summary>
        /// What counts as a note when it's hit. The start of something that's only held is all there is to it, and notes after it can be over before it ends.
        /// </summary>
        private readonly HashSet<HitObject> notes;

        /// <summary>
        /// The notes and everything else that's judged where one begins, like the first circle of a slider.
        /// </summary>
        private readonly HashSet<HitObject> beginnings;

        private readonly double mapStart;

        /// <summary>
        /// What there is to play. The playfield of some modes also has bar lines, which are never judged, so waiting for those never ended.
        /// </summary>
        private IEnumerable<HitObjectLifetimeEntry> playedEntries => drawableRuleset.Playfield.TopLevelEntries.Where(e => topLevelObjects.Contains(e.HitObject));

        private double currentSpeed => stuckSpots?.Repeating == true && !resultsAreNext ? stuckSpots.Speed : mapSpeed?.Speed ?? 1;

        /// <summary>
        /// For limits meant in real time, faster and slower alike (see <see cref="ModRewind.PlayedSpeed"/>).
        /// </summary>
        private double realTime => playedSpeed.Value;

        private static readonly Color4 rewind_colour = Color4Extensions.FromHex("3d7cff");
        private static readonly Color4 clean_pass_colour = Color4Extensions.FromHex("3dff8a");

        private Box tint = null!;
        private Box flash = null!;
        private CircularContainer marker = null!;

        /// <summary>
        /// What went wrong the last time (2026-12-21: "show me what I did wrong"): the note's place, a dot where the cursor or the press was, and the line between. One at most.
        /// </summary>
        private Container<MissMarkDisplay> missMarks = null!;
        private MissMarkDisplay? missMark => missMarks.FirstOrDefault();
        private double markShownAt;

        /// <summary>
        /// The mark for the miss that's being rewound now, and when its note is.
        /// </summary>
        private (MissMark mark, double noteTime, LeadUp? lead)? missedBy;

        /// <summary>
        /// The mark of the mistake it went back for, until it shows.
        /// </summary>
        private (MissMark mark, double noteTime, LeadUp? lead)? markToShow;

        /// <summary>
        /// Whether notes go somewhere else once it has gone back. Nothing shows where they were by then: it would draw the eye, and the hand, to where nothing will be
        /// (2026-12-25: "it shows for a second the old starting position after a rewind and the old position of the mistakes markers").
        /// </summary>
        private bool notesMove => MoveNotes != null;

        /// <summary>
        /// How long the notes take to go out of sight and to show up again somewhere else.
        /// </summary>
        private const double notes_fade = 150;

        private float notesShown = 1;

        private void showNotes(float alpha)
        {
            if (notesShown == alpha)
                return;

            notesShown = alpha;
            drawableRuleset.Playfield.ShowNotes(alpha);
        }

        private void fadeNotes()
        {
            float change = (float)(Math.Abs(Time.Elapsed) / notes_fade);
            showNotes(notesMove && phase == Phase.Rewinding ? Math.Max(0, notesShown - change) : Math.Min(1, notesShown + change));
        }

        /// <summary>
        /// Shows where it starts again and what went wrong.
        /// </summary>
        private void showStartAndMark()
        {
            if (marksTheFirst)
                marker.FadeTo(1, 100).ScaleTo(jumping ? 1 : 3).ScaleTo(1, animationLength, Easing.OutQuint);

            if (markToShow is { } shown)
            {
                missMarks.Add(new MissMarkDisplay(shown.mark, shown.noteTime, shown.lead, drawableRuleset.Causes));
                markedNotes = playedEntries.Where(e => Math.Abs(e.HitObject.StartTime - shown.noteTime) < 1).ToArray();
                notesBefore = shown.lead == null ? Array.Empty<HitObjectLifetimeEntry>() : playedEntries.Where(e => shown.lead.Notes.Any(n => n.note == e.HitObject || e.HitObject.NestedHitObjects.Contains(n.note))).ToArray();
            }

            markToShow = null;
        }

        /// <summary>
        /// The notes at the time of the mark that shows. Once they're all played it's about nothing that can still be seen.
        /// </summary>
        private HitObjectLifetimeEntry[] markedNotes = Array.Empty<HitObjectLifetimeEntry>();

        /// <summary>
        /// Those that led up to it.
        /// </summary>
        private HitObjectLifetimeEntry[] notesBefore = Array.Empty<HitObjectLifetimeEntry>();

        /// <summary>
        /// Whether one of those was hit or missed since. The start and the end of a long one are on their own, and only have an entry while it can be seen.
        /// </summary>
        private bool wasPlayed(HitObject note) => notesBefore.Any(e => (e.HitObject == note || e.HitObject.NestedHitObjects.Contains(note))
                                                                       && (e.AllJudged || e.NestedEntries.Any(n => n.HitObject == note && n.AllJudged)));

        /// <summary>
        /// Whether it's on the way back now. For tests, as the next one.
        /// </summary>
        public bool GoingBack => phase == Phase.Rewinding;

        /// <summary>
        /// Where on the screen the ring around the first note to play is, if it shows.
        /// </summary>
        public Vector2? StartRingShown => marker.Alpha > 0 ? ToScreenSpace(marker.Position) : null;

        /// <summary>
        /// Where the last rewind landed: what's played since then is one try.
        /// </summary>
        private double passFrom = double.NegativeInfinity;

        /// <summary>
        /// How each note, by its time and lane, was missed the last time in this play, and how many times in a row like that. Without which wrong key it was once the notes went somewhere else.
        /// </summary>
        private readonly Dictionary<(double time, int? lane), (string? says, int? wrongBy, int times)> mistakes = new Dictionary<(double time, int? lane), (string? says, int? wrongBy, int times)>();

        /// <summary>
        /// The last notes that were hit, and by how much each was off.
        /// </summary>
        private readonly List<(HitObject note, double offBy)> notesHit = new List<(HitObject note, double offBy)>();

        /// <summary>
        /// Where the cursor or the catcher was lately, in the playfield's units.
        /// </summary>
        private readonly List<(double time, Vector2 at)> way = new List<(double time, Vector2 at)>();

        /// <summary>
        /// How much of <see cref="way"/> is kept, in the song's milliseconds: enough for a few notes of anything that's missed for being fast.
        /// </summary>
        private const double way_kept = 4000;

        /// <summary>
        /// When the cursor usually leaves a note for the next one.
        /// </summary>
        private readonly HandLeaving leaving = new HandLeaving();

        /// <summary>
        /// The furthest point gone back from in this section. The mark stays until all up to there is played.
        /// </summary>
        private double sectionEnd = double.NegativeInfinity;
        private OsuSpriteText reasonText = null!;
        private OsuSpriteText partText = null!;

        public RewindOverlay(DrawableRuleset<TObject> drawableRuleset, Func<JudgementResult, bool> shouldRewind, Func<JudgementResult, bool>? isSlip, Func<TAction, bool> ignoreDuringRewind,
                             Func<bool> letPressThrough, Action settled, Func<double, double, IEnumerable<double>, double> findLanding, Func<HitObject, bool> isOnlyHeld, double animationLength, double holdLength,
                             Func<TAction, int?> laneOfAction, Func<HitObject, int?> laneOfObject, Func<HitObject, (Vector2 centre, float radius)?> placeOf,
                             Func<HitObject, HitObject?, double> effortOf, bool countStrayPresses, Func<TAction, double, bool> isForSomething, bool countHeldKeys,
                             double normalNoteHoldLimit, Action rewound, Action<double?> topSpeedChanged, StuckSpots? stuckSpots, RunUpChoice? runUps, Bindable<ModRewind.ComingBack> comesBack,
                             BindableDouble speed, BindableDouble playedSpeed, int? notesBetweenMisses, Func<JudgementResult, ModRewind.BrokenRule?>? ruleBroken = null)
        {
            this.ruleBroken = ruleBroken;
            this.comesBack = comesBack;
            currentHold = holdLength;
            this.notesBetweenMisses = notesBetweenMisses;
            topLevelObjects = drawableRuleset.Objects.ToHashSet<HitObject>();
            notes = topLevelObjects.Select(o => isOnlyHeld(o) && o.NestedHitObjects.Count > 0 ? o.NestedHitObjects[0] : o).ToHashSet();
            beginnings = topLevelObjects.SelectMany(o => o.NestedHitObjects.Where(n => n.StartTime == o.StartTime).Prepend(o)).ToHashSet();
            // In a part chosen for the player's timing, a hit that isn't the best rewinds as a miss does, and it's never only a slip that plays on (see ModRewind.MissesTheBest).
            // The same in a foundation, and where a hit has to be accurate.
            this.isSlip = isSlip == null ? null : r => !ModRewind.MissesTheBest(drawableRuleset.Beatmap, r) && !failsFoundation(r) && !notAccurate(r) && !lateAgain(r) && isSlip(r);
            slips = isSlip == null ? null : new Slips(topLevelObjects.Select(o => o.StartTime));
            firstNote = new FirstNote(topLevelObjects, stuckSpots?.RewindsBeforeSlowing ?? int.MaxValue);
            mapStart = topLevelObjects.Select(o => o.StartTime).DefaultIfEmpty(double.PositiveInfinity).Min();
            this.rewound = rewound;
            this.topSpeedChanged = topSpeedChanged;
            this.stuckSpots = stuckSpots;
            this.runUps = runUps;
            this.speed = speed;
            this.playedSpeed = playedSpeed;
            this.drawableRuleset = drawableRuleset;
            this.shouldRewind = r => shouldRewind(r) || ModRewind.MissesTheBest(drawableRuleset.Beatmap, r) || failsFoundation(r) || notAccurate(r) || lateAgain(r);
            isOnlyForSS = r => (failsFoundation(r) || notAccurate(r) || lateAgain(r)) && !shouldRewind(r);
            this.ignoreDuringRewind = ignoreDuringRewind;
            this.letPressThrough = letPressThrough;
            this.settled = settled;
            this.findLanding = findLanding;
            this.isOnlyHeld = isOnlyHeld;
            this.animationLength = animationLength;
            this.holdLength = holdLength;
            this.laneOfAction = laneOfAction;
            this.laneOfObject = laneOfObject;
            this.placeOf = placeOf;
            this.effortOf = effortOf;
            this.countStrayPresses = countStrayPresses;
            this.isForSomething = isForSomething;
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
                marker = new CircularContainer
                {
                    Origin = Anchor.Centre,
                    Masking = true,
                    BorderThickness = 6,
                    BorderColour = Color4.White,
                    Alpha = 0,
                    Child = new Box
                    {
                        RelativeSizeAxes = Axes.Both,
                        Alpha = 0,
                        AlwaysPresent = true,
                    },
                },
                missMarks = new Container<MissMarkDisplay>
                {
                    RelativeSizeAxes = Axes.Both,
                },
                reasonText = new OsuSpriteText
                {
                    Anchor = Anchor.Centre,
                    Origin = Anchor.Centre,
                    Font = OsuFont.Default.With(size: 20, weight: FontWeight.SemiBold),
                    Alpha = 0,
                },
                partText = PartSign.CreateText(),
                flash = new Box
                {
                    RelativeSizeAxes = Axes.Both,
                    Colour = Color4.White,
                    Alpha = 0,
                },
            };

            if (drawableRuleset.HasReplayLoaded.Value)
                return;

            string ruleset = drawableRuleset.Ruleset.ShortName;
            var everything = storage == null ? Array.Empty<string>() : PracticeHistory.AllLines(storage);
            var playLines = new Lazy<List<string>>(() => everything.Where(l => l.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal)).ToList());

            pause = new GetReadyPause(drawableRuleset.Objects.Select(o => o.StartTime), holdLength, PracticeHistory.LastPause(everything, ruleset));

            if (runUps != null)
            {
                PracticeHistory.LearnRunUps(everything, ruleset, drawableRuleset.Mods.OfType<ModRewind>().FirstOrDefault()?.Acronym, runUps);
                Logger.Log($"[run-up] {runUps.Description}");
            }

            if (stuckSpots?.CleanPassChoice is CleanPassChoice cleanPasses)
            {
                PracticeHistory.LearnCleanPasses(everything, ruleset, drawableRuleset.Mods.OfType<ModRewind>().FirstOrDefault()?.Acronym, cleanPasses);
                Logger.Log($"[clean passes] {cleanPasses.Description}");
            }

            if (stuckSpots != null && storage != null)
            {
                lateLead = LateLead.Of(PracticeSpots.NotesOf(storage, ruleset));
                Logger.Log($"[late] {lateLead.Says}");
            }

            if (notesBetweenMisses == null || storage == null)
                return;

            string map = drawableRuleset.Beatmap.BeatmapInfo.MD5Hash;
            string[] mods = drawableRuleset.Mods.Select(m => m.Acronym).ToArray();

            var parts = drawableRuleset.Beatmap.PracticeParts;
            var speedLines = PracticeHistory.SpeedLinesOf(everything, ruleset);

            // Shapes of notes the player misses whatever the speed: slowing down for them doesn't help (ShapeCatalog.IsMissedAtAnySpeed).
            var catalog = PracticeSpots.CATALOGS.TryGetValue(ruleset, out var learnt) ? learnt.catalog : null;
            var playedAtAnySpeed = atAnySpeedIn(drawableRuleset.Beatmap, true);

            Func<double, bool> atAnySpeedIn(IBeatmap beatmap, bool log = false)
            {
                if (catalog == null || catalog.Gain <= 0)
                    return _ => false;

                var shapes = ShapeCatalog.Of(beatmap, drawableRuleset.Ruleset.RulesetInfo.OnlineID);
                var times = shapes.Where(n => catalog.IsMissedAtAnySpeed(n.Value)).Select(n => Math.Round(n.Key)).ToHashSet();

                if (log && times.Count > 0)
                    Logger.Log($"[start] missed at any speed: {times.Count} of {shapes.Count} notes, by their shapes; not slower there");

                return time => times.Contains(Math.Round(time));
            }
            var record = PracticeHistory.LinesOf(everything, parts.Select(p => p.Map).Append(map).Distinct().ToArray());

            if (parts.Count == 0)
            {
                sharedNotes = findSharedNotes(everything, map, drawableRuleset.Beatmap.Metadata, ruleset, mods);
                record = PracticeHistory.LinesOf(everything, sharedNotes.Keys.Append(map).ToArray());
                mapSpeed = speedOf(map, MeasuredMapSpeed.NotesOf(drawableRuleset.Objects, effortOf), record, sharedNotes, playedAtAnySpeed, byMapOf(drawableRuleset.Objects));
                between = mapSpeed.NotesPerMiss;
            }
            else
            {
                between = betweenMisses(drawableRuleset.Objects.Select(o => o.StartTime).Distinct().Order().ToArray());
                mapSpeed = new PracticeMapSpeed(drawableRuleset.Objects.ToList<HitObject>(), between.Value, parts, speedOfSource, effortOf, playedAtAnySpeed);
            }

            Func<double, double>? byMapOf(IEnumerable<HitObject> objects) => drawableRuleset.Mods.OfType<ModRewind>().FirstOrDefault()?.HardnessByMap(objects);

            int betweenMisses(IReadOnlyList<double> starts) => MeasuredMapSpeed.NotesBetweenMisses(starts, notesBetweenMisses.Value, animationLength + holdLength + RunUp.LEAST_LEAD);

            MeasuredMapSpeed speedOf(string hash, IReadOnlyList<(double time, double effort)> notes, IReadOnlyList<string> lines, IReadOnlyDictionary<string, SharedNotes> shared,
                                     Func<double, bool> notesAtAnySpeed, Func<double, double>? byMap = null)
            {
                int perMiss = betweenMisses(notes.Select(n => n.time).ToArray());
                var earlier = PracticeHistory.LastPlays(lines, hash, ruleset, mods, shared);
                double? expected = null;

                var result = new MeasuredMapSpeed(notes, perMiss, PracticeHistory.LastKeptUp(lines, hash, ruleset, mods, perMiss), earlier, effort =>
                    expected = drawableRuleset.Mods.OfType<ModRewind>().FirstOrDefault()?.Acronym is string mod
                        ? PracticeHistory.ExpectedSpeed(speedLines, ruleset, mod, effort, ModUtils.CalculateRateWithMods(drawableRuleset.Mods), perMiss)
                        : null, atAnySpeed: notesAtAnySpeed, hardnessByMap: byMap,
                    timing: new SteadyTiming(PracticeHistory.TimingOf(lines, ruleset, hash), PracticeHistory.TimingOf(speedLines, ruleset)))
                {
                    // The parts of a Practice map are there to be practised at the speed of the rest of their maps.
                    NoSlowerAtHardNotes = parts.Count > 0,
                    Returns = returnsTo(hash, lines, shared),
                };

                Logger.Log($"[start] a miss in {perMiss} notes, {result.Estimate:P0} by {earlier.Count} earlier plays, {earlier.Count(p => p.OtherMods)} of them with other mods"
                           + (expected == null ? string.Empty : $", {expected.Value:P0} by other maps"));

                return result;
            }

            // What was learnt in an earlier play and is come back to for the first time: half of it at the speed it was learnt at.
            IReadOnlyList<(double start, double end, double speed)> returnsTo(string hash, IReadOnlyList<string> lines, IReadOnlyDictionary<string, SharedNotes> shared)
            {
                if (stuckSpots == null)
                    return Array.Empty<(double, double, double)>();

                var here = PracticeHistory.FirstReturns(lines, hash, ruleset, mods, shared)
                                          .Where(s => parts.Count == 0 || parts.Any(p => p.Map == hash && s.start <= p.End && s.end >= p.Start))
                                          .Select(s => (map: hash, s.start, s.end, s.speed, slower: PracticeHalves.Has("return", hash, s.start))).ToList();

                firstReturns.AddRange(here);

                if (here.Count > 0)
                    Logger.Log("[return] learnt in an earlier play: " + string.Join(", ", here.Select(s => $"{s.start:N0}-{s.end:N0} at {s.speed:P0}" + (s.slower ? ", no faster now" : string.Empty))));

                return here.Where(s => s.slower).Select(s => (s.start, s.end, s.speed)).ToList();
            }

            // The whole map the parts are from, as the player's speed on it comes from all they've played of it, and how hard a part is depends on the rest.
            MeasuredMapSpeed speedOfSource(string hash)
            {
                try
                {
                    // A map never played, nor any other version of its song, says no more about the player's speed than its parts do, and opening each takes long
                    // (2026-12-18: 12 s for the 42 maps of an endless Practice map).
                    if (beatmaps?.QueryBeatmap(b => b.MD5Hash == hash) is BeatmapInfo info
                        && playLines.Value.Any(l => l.Contains(hash, StringComparison.Ordinal) || l.Contains(info.Metadata.Title, StringComparison.Ordinal)))
                    {
                        // Its own copies, as some mods keep what they did to a map.
                        var playable = beatmaps.GetWorkingBeatmap(info).GetPlayableBeatmap(drawableRuleset.Ruleset.RulesetInfo, drawableRuleset.Mods.Select(m => m.DeepClone()).ToArray());
                        var shared = findSharedNotes(everything, hash, info.Metadata, ruleset, mods);

                        Logger.Log($"[start] {info.Metadata.Title} [{info.DifficultyName}]:");
                        return speedOf(hash, MeasuredMapSpeed.NotesOf(playable.HitObjects, effortOf), shared.Count == 0 ? record : PracticeHistory.LinesOf(everything, shared.Keys.Append(hash).ToArray()), shared,
                            atAnySpeedIn(playable), byMapOf(playable.HitObjects));
                    }
                }
                catch (Exception e)
                {
                    Logger.Log($"Couldn't open the map of a part: {e.Message}");
                }

                // It isn't there any more, so all there is to go by are its parts.
                var notes = MeasuredMapSpeed.NotesOf(drawableRuleset.Objects, effortOf)
                                            .Select(n => (n, part: parts.PartAt(n.time)!)).Where(n => n.part.Map == hash).Select(n => (time: n.n.time - n.part.Shift, n.n.effort))
                                            .GroupBy(n => Math.Round(n.time)).Select(g => g.First()).OrderBy(n => n.time).ToArray();

                return speedOf(hash, notes, record, new Dictionary<string, SharedNotes>(), time => playedAtAnySpeed(time + parts.First(p => p.Map == hash).Shift));
            }

            if (stuckSpots != null)
            {
                var unfinished = PracticeHistory.UnfinishedSpots(record, map, ruleset, mods, sharedNotes, parts);

                stuckSpots.IsHardPlace = mapSpeed.IsHardPlace;
                stuckSpots.IsMissedAtAnySpeed = playedAtAnySpeed;
                stuckSpots.IsUnfinishedPlace = time => unfinished.Any(s => time >= s.start && time <= s.end);
                stuckSpots.IsForLater = new SpotWays(PracticeHistory.SpotsOf(record, map, ruleset, mods, sharedNotes, parts)).ComesBackLater;

                // What comes after a foundation is built on it, so it's done before that.
                var comesBackLater = stuckSpots.IsForLater;
                stuckSpots.IsForLater = (start, end) => drawableRuleset.Beatmap.PracticeParts.PartAt(start)?.Foundation != true && comesBackLater(start, end);

                if (unfinished.Count > 0)
                    Logger.Log("[later] still to learn from the last play: " + string.Join(", ", unfinished.Select(s => $"{s.start:N0}-{s.end:N0}")));
            }

            if (mapSpeed.SlowsDownAt.Any())
                Logger.Log("[hard] slower by earlier plays: " + string.Join(", ", mapSpeed.SlowsDownAt.Select(p => $"{p.start:N0}-{p.end:N0} {p.share:P0}")));
        }

        private Dictionary<string, SharedNotes> findSharedNotes(IReadOnlyList<string> lines, string map, IBeatmapMetadataInfo metadata, string ruleset, string[] mods)
        {
            var result = new Dictionary<string, SharedNotes>();

            try
            {
                var others = PracticeHistory.OtherMapsOf(lines, map, $"{metadata.Artist} - {metadata.Title}", ruleset, mods);

                // Both as they were made. The one being played already has its mods applied, like Random, which moves everything.
                if (others.Count == 0 || beatmaps?.QueryBeatmap(b => b.MD5Hash == map) is not BeatmapInfo info)
                    return result;

                var here = beatmaps.GetWorkingBeatmap(info).Beatmap;

                foreach (string other in others)
                {
                    if (beatmaps.QueryBeatmap(b => b.MD5Hash == other) is not BeatmapInfo otherInfo)
                        continue;

                    var sections = SharedNotes.SectionsOf(here, beatmaps.GetWorkingBeatmap(otherInfo).Beatmap);

                    if (sections.Count == 0)
                        continue;

                    result[other] = new SharedNotes(sections);
                    Logger.Log($"[shared] with [{otherInfo.DifficultyName}]: " + string.Join(", ", sections.Select(p => $"{p.start:N0}-{p.end:N0}")));
                }
            }
            catch (Exception e)
            {
                Logger.Log($"Couldn't compare with the other maps of the song: {e.Message}");
            }

            return result;
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            comesBack.BindValueChanged(e =>
            {
                // The player wants to see the results now.
                if (e.NewValue == ModRewind.ComingBack.Nothing && mapIsOver && phase != Phase.Idle)
                {
                    stopJumping();
                    release();
                    updateSpeed();
                }
            });
        }

        /// <summary>
        /// How long it takes the music to get halfway to another speed, in real milliseconds.
        /// </summary>
        private const double glide_half_time = 100;

        /// <summary>
        /// Takes the music to the speed the map should be at. After a rewind that's right away, as nothing moves until the player can start.
        /// </summary>
        private void glide()
        {
            bool playing = phase == Phase.Idle && !gameplayClock.IsPaused.Value && drawableRuleset.FrameStableClock.CurrentTime > mapStart;

            playedSpeed.Value = playing && Math.Abs(playedSpeed.Value - speed.Value) > 0.0005
                ? Interpolation.DampContinuously(playedSpeed.Value, speed.Value, glide_half_time, Math.Min(Time.Elapsed, 100))
                : speed.Value;
        }

        /// <summary>
        /// The speed changes a tiny bit with every note. The record only needs a line once it's changed by this much.
        /// </summary>
        private const double least_recorded = 0.002;

        private double recordedSpeed;

        /// <summary>
        /// Changes the speed if it should be another one now.
        /// </summary>
        private void updateSpeed()
        {
            if (stuckSpots == null || speed.Value == currentSpeed)
                return;

            // Not shown anywhere: it was distracting while playing, and in the way of the miss marks after a rewind.
            speed.Value = currentSpeed;

            // Gameplay stops updating as soon as the results show.
            if (resultsAreNext)
                playedSpeed.Value = speed.Value;

            if (stuckSpots.Repeating || mapSpeed == null || mapIsOver || practiceLog == null || Math.Abs(speed.Value - recordedSpeed) < least_recorded)
                return;

            recordedSpeed = speed.Value;
            practiceLog.SpeedChanged(drawableRuleset.FrameStableClock.CurrentTime, speed.Value);
        }

        public void OnNewResult(JudgementResult result)
        {
            bool firstTry = false;

            // Told now, from the presses up to this moment (see MissCauses). Only misses have one in the record of first tries.
            // A hit that isn't the best in a part for timing (MissesTheBest) is missed for its timing.
            string? cause = result.IsHit ? ModRewind.MissesTheBest(drawableRuleset.Beatmap, result) ? "timing" : null : drawableRuleset.CauseOf(result);
            MissMark? mark = markOf(result, cause);

            if (!mapIsOver && !drawableRuleset.HasReplayLoaded.Value && storage != null)
            {
                if (practiceLog == null)
                {
                    practiceLog = new PracticeLog(storage, drawableRuleset.Beatmap, drawableRuleset.Ruleset, drawableRuleset.Mods, mapSpeed != null, between, HidesParts) { Hold = pause?.Length, NeedsSS = stuckSpots != null };

                    // The map may have started faster or slower than normal.
                    if (speed.Value != 1)
                        practiceLog.SpeedChanged(drawableRuleset.Objects.Min(o => o.StartTime), speed.Value);

                    if (mapSpeed != null)
                    {
                        practiceLog.Shares(sharedNotes);
                        practiceLog.SlowsDownAt(mapSpeed.SlowsDownAt);
                        practiceLog.Returns(firstReturns);
                        practiceLog.Demands(mapSpeed.Demands, mapSpeed.Effort, ModUtils.CalculateRateWithMods(drawableRuleset.Mods));
                    }
                }

                firstTry = practiceLog.Tried(result, speed.Value, stuckSpots?.Repeating == true, cause, drawableRuleset.Causes?.OffBy(result));

                if (firstTry && HitEventExtensions.AffectsUnstableRate(result.HitObject, result.Type))
                    mapSpeed?.Timed(result.HitObject.StartTime, result.TimeOffset / speed.Value);
            }

            // Anything judged in the lane of a press means the press was for something.
            if (pendingPress is { lane: int pressed } && laneOfObject(result.HitObject) == pressed)
                pendingPress = null;

            if (phase != Phase.Idle || drawableRuleset.HasReplayLoaded.Value)
                return;

            if (result.IsHit && HitEventExtensions.AffectsUnstableRate(result.HitObject, result.Type))
            {
                notesHit.RemoveAll(n => n.note == result.HitObject);
                notesHit.Add((result.HitObject, result.TimeOffset));

                if (leftBefore(result.HitObject.StartTime) is var (before, share, _))
                    leaving.Hit(before.GetEndTime() > before.StartTime, share);

                if (notesHit.Count > 50)
                    notesHit.RemoveRange(0, 25);
            }

            if (!shouldRewind(result))
            {
                if (result.IsHit)
                    accuratePass.Hit(result.HitObject.StartTime, stuckSpots?.Repeating == true);

                if (mapIsOver)
                    return;

                if (stuckSpots?.Repeating != true)
                {
                    if (notes.Contains(result.HitObject))
                        mapSpeed?.Hit(result.HitObject.StartTime);
                }

                updateTopSpeed();
                return;
            }

            var rule = ruleBroken?.Invoke(result);
            int? lane = laneOfObject(result.HitObject);

            // Every note was hit, so without this nothing says why it goes back (2026-12-23: "dose it have some mistake indicator for multiple key press at a same time miss for mania ?").
            if (mark == null && rule is ModRewind.BrokenRule broken && drawableRuleset.MarkOf(broken.Press) is MissMark ofPress)
            {
                mark = ofPress with { Together = broken.Together, NoteTime = broken.Press.HitObject.StartTime };
                lane = laneOfObject(broken.Press.HitObject);
            }

            // A hit that isn't good enough for the mod.
            cause ??= drawableRuleset.CauseOf(result);
            mark ??= markOf(result, cause);

            // "Too early" alone looked like a miss, on a note that was hit (2026-12-24: "make visual inticators for SS that say not pressed perfectly or something").
            if (result.IsHit && rule == null)
            {
                bool onlyNotAccurate = notAccurate(result) && isOnlyForSS(result);
                bool onlyLateAgain = !onlyNotAccurate && !failsFoundation(result) && lateAgain(result) && isOnlyForSS(result);

                // It was hit, and says what for it has to be sooner.
                mark = mark is not MissMark hit ? null
                    : onlyLateAgain ? hit with { Reason = "too late for the next one" }
                    : hit with { NotPerfect = !onlyNotAccurate, NotAccurate = onlyNotAccurate };
            }

            string what = $"{result.Type} on {describe(result.HitObject)}, judged at {result.TimeAbsolute:N0} ({result.TimeOffset:+0;-0;0} ms)";

            // Every mistake has a reason to show, so this says which one was forgotten.
            if (mark?.Says == null)
                Logger.Log($"[mark] nothing to say about {what}: {cause}");

            bool onlyForSS = isOnlyForSS(result);
            bool afterMiss = onlyForSS && notAccurate(result) && drawableRuleset.Beatmap.PracticeParts.PartAt(result.HitObject.StartTime)?.AccurateAfterMiss == true;

            rewindFor(result.HitObject.StartTime, what, firstTry, isSlip?.Invoke(result) == true, beginnings.Contains(result.HitObject), cause, rule != null, mark, lane, onlyForSS, afterMiss);
        }

        /// <summary>
        /// Sees whether a note was missed because the one before was late.
        /// </summary>
        private void followLateLead(double missed)
        {
            if (lateLead?.LateFrom == null)
                return;

            double before = drawableRuleset.Objects.Select(o => o.StartTime).Where(t => t < missed - 1).DefaultIfEmpty(double.NaN).Max();
            // Only if it was played this time.
            var hits = notesHit.Where(n => Math.Abs(n.note.StartTime - before) < 1 && n.note.StartTime >= landing - 1).Select(n => n.offBy).ToArray();

            if (lateLead.NoteMissed(missed, hits.Length == 0 ? null : (before, hits.Max()), speed.Value, isStrict) && lateLead.Now is var (late, next, strict))
            {
                Logger.Log($"[late] {next:N0} missed after a late {late:N0}" + (strict ? ", which may not be late again" : string.Empty));
                practiceLog?.LateBefore(late, next, strict);
            }

            bool isStrict(double time)
            {
                var part = drawableRuleset.Beatmap.PracticeParts.PartAt(time);
                return PracticeHalves.Has("late", part?.Map ?? drawableRuleset.Beatmap.BeatmapInfo.MD5Hash, time - (part?.Shift ?? 0));
            }
        }

        private MissMark? markOf(JudgementResult result, string? cause)
            => cause == null ? null : drawableRuleset.MarkOf(result) ?? (cause == MissCauses.NONE ? drawableRuleset.Causes?.MarkOfNotPressed(result) : null);

        /// <summary>
        /// Keeps the score at what it's worth for how fast the map was played. This comes before the result itself is counted, so the score ends up right with the last note too.
        /// </summary>
        private void updateTopSpeed()
        {
            // Without following the player, the map itself always plays at normal speed.
            double? fastest = stuckSpots == null ? null : mapSpeed == null ? 1 : mapSpeed.FastestPlayed;

            if (fastest != null)
                fastest = Math.Round(fastest.Value, 2);

            if (fastest == topSpeed)
                return;

            topSpeed = fastest;
            topSpeedChanged(topSpeed);
            scoreProcessor?.RefreshScoreMultiplier();
        }

        private string describe(HitObject hitObject)
            => $"{hitObject.GetType().Name} at {hitObject.StartTime:N0}" + (laneOfObject(hitObject) is int lane ? $" in column {lane + 1}" : string.Empty);

        /// <param name="missedTime">The time of what was missed.</param>
        /// <param name="reason">Why, written to the game's log so a rewind in play can be explained afterwards.</param>
        /// <param name="firstTry">Whether this was the first try at it in this play.</param>
        /// <param name="slip">Whether every note was hit, so it only rewinds if it happens again.</param>
        /// <param name="isBeginning">Whether it's a note, or where a long one begins, and not something on the way or a press for nothing.</param>
        /// <param name="cause">Why it went wrong, for the record (see <see cref="MissCauses"/>).</param>
        /// <param name="byRule">Whether it was for a rule about how keys are pressed, not a note missed: it rewinds the same, but the speed stays (see <see cref="ModRewind.BrokeARule"/>).</param>
        /// <param name="forSS">Whether it was hit well enough for anywhere but a foundation. The spot gets slower as for a miss, but it says nothing about how fast the player is.</param>
        /// <param name="afterMiss">Whether it's only that the pass which gets them past what they missed wasn't accurate enough (<see cref="AccuratePass"/>). It's played again as it was, and nothing gets slower.</param>
        private void rewindFor(double missedTime, string reason, bool firstTry, bool slip, bool isBeginning = false, string? cause = null, bool byRule = false, MissMark? mark = null, int? lane = null, bool forSS = false,
                               bool afterMiss = false)
        {
            if (mapIsOver && (stuckSpots?.Repeating != true || resultsAreNext))
                return;

            fromTime = gameplayClock.CurrentTime;
            double noteTime = inItsPart(missedTime);

            // The rest of a long note goes wrong where it's let go of. But a note that's clicked too early is still that note, not something between it and the one before.
            missedTime = isBeginning ? noteTime : inItsPart(Math.Min(missedTime, fromTime));

            bool wasRepeating = stuckSpots?.Repeating == true;

            if (!slip)
                slips?.Missed(missedTime);
            else if (slips?.IsAgain(missedTime, wasRepeating ? stuckSpots!.Spot.start : findLanding(missedTime, currentSpeed, Array.Empty<double>())) == false)
            {
                // It says as much about the player's speed, also if there's nothing to practise. Not a rule about how keys are pressed.
                if (!wasRepeating && !byRule)
                    mapSpeed?.Missed(missedTime, false);

                Logger.Log($"[slip] {fromTime:N0}: {reason}, playing on");
                practiceLog?.Slipped(fromTime, missedTime, speed.Value, firstTry, wasRepeating, cause, byRule);
                updateTopSpeed();
                return;
            }

            bool onlyFirstNote = firstNote.Missed(noteTime);

            if (afterMiss)
                accuratePass.TooFarOff();
            else if (!forSS && !byRule && !onlyFirstNote)
                accuratePass.Missed(Math.Max(missedTime, noteTime));

            // Not when it's only for something that was hit: that says nothing about what the next one is missed for.
            if (isBeginning && !byRule && !forSS && !onlyFirstNote)
                followLateLead(noteTime);

            // A spot goes slower than the map and back up to the map's speed, whether that's 80% or 140%.
            // A rule about how keys are pressed is practised again at the same speed: slowing down doesn't help it.
            double? target = stuckSpots?.Missed(missedTime, speed.Value, mapSpeed?.SpeedFor(missedTime), fromTime, !onlyFirstNote && !byRule && !afterMiss);

            if (!wasRepeating && !onlyFirstNote && !byRule && !forSS)
                mapSpeed?.Missed(missedTime);

            if (target == null)
            {
                // Dropped into the middle of the map, the player only wasn't ready yet. It went back further for that, and each time again, so a few of those led seconds back. That didn't help either:
                // in the record they got past the note next time after 55% of those, and after 83% where it was the same place again (2026-12-25).
                if (onlyFirstNote && stuckSpots != null && landing < fromTime)
                    target = landing;
                else
                {
                    target = findLanding(missedTime, currentSpeed, landings);
                    target = stuckSpots?.NotIntoDone(target.Value, missedTime, currentSpeed) ?? target;
                }
            }

            // It can be clicked even earlier than that, and then the miss has to go all the same. The music goes back further anyway (see prepareLanding).
            if (missedTime > fromTime)
                target = Math.Min(target.Value, fromTime - 1);

            if (Math.Max(target.Value, gameplayClock.StartTime) >= fromTime)
                return;

            landing = Math.Max(target.Value, gameplayClock.StartTime);

            // What was hard enough to be repeated slowly isn't easier now that the map is faster again.
            if (stuckSpots?.Repeating == false && stuckSpots.DoneAt(landing) is double doneAt && doneAt < currentSpeed)
                mapSpeed?.Learnt(doneAt);

            landings.Add(landing);
            ModRewind.StartTimingPass(drawableRuleset.Beatmap, landing);
            stuckSpots?.Landed(landing);
            slips?.WentBack(fromTime, landing);
            firstNote.Landed(landing);
            int? aim = runUps?.ChosenFor(missedTime);
            Logger.Log($"[rewind] {fromTime:N0} -> {landing:N0}: {reason}" + (aim == null ? string.Empty : $", {aim} notes back") + (onlyFirstNote ? ", the first note after a rewind" : string.Empty) + (byRule ? ", the speed stays" : string.Empty) + (afterMiss ? ", has to be closer to go on" : forSS ? ", only an SS will do" : string.Empty) + (stuckSpots?.Repeating == true ? $", next pass at {stuckSpots.Description}" : mapSpeed != null ? $", {speed.Value:P0} -> {currentSpeed:P0}" : string.Empty));

            wentBack(firstNote.StartOf(noteTime));

            // The score is already saved by the time spots are come back to.
            if (!mapIsOver)
                rewound();

            double markedTime = mark?.NoteTime ?? noteTime;
            mark = toldMore(mark, markedTime, lane);
            practiceLog?.Rewound(fromTime, missedTime, landing, speed.Value, firstTry && !forSS, stuckSpots?.HalfCleanSpeed, wasRepeating, onlyFirstNote, aim, cause, byRule, mark, forSS);

            timesMissed = Math.Abs(markedTime - lastMissed) < 1 ? timesMissed + 1 : 1;
            lastMissed = markedTime;
            lastOffBy = mark is { Slider: false, Aim: { } aimed } && aimed.Kind != AimMiss.SIDE ? Math.Abs(aimed.Along) : null;

            var lead = leadUpTo(markedTime, mark);
            missedBy = mark is MissMark seen ? (seen, seen.NoteTime ?? markedTime, lead) : null;
            missMarks.Clear();

            if (lead != null)
                practiceLog?.LedUpTo(missedTime, speed.Value, cause, lead);

            sectionEnd = Math.Max(sectionEnd, Math.Max(fromTime, Math.Max(noteTime, markedTime)));

            if (stuckSpots?.Repeating == true && !wasRepeating)
                practiceLog?.Stuck(stuckSpots.Spot.start, stuckSpots.Spot.end, stuckSpots.Speed, stuckSpots.HalfCleanSpeed, stuckSpots.FullSpeed, stuckSpots.ForLater);

            // A wrong key can come just before the note it was for, and that was tried then. Not any note between them.
            rememberTried(drawableRuleset.Objects.Any(o => o.StartTime > noteTime + 1 && o.StartTime < markedTime - 1) ? noteTime : Math.Max(noteTime, markedTime));
            prepareLanding();
            tint.Colour = rewind_colour;
            beginRewind();
        }

        /// <summary>
        /// On a map made of parts, a key pressed between two of them is for the nearer one. Otherwise pressing it just before a part went back into the one before, which was played already.
        /// </summary>
        /// <param name="time">The time of what was missed, or of a press that wasn't for any note.</param>
        /// <returns>The first note of the next part, if it's for that one. Otherwise the same time.</returns>
        private double inItsPart(double time)
        {
            if (drawableRuleset.Beatmap.PracticeParts.Where(p => p.At - 1 > time).MinBy(p => p.At) is not PracticePart next)
                return time;

            double over = drawableRuleset.Objects.Where(o => o.StartTime < next.At - 1).Select(o => o.GetEndTime()).DefaultIfEmpty(double.NegativeInfinity).Max();

            return next.At - time < time - over ? next.At : time;
        }

        /// <summary>
        /// Goes back for another pass at a spot being repeated, once it's been played to its end without a miss. Not counted as a rewind.
        /// </summary>
        private void repeatStuckSpot()
        {
            if (stuckSpots?.Repeating != true || gameplayClock.IsPaused.Value || drawableRuleset.HasReplayLoaded.Value || resultsAreNext)
                return;

            double now = drawableRuleset.FrameStableClock.CurrentTime;

            // The last note can still be missed after the end of the spot, by not pressing it: that isn't a clean pass.
            if (now >= stuckSpots.Spot.end && now < stuckSpots.Spot.end + StuckSpots.FOLLOW_THROUGH
                                           && playedEntries.Any(e => e.HitObject.StartTime >= stuckSpots.Spot.start && canBeMissedBefore(e, stuckSpots.Spot.end)))
                return;

            fromTime = gameplayClock.CurrentTime;
            double? target = stuckSpots.Played(now);

            if (target == null && stuckSpots.Repeating)
                return;

            firstNote.Passed();
            wentBack(null);

            if (target == null)
            {
                accuratePass.Passed();
                lateLead?.Done();
                passed(null);

                if (mapIsOver)
                {
                    Logger.Log($"[later] {fromTime:N0}: " + (stuckSpots.WasLearnt ? "learnt" : "enough for now"));
                    practiceLog?.DoneComingBack(stuckSpots.Spot.start, stuckSpots.Spot.end, stuckSpots.WasLearnt);
                    return;
                }

                // The map goes on at the speed the spot was just played clean at, and is soon back at its own.
                mapSpeed?.Learnt(stuckSpots.WasLearnt ? stuckSpots.FullSpeed : speed.Value);

                if (stuckSpots.WasLearnt)
                    Logger.Log($"[slow] {fromTime:N0}: learnt, playing on");
                else
                {
                    Logger.Log($"[later] {fromTime:N0}: enough for now, playing on");
                    practiceLog?.Left(stuckSpots.Spot.start, stuckSpots.Spot.end);
                    comesBack.Value = ModRewind.ComingBack.AfterTheMap;
                }

                return;
            }

            landing = Math.Max(target.Value, gameplayClock.StartTime);
            slips?.WentBack(fromTime, landing);
            firstNote.Landed(landing);
            Logger.Log($"[slow] {fromTime:N0} -> {landing:N0}: clean, next pass at {stuckSpots.Description}");
            passed(landing);
            pendingPress = null;
            rememberTried(landing);
            prepareLanding();
            tint.Colour = clean_pass_colour;
            beginRewind();

            void passed(double? to) => practiceLog?.Passed(fromTime, to, speed.Value, to == null ? null : stuckSpots.Speed, to == null ? null : stuckSpots.HalfCleanSpeed, stuckSpots.CleanPassesSoFar,
                stuckSpots.ChanceWhenChosen == null ? null : stuckSpots.CleanPassesNeeded, stuckSpots.ChanceWhenChosen);
        }

        /// <summary>
        /// Whether anything of an object that's played by a time isn't judged yet.
        /// </summary>
        private static bool canBeMissedBefore(HitObjectLifetimeEntry entry, double end)
            => entry.HitObject.GetEndTime() <= end ? !entry.AllJudged : entry.NestedEntries.Any(n => canBeMissedBefore(n, end));

        /// <param name="missed">The time of what was missed. Null after a pass without a miss.</param>
        private void wentBack(double? missed)
        {
            pause?.WentBack(missed);

            if (practiceLog != null)
                practiceLog.Hold = pause?.Length;
        }

        /// <summary>
        /// Once the map is over, goes back to the spots that were left early, one after another. The results wait for it, but the score doesn't change any more.
        /// </summary>
        private void comeBack()
        {
            if (stuckSpots == null || (InTurn == null ? comesBack.Value == ModRewind.ComingBack.Nothing : resultsAreNext) || stuckSpots.Repeating || gameplayClock.IsPaused.Value)
                return;

            if (!mapIsOver)
            {
                // The player quit before this mode had seen that the map is over.
                if (stuckSpots.LeftForLater > 0 && comesBack.Value == ModRewind.ComingBack.Nothing)
                    return;

                if (!(InTurn?.MapIsOver ?? (drawableRuleset.FrameStableClock.CurrentTime >= drawableRuleset.Objects.Max(o => o.StartTime) && playedEntries.All(e => e.AllJudged))))
                    return;

                // Getting stuck there again can have brought it to an end already.
                if (stuckSpots.LeftForLater == 0)
                {
                    // Another mode goes back: nothing of this one that comes by again is to be played.
                    if (InTurn?.Spots > 0)
                    {
                        endRecord(practiceLog?.AllTried == true);
                        mapIsOver = true;
                    }

                    comesBack.Value = ModRewind.ComingBack.Nothing;
                    return;
                }

                endRecord(practiceLog?.AllTried == true);
                mapIsOver = true;
                spotsToComeBackTo = stuckSpots.LeftForLater;
                comesBack.Value = ModRewind.ComingBack.Now;
            }

            if (InTurn != null && stuckSpots.LeftForLater > 0 && !InTurn.IsTurnOf(this))
                return;

            if (stuckSpots.ComeBack() is not double target)
            {
                // The results are about to show. Nothing that still comes up until then has to be played.
                drawableRuleset.Playfield.FadeOut(250);
                comesBack.Value = ModRewind.ComingBack.Nothing;
                return;
            }

            fromTime = gameplayClock.CurrentTime;
            landing = Math.Max(target, gameplayClock.StartTime);
            stuckSpots.Landed(landing);
            slips?.WentBack(fromTime, landing);
            firstNote.Landed(landing);
            Logger.Log($"[later] {fromTime:N0} -> {landing:N0}: back to a spot that was left, next pass at {stuckSpots.Description}");
            practiceLog?.CameBack(stuckSpots.Spot.start, stuckSpots.Spot.end, stuckSpots.Speed, stuckSpots.HalfCleanSpeed, stuckSpots.FullSpeed);
            pendingPress = null;

            // The whole map was tried by now, but only this is played again.
            triedUntil = stuckSpots.Spot.end;
            prepareLanding();
            jumping = true;
            jumped = false;
            beginRewind();
        }

        /// <summary>
        /// Lets gameplay's own clock go straight to where the jump lands. Release builds refuse more than half a second at once otherwise.
        /// </summary>
        private void jump()
        {
            if (elapsed < jump_cover)
                return;

            if (!jumped)
            {
                jumped = true;
                wasFrameStable = drawableRuleset.FrameStablePlayback;
                drawableRuleset.FrameStablePlayback = false;
                gameplayClock.Seek(toTime);
                return;
            }

            if (Math.Abs(drawableRuleset.FrameStableClock.CurrentTime - toTime) >= 20 && elapsed < jump_cover + 5000)
                return;

            stopJumping();
            hideUndoneMarks(j => j.Result?.TimeAbsolute > toTime);
            beginHold();
        }

        private void stopJumping()
        {
            if (jumping && jumped)
                drawableRuleset.FrameStablePlayback = wasFrameStable;

            jumping = false;
        }

        /// <summary>
        /// Whether a press at this time could be a stray one: during the map, not before its first object, after its last or in a break. Each part of a map made of parts is like a map of its own.
        /// </summary>
        private bool duringPlay(double time)
        {
            var part = drawableRuleset.Beatmap.PracticeParts.PartAt(inItsPart(time));
            var objects = drawableRuleset.Objects.Where(o => part?.Contains(o.StartTime) != false).ToArray();

            if (objects.Length == 0)
                return false;

            double first = objects.Min(o => o.StartTime);
            double last = objects.Max(o => o.GetEndTime());

            return time >= first - 500 && time <= last + 500
                   && !drawableRuleset.Beatmap.Breaks.Any(b => time >= b.StartTime && time <= b.EndTime);
        }

        /// <summary>
        /// Remembers how far notes were tried, before a rewind undoes it. Further than now if it went back into the same section before.
        /// </summary>
        /// <param name="missed">The note that was missed, which counts as tried.</param>
        private void rememberTried(double missed)
        {
            double last = playedEntries.Where(e => e.HitObject.StartTime >= landing && (e.HitObject.StartTime <= missed + 1 || e.Judged || e.NestedEntries.Any(n => n.Judged)))
                                       .Select(e => e.HitObject.StartTime).DefaultIfEmpty(landing).Max();

            triedUntil = Math.Max(last, triedUntil >= landing ? triedUntil : double.NegativeInfinity);
        }

        /// <summary>
        /// Whether the way into a note can be another one: there has to be more of its part after it, or it would be over before it goes back for the map's own.
        /// </summary>
        private bool canBeOther(double note)
        {
            var part = drawableRuleset.Beatmap.PracticeParts.PartAt(note);

            return note >= landing && drawableRuleset.Objects.Any(o => Math.Abs(o.StartTime - note) < 1)
                                   && drawableRuleset.Objects.Any(o => o.StartTime > note + 1 && part?.Contains(o.StartTime) != false);
        }

        /// <summary>
        /// Goes back once more after a clean pass with another way into the missed note, for the map's own. Spots that are repeated do that by themselves. Not counted as a rewind.
        /// It doesn't say so any more (2026-12-26: "make the text now as the map has it to be removed").
        /// </summary>
        private void goBackForTheMapsWay()
        {
            if (!otherWayNow || mapIsOver || stuckSpots?.Repeating == true || gameplayClock.IsPaused.Value || drawableRuleset.HasReplayLoaded.Value
                || drawableRuleset.FrameStableClock.CurrentTime < lastMissed || playedEntries.Any(e => Math.Abs(e.HitObject.StartTime - lastMissed) < 1 && !e.AllJudged))
                return;

            fromTime = gameplayClock.CurrentTime;

            if (landing >= fromTime)
                return;

            firstNote.Passed();
            wentBack(null);
            stuckSpots?.Landed(landing);
            slips?.WentBack(fromTime, landing);
            firstNote.Landed(landing);
            Logger.Log($"[other way] {fromTime:N0} -> {landing:N0}: clean, now the map's own");
            practiceLog?.BackForTheMapsWay(fromTime, landing, speed.Value);
            pendingPress = null;
            rememberTried(lastMissed);
            prepareLanding();
            tint.Colour = clean_pass_colour;
            beginRewind();
        }

        /// <summary>
        /// Puts what's played again somewhere else (<see cref="ModRewindRandom"/>).
        /// </summary>
        private void moveNotes()
        {
            // Coming back to a spot after the map, the last miss can have been anywhere. Then it's about its last note.
            double missed = lastMissed >= landing && lastMissed <= triedUntil + 1 ? lastMissed : triedUntil;

            // Only where it went wrong before in a new place, so that didn't help by itself.
            bool? others = timesMissed >= 2 && canBeOther(missed) ? ModRewindRandom.GetsOtherWays(drawableRuleset.Beatmap, missed) : null;

            // Never twice in a row, and never where the map could go on after it: what has to be learnt is the map's own.
            OtherWay? other = others == true && !otherWayNow && stuckSpots?.NextCanBeLast != true ? new OtherWay(longerNext, lastOffBy) : null;
            otherWayNow = false;

            if (MoveNotes?.Invoke(landing, triedUntil, missed, other) is not NotesMoved moved)
                return;

            otherWayNow = moved.Other != null;

            if (otherWayNow)
            {
                longerNext = !longerNext;
                Logger.Log($"[other way] into {missed:N0}: {moved.Other}");
            }

            practiceLog?.Moved(moved.First.StartTime, triedUntil, moved.SameFrom, others == null ? null : missed, others, moved.Other);

            // Notes in lanes are other ones for the game once they've moved.
            partNotes = null;

            moveMark(moved);

            if (moved.Lane is { } laneNow)
            {
                // The same mistake on the same pattern is the same one, wherever that is now (2026-12-25: "still have 3x mistake there or whathever for random rewind because i did the same
                // mistake on the same patern"). The end of a long note can be after the last note that moved.
                foreach (var (note, last) in mistakes.Where(m => m.Key.lane != null && m.Key.time >= landing).ToArray())
                {
                    int lane = laneNow(note.time, note.lane!.Value);

                    mistakes.Remove(note);

                    // Any wrong key is the same one again, now that they all are for something else.
                    movedMistakes.Add(((note.time, lane), last with { wrongBy = null }));
                }

                foreach (var (note, last) in movedMistakes)
                    mistakes[note] = last;

                movedMistakes.Clear();

                // Pressed while it went back, for a note that was in that lane then.
                foreach (var (action, waiting) in waitingKeys.ToArray())
                {
                    waitingKeys.Remove(action);
                    waitForNote(action, startingNoteFor(action), waiting.heldBack);
                }
            }
        }

        /// <summary>
        /// Takes the mark of the last mistake to where its notes are now, turned as they are (2026-12-25: "make the mistake visual indicators still visible as normal but to change position and
        /// visuals so it makes sense with the new orientation", "cause its still the same patern but place elswere"). For a day it only showed until they moved.
        /// </summary>
        private void moveMark(NotesMoved moved)
        {
            // Where they only have other colours it's still in its place.
            if (markToShow is not { } shown || drawableRuleset.Causes is not MissCauses causes || (moved.Way == null && moved.Lane == null))
                return;

            var now = causes.Moved(shown.mark, moved);
            markToShow = (now, shown.noteTime, shown.lead?.Moved(moved, now));
        }

        private readonly List<((double time, int? lane) note, (string? says, int? wrongBy, int times) last)> movedMistakes = new List<((double time, int? lane) note, (string? says, int? wrongBy, int times) last)>();

        /// <summary>
        /// Splits the map where the rewind lands: everything from there on is played again, and what's done before it stays done and out of sight.
        /// Otherwise something hit late comes back, to be missed if it isn't hit again, and the rest shows frozen as it was hit.
        /// </summary>
        private void prepareLanding()
        {
            firstObject = drawableRuleset.Objects.Where(o => o.StartTime >= landing).MinBy(o => o.StartTime);
            StartsAgainAt(firstObject);
            double earliest = firstObject == null ? double.NegativeInfinity : Math.Min(Math.Max(EarliestStart(firstObject.StartTime), startOfMusic(firstObject.StartTime)), firstObject.StartTime);
            landing = Math.Max(landing, earliest);
            toTime = landing;
            startsWithTheFirst = false;

            if (firstObject != null)
            {
                double early = Math.Max(Math.Max(Math.Min(landing, firstObject.StartTime - RunUp.CountIn(drawableRuleset.Objects, firstObject.StartTime, currentSpeed)), gameplayClock.StartTime), earliest);

                // Not if something from before would be back then, as it still has to be judged.
                if (playedEntries.All(e => e.HitObject.StartTime >= landing || e.HitObject.GetEndTime() < early || Playfield.IsDoneBefore(e, landing, isOnlyHeld)))
                {
                    toTime = early;
                    startsWithTheFirst = true;
                }
            }

            drawableRuleset.Playfield.PlayAgainFrom(landing, toTime, isOnlyHeld);
        }

        /// <summary>
        /// When the music of the part that a time is in starts: nothing of the song before it is heard after a rewind.
        /// </summary>
        private double startOfMusic(double time)
        {
            var parts = drawableRuleset.Beatmap.PracticeParts;
            return parts.PartAt(time) is PracticePart part && parts.LastOrDefault(p => p.At < part.At) is PracticePart before
                ? PracticeMapBuilder.EndOfMusic(drawableRuleset.Beatmap, before)
                : double.NegativeInfinity;
        }

        private bool marksTheFirst => firstObject != null && placeOf(firstObject) != null;

        /// <summary>
        /// Whether it's just before the first object after a rewind, and too early for it to be hit. Only a miss could come from a press now, as if the player didn't know when to start.
        /// </summary>
        private bool tooEarlyToStart => startsWithTheFirst && firstObject != null && drawableRuleset.FrameStableClock.CurrentTime < firstObject.StartTime - ModRewind.EarlyHitWindow(firstObject);

        /// <summary>
        /// What was done after the landing has to be done again: a spinner kept its spins, so it showed and scored the same count
        /// however much it was spun after the rewind. Again on resuming, in case anything was spun while it held.
        /// </summary>
        private void rememberWay()
        {
            if (phase != Phase.Idle || gameplayClock.IsPaused.Value || drawableRuleset.HasReplayLoaded.Value || drawableRuleset.Causes?.Pointer is not Vector2 at)
                return;

            double now = drawableRuleset.FrameStableClock.CurrentTime;

            if (way.Count > 0 && now <= way[^1].time)
                way.RemoveAll(w => w.time >= now);

            way.Add((now, at));

            if (way[0].time < now - 2 * way_kept)
                way.RemoveAll(w => w.time < now - way_kept);
        }

        /// <summary>
        /// A mark with what's only known by the time the note is missed: whether the cursor still got to the circle after the click, and how many times in a row it was this mistake.
        /// In the player's record the same note was missed the same way again in 73% of cases, against 27% (osu!) and 36% (mania) by chance: a habit there, not a slip.
        /// </summary>
        private MissMark? toldMore(MissMark? mark, double noteTime, int? lane)
        {
            if (mark is { Slider: false, PressedAt: double pressedAt, Aim: { Kind: AimMiss.SHORT } aim } shortOfIt)
            {
                bool isThere(Vector2 at) => Vector2.Distance(at, aim.Target) <= aim.Radius;

                double came = way.Where(w => w.time > pressedAt && isThere(w.at)).Select(w => w.time).DefaultIfEmpty(double.PositiveInfinity).First();

                // It may only have got there in this frame.
                if (double.IsPositiveInfinity(came) && drawableRuleset.Causes?.Pointer is Vector2 now && isThere(now))
                    came = fromTime;

                mark = whereItLeftLate(shortOfIt with { CursorCame = came - noteTime }, noteTime);
            }

            // Anywhere on a slider is the same slider.
            var note = (mark?.Slider == true ? drawableRuleset.Objects.Select(o => o.StartTime).Where(t => t <= noteTime + 1).DefaultIfEmpty(noteTime).Max() : noteTime, lane);

            if (mark is not MissMark shown)
            {
                mistakes.Remove(note);
                return null;
            }

            int times = mistakes.TryGetValue(note, out var last) && last.says == shown.Says && (last.wrongBy == null || last.wrongBy == shown.WrongBy) ? last.times + 1 : 1;
            mistakes[note] = (shown.Says, shown.WrongBy, times);
            return shown with { Times = times };
        }

        /// <summary>
        /// When the cursor left the note before one, as a share of the time from its end to that note, and how long that is.
        /// </summary>
        private (HitObject before, double share, double gap)? leftBefore(double noteTime)
        {
            if (drawableRuleset.Causes?.JumpTo(noteTime) is not var (before, from, area, to, radius))
                return null;

            double end = before.GetEndTime();
            double gap = noteTime - end;

            // Not from one song to another.
            if (gap <= 0 || gap > HandLeaving.LONGEST || drawableRuleset.Beatmap.PracticeParts.PartAt(noteTime)?.At - 1 > before.StartTime)
                return null;

            // Half as long before its end can only be about these two: the note before it can be where the next one is.
            return HandLeaving.LeftAt(way, from, area, to, radius, end - gap / 2) is double left ? (before, (left - end) / gap, gap) : null;
        }

        /// <summary>
        /// Puts the mark of a cursor that came too late on the note it left too late, if leaving when it usually does would have got it there in time: "the mistake started one circle earlier"
        /// (2026-12-24, "what causes late hand movement"). Only if that note is played again.
        /// </summary>
        private MissMark whereItLeftLate(MissMark mark, double noteTime)
        {
            if (mark.CursorCame is not (> 0 and < double.PositiveInfinity) || leftBefore(noteTime) is not var (before, share, gap) || before.StartTime < landing - 1)
                return mark;

            if (leaving.LateBy(before.GetEndTime() > before.StartTime, share) * gap is not double late || late < mark.CursorCame || drawableRuleset.Causes?.EndOnScreen(before) is not var (at, radius))
                return mark;

            return mark with { Target = at, Radius = radius, NoteTime = before.GetEndTime(), LeftLate = late, Missed = (mark.Target, mark.Radius) };
        }

        private LeadUp? leadUpTo(double noteTime, MissMark? mark)
        {
            if (drawableRuleset.HasReplayLoaded.Value || drawableRuleset.Causes is not MissCauses causes)
                return null;

            // A part before it is another song, which is over (2026-12-24: "if i miss on to the next it shows the mistakes on the previous part").
            double partStart = drawableRuleset.Beatmap.PracticeParts.PartAt(noteTime)?.At - 1 ?? double.NegativeInfinity;

            // Neither did anything before the rewind before this one: those notes were hit in another try, and aren't there any more.
            partStart = Math.Max(partStart, passFrom - 1);

            var notesBefore = notesHit.Where(n => n.note.StartTime >= partStart && n.note.StartTime < noteTime - 1).OrderBy(n => n.note.StartTime).TakeLast(LeadUp.NOTES).ToArray();
            double[] starts = drawableRuleset.Objects.Select(o => o.StartTime).Where(t => t >= partStart && t < noteTime - 1).Distinct().TakeLast(LeadUp.NOTES).ToArray();

            // Up to the click it's about: where the cursor went after it was on the way to the next note.
            double until = mark?.PressedAt ?? fromTime;
            double since = starts.Length == 0
                ? Math.Max(noteTime - way_kept / LeadUp.NOTES, drawableRuleset.Objects.Where(o => o.StartTime < partStart).Select(o => o.GetEndTime()).DefaultIfEmpty(double.NegativeInfinity).Max())
                : starts[0];

            var wayBefore = new List<(double time, Vector2 at)>();

            // The game can run at a thousand frames a second, and drawing that many points is slow and looks the same.
            foreach (var w in way)
            {
                if (w.time >= since && w.time <= until && (wayBefore.Count == 0 || w.time - wayBefore[^1].time >= 4))
                    wayBefore.Add(w);
            }

            // It ends exactly at the click, which can come between two frames.
            if (wayBefore.Count > 0 && mark is { PressedAt: double pressedAt, Aim: AimMiss aim })
                wayBefore.Add((pressedAt, aim.Clicked));

            return new LeadUp(notesBefore, wayBefore, starts.Length < 2 ? since : starts[^2], causes);
        }

        /// <summary>
        /// Shows the mark of the last mistake, and only that one (2026-12-22: "make it show just the curent mistake not all of them from previous mistakes"). It's there until its note is passed,
        /// and again after every rewind to before it, until the section is played through ("the miss visual indicators should stay up there untill i pass that section").
        /// It doesn't show while a note it isn't about lies over it.
        /// </summary>
        private void showMissMark()
        {
            if (missMark is not { } mark)
                return;

            double now = drawableRuleset.FrameStableClock.CurrentTime;

            // By the song, and also while it waits after a rewind.
            double passed = Math.Max(Math.Abs(now - markShownAt), Math.Abs(Time.Elapsed) * speed.Value);
            markShownAt = now;

            if (phase == Phase.Idle && now > sectionEnd && stuckSpots?.Repeating != true && playedEntries.All(e => e.HitObject.StartTime > sectionEnd || e.AllJudged))
            {
                mark.Done = true;
                sectionEnd = double.NegativeInfinity;
            }

            mark.Follow();

            var (over, most, fade) = drawableRuleset.Causes?.AnotherNoteOver(mark.Mark, mark.NoteTime) ?? (false, 0, 1);
            mark.Hide(over, most, passed / fade);

            bool ahead = !mark.Done && (phase == Phase.Idle ? now <= mark.NoteTime && (markedNotes.Length == 0 || markedNotes.Any(e => !e.AllJudged)) : mark.NoteTime >= landing - 1);

            // One that doesn't move with a note would be in the way of what's played there before it.
            float visibility = phase == Phase.Idle && !mark.Follows ? 0.75f : 1;

            // What led up to it is only for looking at while nothing has to be played.
            mark.Show(ahead ? visibility : 0, ahead && phase != Phase.Idle, Time.Elapsed, now, wasPlayed);

            if (mark.Done && mark.Alpha == 0)
                missMarks.Clear();
        }

        /// <summary>
        /// How much of the last miss's mark is hidden by something over it. For tests, as the ones after it.
        /// </summary>
        public float? MissMarkHidden => missMark is { Done: false } shown ? shown.Hidden : null;

        public (double noteTime, Vector2 dot, Vector2 ring)[] MissMarksShown => missMarks.Where(m => m.Alpha > 0).Select(m => (m.NoteTime, m.Shown.dot, m.Shown.ring)).ToArray();

        public (Vector2[] way, (Vector2 dot, string text)[] signs, string says)? LeadUpShown => missMark?.LeadUpShown;

        /// <inheritdoc cref="MissMarkDisplay.WordsShown"/>
        public (RectangleF at, string words)? MissWordsShown => missMark?.WordsShown;

        /// <inheritdoc cref="MissMarkDisplay.CirclesShown"/>
        public (Vector2 at, float radius, string text, Vector2 textAt)[] LeadUpCirclesShown => missMark?.CirclesShown ?? Array.Empty<(Vector2, float, string, Vector2)>();

        /// <summary>
        /// Where its dot is, and its ring, on the screen, while it shows.
        /// </summary>
        public (Vector2 dot, Vector2 ring, float radius)? MissMarkShown => missMark is { Alpha: > 0 } shown ? shown.Shown : null;

        private void forgetLaterInput()
        {
            foreach (var entry in playedEntries)
            {
                if (entry.HitObject.GetEndTime() > landing && !Playfield.IsDoneBefore(entry, landing, isOnlyHeld))
                    entry.Result?.RewindTo(toTime);
            }
        }

        /// <summary>
        /// An undone result's mark would otherwise wait to play when time reaches it again, even if the object is hit this time.
        /// </summary>
        public void OnRevertResult(JudgementResult result)
        {
            // A jump undoes hundreds at once, and hides their marks together when it lands.
            if (!jumping)
                hideUndoneMarks(j => j.Result == result);
        }

        private void hideUndoneMarks(Func<DrawableJudgement, bool> undone)
        {
            foreach (var mark in drawableRuleset.Playfield.ChildrenOfType<DrawableJudgement>().Where(undone))
                mark.LifetimeEnd = mark.LifetimeStart;
        }

        private void beginRewind()
        {
            phase = Phase.Rewinding;
            elapsed = 0;
            heldKeys.Clear();
            waitingKeys.Clear();
            shownTarget = fromTime;
            lastShown = double.NaN;
            lagBehind = biggestStep = 0;
            animationFrames = 0;

            gameplayClock.HoldClock();

            tint.ClearTransforms();

            if (jumping)
                tint.FadeColour(Color4.Black).FadeTo(1, jump_cover - 50);
            else
                tint.FadeTo(0.18f, 150);

            currentHold = pause?.Length ?? holdLength;

            // Music that plays for longer before the first note is time to get ready in too.
            if (startsWithTheFirst && firstObject != null)
                currentHold = Math.Max(currentHold * least_hold, currentHold + RunUp.LEAST_LEAD - (firstObject.StartTime - toTime) / currentSpeed);

            if (jumping)
                currentHold = Math.Max(currentHold, least_hold_after_jump);

            // After a pass without a mistake there's nothing to show: the last one was from the rewind before, and it looked as if it had been made again
            // (2026-12-24: "sometimes after a rewind it shows visual indicators of a rewind before the rewind", "just show for the last rewind but still keep the 3x"). How many times in a row
            // it was the same mistake is still counted (see toldMore).
            missMarks.Clear();
            markToShow = jumping ? null : missedBy is var (mark, noteTime, lead) ? (mark, noteTime, lead?.From(landing)) : null;
            missedBy = null;

            if (notesMove)
            {
                // The ring of the last rewind may still be on its way out.
                marker.ClearTransforms();
                marker.Alpha = 0;
            }
            else
                showStartAndMark();

            passFrom = landing;
            way.Clear();
            notesHit.RemoveAll(n => n.note.StartTime >= landing);

            // Said once for each spot, where it's a surprise to be.
            reasonText.Text = jumping ? $"Back to a hard spot, {InTurn?.At ?? spotsToComeBackTo - stuckSpots!.LeftForLater} of {InTurn?.Spots ?? spotsToComeBackTo}" : string.Empty;
            partText.Text = jumping && drawableRuleset.Beatmap.PracticeParts.PartAt(stuckSpots!.Spot.start) is PracticePart part ? $"{InTurn?.NameOf(this)} {SaysOf(part)}".Trim() : string.Empty;
        }

        private void beginHold()
        {
            phase = Phase.Holding;
            elapsed = 0;
            nudged = false;
            corrections = 0;

            forgetLaterInput();

            if (notesMove)
            {
                showNotes(0);
                moveNotes();
                showStartAndMark();
            }

            settled();

            // Anything that changes the speed a lot happens here, with the music stopped. During play it only goes up or down a hair at a time.
            if (stuckSpots != null)
            {
                updateSpeed();
                reasonText.FadeTo(0.8f, 100);
                partText.FadeIn(100);
            }

            tint.FadeTo(0.08f, 200);

            if (jumped)
            {
                tint.FadeColour(rewind_colour, 200);
                jumped = false;
            }

            // No countdown and no speed here: they lay over what the miss marks say (2026-12-22: "its hard to read the descriptions of the misses because of it").
        }

        private void release()
        {
            phase = Phase.Idle;

            forgetLaterInput();
            settled();
            pause?.Landed(landing);
            gameplayClock.ReleaseClock();

            tint.FadeOut(250);
            reasonText.FadeOut(250);
            partText.FadeOut(250);
            marker.FadeOut(300);
            flash.ClearTransforms();
            flash.FadeTo(0.45f).FadeOut(400, Easing.OutQuint);
        }

        // Gameplay keys are ignored during a rewind, so nothing gets hit while time stands still.
        // They used to be switched off entirely instead. In osu!, clicking the orange circle to resume tells the game to ignore
        // that same click when it arrives in gameplay; with keys switched off it never arrived, so the game ignored
        // the next real hit instead. Presses while paused, and ones the ruleset says the game is waiting for, go through.
        public bool OnPressed(KeyBindingPressEvent<TAction> e)
        {
            if (phase != Phase.Rewinding && !gameplayClock.IsPaused.Value && !drawableRuleset.HasReplayLoaded.Value)
                practiceLog?.Pressed(Convert.ToInt32(e.Action), drawableRuleset.FrameStableClock.CurrentTime);

            // Without lanes another key may be the one that's meant.
            if (laneOfAction(e.Action) == null)
                waitingKeys.Clear();

            if (phase != Phase.Rewinding && tooEarlyToStart && !gameplayClock.IsPaused.Value && !drawableRuleset.HasReplayLoaded.Value && ignoreDuringRewind(e.Action))
            {
                // Only a press that would miss a note by being early is held back (2026-12-21: "i press J after a rewind and it does nothing for a short period").
                // Any other one goes through as usual, lighting its key, but it's no stray press: the music has only just started again.
                if (earlyMissFor(e.Action) is not HitObject early)
                {
                    waitForNote(e.Action, startingNoteFor(e.Action), false);
                    return false;
                }

                if (letPressThrough())
                    return false;

                Logger.Log($"[held back] {describePress(e.Action)} at {drawableRuleset.FrameStableClock.CurrentTime:N0}: before {describe(early)} can be hit, so it would be missed");
                waitForNote(e.Action, early, true);
                return true;
            }

            if ((countStrayPresses || countHeldKeys) && phase == Phase.Idle && !gameplayClock.IsPaused.Value && !drawableRuleset.HasReplayLoaded.Value
                && (laneOfAction(e.Action) != null || ignoreDuringRewind(e.Action)))
            {
                int? lane = laneOfAction(e.Action);
                double time = drawableRuleset.FrameStableClock.CurrentTime;

                if (duringPlay(time))
                {
                    if (countStrayPresses && !isForSomething(e.Action, time))
                        pendingPress = (lane, time, frame);

                    if (countHeldKeys && lane is int held)
                        heldKeys[held] = (time, letGoBy(held, time));
                }
            }

            if (phase == Phase.Idle || gameplayClock.IsPaused.Value || !ignoreDuringRewind(e.Action))
                return false;

            if (phase == Phase.Holding && elapsed >= currentHold - early_press_window)
                return false;

            if (!letPressThrough())
            {
                Logger.Log($"[held back] {describePress(e.Action)} at {drawableRuleset.FrameStableClock.CurrentTime:N0}, {(phase == Phase.Holding ? $"{currentHold - elapsed:N0} ms before the pause ends" : "while going back")}");
                waitForNote(e.Action, startingNoteFor(e.Action), true);
                return true;
            }

            return false;
        }

        private string describePress(TAction action) => laneOfAction(action) is int lane ? $"press in column {lane + 1}" : $"{action}";

        /// <summary>
        /// The note a press now would miss by being too early for it, if any: one in its lane (any, if lanes don't matter) whose window for a miss has begun, but not yet the one to hit it.
        /// </summary>
        private HitObject? earlyMissFor(TAction action)
        {
            double time = drawableRuleset.FrameStableClock.CurrentTime;
            int? lane = laneOfAction(action);

            foreach (var hitObject in drawableRuleset.Objects)
            {
                if (hitObject.StartTime < time - 1000 || (lane != null && laneOfObject(hitObject) is int other && other != lane))
                    continue;

                if (hitObject.StartTime > time + 5000)
                    break;

                if (ModRewind.EarlyMissWindow(hitObject) is double miss && ModRewind.EarlyHitWindow(hitObject) is double hit
                                                                          && time >= hitObject.StartTime - miss && time < hitObject.StartTime - hit)
                    return hitObject;
            }

            return null;
        }

        public void OnReleased(KeyBindingReleaseEvent<TAction> e)
        {
            practiceLog?.Released(Convert.ToInt32(e.Action), drawableRuleset.FrameStableClock.CurrentTime, speed.Value);

            // Let go of just before the note, when it could be hit already. Another try at a long note is better than one that ends before it starts.
            if (waitingKeys.Remove(e.Action, out var waiting) && laneOfAction(e.Action) != null && waiting.note.GetEndTime() <= waiting.note.StartTime
                && phase == Phase.Idle && !gameplayClock.IsPaused.Value
                && drawableRuleset.FrameStableClock.CurrentTime >= waiting.note.StartTime - ModRewind.EarlyHitWindow(waiting.note))
                pressFor(e.Action, waiting.note, waiting.heldBack);

            // The notes never heard of a press that was held back, so they wouldn't hear of its release either.
            if (pressedLater.Remove(e.Action, out var pressed))
                keyContainer?.ReleaseFor(pressed, e.Action);

            if (laneOfAction(e.Action) is int lane)
                heldKeys.Remove(lane);
        }

        /// <summary>
        /// Keys pressed after a miss, before the first note after the rewind could be hit, and still down: the note each is for, and whether the press was held back from it.
        /// </summary>
        /// <remarks>
        /// These presses used to be lost, and with the key down already the note could only be missed: 11 of the 13 in the player's logs were
        /// (2026-12-22, "still the imput problem on rewind"). Now they count when the note gets to the line.
        /// </remarks>
        private readonly Dictionary<TAction, (HitObject note, bool heldBack)> waitingKeys = new Dictionary<TAction, (HitObject note, bool heldBack)>();

        /// <summary>
        /// What was given a press that had been held back, to be told of its release too.
        /// </summary>
        private readonly Dictionary<TAction, IReadOnlyList<Drawable>> pressedLater = new Dictionary<TAction, IReadOnlyList<Drawable>>();

        private RulesetInputManager<TAction>.RulesetKeyBindingContainer? keyContainer
            => (GetContainingInputManager() as RulesetInputManager<TAction>)?.KeyBindingContainer as RulesetInputManager<TAction>.RulesetKeyBindingContainer;

        private void waitForNote(TAction action, HitObject? note, bool heldBack)
        {
            if (note != null)
                waitingKeys[action] = (note, heldBack);
        }

        /// <summary>
        /// The note in a key's lane that play starts with after the rewind: the first one, or one so close after it that it's pressed along with it. Null without lanes,
        /// where a key held since long before the note may well not be meant for it.
        /// </summary>
        private HitObject? startingNoteFor(TAction action)
        {
            if (firstObject == null || laneOfAction(action) is not int lane)
                return null;

            double together = firstObject.StartTime + (ModRewind.EarlyMissWindow(firstObject) - ModRewind.EarlyHitWindow(firstObject) ?? 0);

            return drawableRuleset.Objects.Where(o => o.StartTime >= landing && o.StartTime <= together && laneOfObject(o) == lane && ModRewind.EarlyHitWindow(o) != null).MinBy(o => o.StartTime);
        }

        /// <summary>
        /// Presses the notes that got to the line with their key held down already.
        /// </summary>
        private void pressForHeldKeys()
        {
            if (waitingKeys.Count == 0 || phase != Phase.Idle || gameplayClock.IsPaused.Value)
                return;

            double now = drawableRuleset.FrameStableClock.CurrentTime;

            foreach (var (action, waiting) in waitingKeys.Where(w => now >= w.Value.note.StartTime).ToArray())
            {
                // One of them may have caused a rewind.
                if (phase == Phase.Idle && waitingKeys.Remove(action))
                    pressFor(action, waiting.note, waiting.heldBack);
            }
        }

        private void pressFor(TAction action, HitObject note, bool heldBack)
        {
            if (keyContainer == null || playedEntries.Any(e => e.HitObject == note && e.AllJudged))
                return;

            double now = drawableRuleset.FrameStableClock.CurrentTime;
            Logger.Log($"[held key] {describePress(action)} for {describe(note)}, counted at {now:N0}");

            if (countHeldKeys && laneOfAction(action) is int lane && duringPlay(now))
                heldKeys[lane] = (now, letGoBy(lane, now));

            var pressed = keyContainer.PressFor(drawableRuleset.Playfield, action);

            if (heldBack)
                pressedLater[action] = pressed;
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
            glide();
            rememberWay();
            fadeNotes();
            showMissMark();
            pressForHeldKeys();

            // Also before it shows, or its first frame would be where the last one was.
            if (firstObject != null && placeOf(firstObject) is { } place)
            {
                // Just outside its edge, where the approach circle ends too.
                marker.Position = ToLocalSpace(place.centre);
                marker.Size = new Vector2((ToLocalSpace(place.centre + new Vector2(place.radius, 0)) - marker.Position).Length * 2.4f);
            }

            if (phase == Phase.Idle && firstObject != null && drawableRuleset.FrameStableClock.CurrentTime > firstObject.StartTime)
                firstObject = null;

            // Input is handled before this updates, so by now anything a press hit has been judged.
            frame++;

            // Capped, so time spent in the pause menu isn't counted as practice.
            if (!gameplayClock.IsPaused.Value)
                practiceLog?.AddTime(Math.Min(Time.Elapsed, 100));

            if (pendingPress is { } press && press.frame < frame)
            {
                pendingPress = null;

                // Without lanes, what was hit doesn't tell whether it was for something, but where it was does. In time for a note it's a miss of that one.
                bool stray = press.lane != null || (drawableRuleset.Causes is { ClickedForNothing: true } causes && !causes.MissClickedFor());

                if (stray && phase == Phase.Idle)
                {
                    var mark = drawableRuleset.MarkOfStrayPress(press.lane ?? 0, press.time);
                    rewindFor(press.time, press.lane is int lane ? $"stray press in column {lane + 1} at {press.time:N0}" : $"click on nothing at {press.time:N0}", practiceLog?.IsNew(press.time) == true, true,
                        cause: MissCauses.WRONG, byRule: true, mark: mark, lane: press.lane - (mark?.WrongBy ?? 0));
                }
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
                        heldKeys.Remove(lane);
                        rewindFor(held.pressed, $"key in column {lane + 1} pressed at {held.pressed:N0} still down past {held.letGoBy:N0}", practiceLog?.IsNew(held.pressed) == true, true,
                            cause: MissCauses.TIMING, byRule: true, mark: drawableRuleset.Causes?.MarkOfHeldKey(lane, held.pressed, now), lane: lane);
                        break;
                    }
                }
            }

            if (phase == Phase.Idle)
                repeatStuckSpot();

            if (phase == Phase.Idle)
                goBackForTheMapsWay();

            if (phase == Phase.Idle)
                comeBack();

            if (phase == Phase.Idle)
                lookForPartOver();

            if (phase == Phase.Idle)
            {
                if (!gameplayClock.IsPaused.Value)
                {
                    if (stuckSpots?.Repeating != true && !mapIsOver)
                        mapSpeed?.MoveTo(drawableRuleset.FrameStableClock.CurrentTime, time => playedEntries.Where(e => e.HitObject.StartTime <= time).All(e => e.AllJudged));

                    updateSpeed();
                }

                // Leaving the results comes much later, or never if the game is closed there.
                if (practiceLog?.AllTried == true && stuckSpots?.Repeating != true && playedEntries.All(e => e.AllJudged))
                    endRecord(true);

                return;
            }

            // The player may pause and resume mid-rewind, which restarts the music; keep it frozen.
            if (gameplayClock.IsRunning)
                gameplayClock.HoldClock();

            // Cap the step so time spent in the pause menu doesn't jump the animation.
            elapsed += Math.Min(Time.Elapsed, 50);

            switch (phase)
            {
                case Phase.Rewinding when jumping:
                    jump();
                    break;

                case Phase.Rewinding:
                    double frameStableTime = drawableRuleset.FrameStableClock.CurrentTime;

                    // On a busy map gameplay can fall behind the animation, as it goes back a frame's worth of time per step. It then went on at that pace and stopped dead
                    // where the animation had already slowed down (2026-12-21: "it moves then it snaps into place"). The animation waits for what's shown instead.
                    double behind = Math.Abs(frameStableTime - shownTarget);
                    double frameStep = 1000.0 / 60;

                    if (animationFrames > 0 && behind > 2 * frameStep)
                        elapsed -= Math.Min(Time.Elapsed, 50) * Math.Clamp((behind - 2 * frameStep) / (4 * frameStep), 0, 1);

                    double progress = Math.Clamp(elapsed / animationLength, 0, 1);
                    double eased = 1 - Math.Pow(1 - progress, 2);
                    double target = fromTime + (toTime - fromTime) * eased;

                    shownTarget = target;

                    // Release builds ignore the clock if it gets more than 500 ms from where gameplay is,
                    // which would freeze a long rewind. Never get ahead of gameplay by more than this.
                    target = Math.Max(target, frameStableTime - max_seek_lead);

                    if (Math.Abs(target - gameplayClock.CurrentTime) > 0.5)
                        gameplayClock.Seek(target);

                    bool arrived = Math.Abs(frameStableTime - toTime) < 20;

                    // How far what's shown is from where the animation is, and the biggest jump from one frame to the next, to find what looks sluggish.
                    lagBehind = Math.Max(lagBehind, behind);
                    noteShownStep(frameStableTime);
                    animationFrames++;

                    if ((progress >= 1 && arrived) || elapsed > animationLength + 5000)
                    {
                        Logger.Log($"[rewind anim] {fromTime - toTime:N0} ms back in {elapsed:N0} ms ({animationFrames} frames), shown up to {lagBehind:N0} ms behind the animation, "
                                   + $"biggest step {biggestStep:N0} ms at {biggestStepAt:P0} of it" + (arrived ? string.Empty : $", {Math.Abs(frameStableTime - toTime):N0} ms short when it gave up"));
                        lagBehind = 0;
                        animationFrames = 0;
                        biggestStep = 0;
                        beginHold();
                    }

                    break;

                case Phase.Holding:
                    // The audio offset is the same in real time at every speed, so a new speed has moved the song's time. Being paused in the middle of this can do that too.
                    if (Math.Abs(gameplayClock.CurrentTime - (nudged ? toTime + 1 : toTime)) > 1.5 && corrections++ < most_corrections)
                    {
                        nudged = false;
                        gameplayClock.Seek(toTime);
                    }

                    // Time stopped while it was going backwards, so the game still thinks it's rewinding, and judges nothing until it moves forwards.
                    // Step forwards a hair once gameplay has caught up, so a press just before play resumes can hit.
                    if (!nudged && drawableRuleset.FrameStableClock.IsRewinding
                                && Math.Abs(drawableRuleset.FrameStableClock.CurrentTime - gameplayClock.CurrentTime) < 1)
                    {
                        nudged = true;
                        gameplayClock.Seek(gameplayClock.CurrentTime + 1);
                    }

                    if (elapsed >= currentHold)
                        release();
                    break;
            }
        }

        /// <summary>
        /// How many parts of the map are over, and of the next one: its notes, until when its music plays, and whether they were all played.
        /// </summary>
        private int partsOver;

        private List<HitObjectLifetimeEntry>? partNotes;
        private double partMusicEnd;
        private bool partEnding;

        private void lookForPartOver()
        {
            var parts = drawableRuleset.Beatmap.PracticeParts;

            if (partsOver >= parts.Count || mapIsOver || gameplayClock.IsPaused.Value || drawableRuleset.HasReplayLoaded.Value)
                return;

            var part = parts[partsOver];
            double end = part.End + part.Shift;
            double now = drawableRuleset.FrameStableClock.CurrentTime;

            if (now < end)
            {
                partEnding = false;
                return;
            }

            if (partNotes == null)
            {
                partNotes = playedEntries.Where(e => part.Contains(e.HitObject.StartTime)).ToList();
                partMusicEnd = PracticeMapBuilder.EndOfMusic(drawableRuleset.Beatmap, part);
            }

            if (!partNotes.All(e => e.AllJudged))
            {
                partEnding = false;
                return;
            }

            // Not when it's only noticed long after, as when the parts of other modes came in between: that can be in the middle of another one.
            bool late = now > partMusicEnd + (partMusicEnd - end);

            if (!partEnding && !late)
            {
                partEnding = true;
                PartEnding(end);
            }

            // A spot at the end of it is only known to be learnt once its music is over.
            if (now < partMusicEnd || stuckSpots?.Repeating == true)
                return;

            partsOver++;
            partNotes = null;
            partEnding = false;

            // It's over: a key still down from its last note doesn't bring it back.
            heldKeys.Clear();

            if (!late)
                PartOver();
        }

        /// <summary>
        /// See <see cref="ModRewind.IsDoneUntil"/>.
        /// </summary>
        public bool IsDoneUntil(double time)
        {
            if (mapIsOver || drawableRuleset.HasReplayLoaded.Value)
                return true;

            var parts = drawableRuleset.Beatmap.PracticeParts;
            return phase == Phase.Idle && pendingPress == null && (partsOver >= parts.Count || parts[partsOver].At >= time - 1);
        }

        /// <summary>
        /// See <see cref="ModRewind.PlayedSoFar"/>.
        /// </summary>
        public PracticeMapUpdate.Played? PlayedSoFar => practiceLog?.PlayedSoFar;

        /// <summary>
        /// See <see cref="ModRewind.EndRecordForUpdate"/>.
        /// </summary>
        public void EndRecordForUpdate() => endRecord(false, true);

        private void endRecord(bool finished, bool update = false)
            => practiceLog?.End(finished, mapSpeed?.Estimate, mapSpeed?.KeptUp, mapSpeed?.UsualSpeed, mapSpeed?.PredictedMisses, mapSpeed?.Misses, (mapSpeed as PracticeMapSpeed)?.KeptUpOn, update);

        protected override void Dispose(bool isDisposing)
        {
            // Leaving in the middle of a rewind isn't finishing the map, even if its last object has been tried.
            endRecord(phase == Phase.Idle && practiceLog?.AllTried == true);
            base.Dispose(isDisposing);
        }
    }
}
