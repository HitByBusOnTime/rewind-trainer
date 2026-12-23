// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Timing;
using osu.Game.Rulesets.Difficulty;
using osu.Game.Rulesets.Difficulty.Preprocessing;
using osu.Game.Rulesets.Difficulty.Skills;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Legacy;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.AllModes
{
    /// <summary>
    /// A game mode for maps that switch between the others: osu!, taiko, catch and mania, each playing its own parts (see <see cref="IBeatmap.ModeBeatmaps"/>).
    /// </summary>
    public class AllModesRuleset : Ruleset
    {
        public const string SHORT_NAME = "allmodes";

        /// <summary>
        /// What it's called, also in the Practice difficulty's name (2026-12-19: "name it all the gamemodes not all the modes").
        /// </summary>
        public const string NAME = "all the gamemodes";

        /// <summary>
        /// What it was called before, as the plays in the practice record still say.
        /// </summary>
        public const string OLD_NAME = "all modes";

        public override string Description => NAME;

        public override string ShortName => SHORT_NAME;

        public override string PlayingVerb => "Practising all the gamemodes";

        public override string RulesetAPIVersionSupported => CURRENT_RULESET_API_VERSION;

        // Every mod of the four modes, each played by the modes that have it.
        public override IEnumerable<Mod> GetModsFor(ModType type) => AllModesMods.All.Append(new AllModesModRandomModes()).Concat(AllModesModLeaveOut.All).Where(m => m.Type == type).Select(m => m.DeepClone());

        public override DrawableRuleset CreateDrawableRulesetWith(IBeatmap beatmap, IReadOnlyList<Mod>? mods = null) => new DrawableAllModesRuleset(this, beatmap, mods);

        public override IBeatmapConverter CreateBeatmapConverter(IBeatmap beatmap) => new AllModesBeatmapConverter(beatmap, this);

        public override DifficultyCalculator CreateDifficultyCalculator(IWorkingBeatmap beatmap) => new AllModesDifficultyCalculator(RulesetInfo, beatmap);

        public override ScoreProcessor CreateScoreProcessor() => new AllModesScoreProcessor(this);

        public override HealthProcessor CreateHealthProcessor(double drainStartTime) => new AllModesHealthProcessor(drainStartTime);

        public override Drawable CreateIcon() => new SpriteIcon { Icon = FontAwesome.Solid.LayerGroup };

        /// <summary>
        /// Everything there is to hit in each mode, as that mode plays it: what's scored. The map's own objects only say when there's something.
        /// </summary>
        public static IBeatmap PlayableObjectsOf(IBeatmap beatmap, IReadOnlyList<Mod>? mods)
        {
            if (beatmap.ModeBeatmaps.Count == 0)
                return beatmap;

            var all = new Beatmap<HitObject> { BeatmapInfo = beatmap.BeatmapInfo, ControlPointInfo = beatmap.ControlPointInfo, Difficulty = beatmap.Difficulty, Breaks = beatmap.Breaks };
            all.HitObjects.AddRange(PlayableModes(beatmap, mods).SelectMany(m => m.playable.HitObjects).OrderBy(h => h.StartTime));
            return all;
        }

        /// <summary>
        /// The mode one of <see cref="IBeatmap.ModeBeatmaps"/> plays in.
        /// </summary>
        public static RulesetInfo ModeOf(Beatmap map) => map.PlaysIn ?? map.BeatmapInfo.Ruleset;

        private static readonly ConditionalWeakTable<IBeatmap, IReadOnlyList<(Ruleset ruleset, IBeatmap playable, Mod[] mods)>> playable_modes = new ConditionalWeakTable<IBeatmap, IReadOnlyList<(Ruleset, IBeatmap, Mod[])>>();

        /// <summary>
        /// Each mode's map as that mode plays it, with that mode's own mods. Made once for a map by whatever needs it first (the playfield), so the score counts the very same notes.
        /// </summary>
        public static IReadOnlyList<(Ruleset ruleset, IBeatmap playable, Mod[] mods)> PlayableModes(IBeatmap beatmap, IReadOnlyList<Mod>? mods)
        {
            if (playable_modes.TryGetValue(beatmap, out var known))
                return known;

            var keys = KeysOf(beatmap);

            var result = beatmap.ModeBeatmaps.Select((map, index) =>
            {
                var info = ModeOf(map);
                var ruleset = info.CreateInstance();
                string key = keys[index];
                var modeMods = (mods ?? Array.Empty<Mod>()).OfType<IHasModeMods>().SelectMany(m => m.ModsFor(ruleset, key)).ToArray();

                // Named as the map, apart for each mode (and each key layout), so each one's practice record is its own.
                map.BeatmapInfo.MD5Hash = $"{beatmap.BeatmapInfo.MD5Hash}-{key}";
                map.BeatmapInfo.Metadata = beatmap.BeatmapInfo.Metadata;
                map.BeatmapInfo.DifficultyName = $"{beatmap.BeatmapInfo.DifficultyName} ({ruleset.Description}{(key == ruleset.ShortName ? string.Empty : $" {LayoutOf(map)}")})";

                return (ruleset, new FlatWorkingBeatmap(map).GetPlayableBeatmap(info, modeMods), modeMods);
            }).ToList();

            playable_modes.AddOrUpdate(beatmap, result);
            return result;
        }

        /// <summary>
        /// The name of each of a map's <see cref="IBeatmap.ModeBeatmaps"/>: its mode's short name, and where a mode has more than one (mania's key layouts) the keys too, like "mania7K".
        /// </summary>
        public static IReadOnlyList<string> KeysOf(IBeatmap beatmap)
        {
            var modes = beatmap.ModeBeatmaps.Select(m => ModeOf(m).ShortName).ToList();
            return beatmap.ModeBeatmaps.Select((map, i) => modes.Count(m => m == modes[i]) > 1 ? modes[i] + LayoutOf(map) : modes[i]).ToList();
        }

        /// <summary>
        /// A mania map's keys, like "7K": its circle size is its number of keys.
        /// </summary>
        public static string LayoutOf(IBeatmap map) => $"{(int)Math.Round(map.Difficulty.CircleSize)}K";

        private static IReadOnlyList<Ruleset>? modes;

        /// <summary>
        /// osu!, taiko, catch and mania, in that order.
        /// </summary>
        public static IReadOnlyList<Ruleset> Modes => modes ?? findModes();

        private static readonly string[] mode_assemblies = { "osu.Game.Rulesets.Osu", "osu.Game.Rulesets.Taiko", "osu.Game.Rulesets.Catch", "osu.Game.Rulesets.Mania" };

        private static IReadOnlyList<Ruleset> findModes()
        {
            var found = new List<Ruleset>();

            foreach (string name in mode_assemblies)
            {
                try
                {
                    var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name) ?? Assembly.Load(name);
                    var type = assembly.GetTypes().FirstOrDefault(t => t.IsSubclassOf(typeof(Ruleset)) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null);

                    if (type != null)
                        found.Add((Ruleset)Activator.CreateInstance(type)!);
                }
                catch (Exception e) when (e is IOException or BadImageFormatException or ReflectionTypeLoadException)
                {
                }
            }

            found = found.OrderBy(r => r.RulesetInfo.OnlineID).ToList();

            if (found.Count == mode_assemblies.Length)
                modes = found;

            return found;
        }

        /// <summary>
        /// A map of one mode, played whole in every mode it can be turned into, one after another (laps): osu!, taiko, catch, then mania, whatever mode it was made for.
        /// Any map saved the usual way can be turned into all four.
        /// </summary>
        /// <param name="original">The map.</param>
        /// <param name="shuffle">With <see cref="AllModesModRandomModes"/>: the modes in a random order.</param>
        /// <param name="leftOut">Modes left out (<see cref="AllModesModLeaveOut"/>), by their online ID, unless the map can't be played in any other.</param>
        /// <returns>A map for each mode, in the order they play.</returns>
        public static IReadOnlyList<Beatmap> SplitIntoModes(IBeatmap original, Random? shuffle = null, IReadOnlyCollection<int>? leftOut = null)
        {
            var objects = original.HitObjects.OrderBy(h => h.StartTime).ToList();
            int own = original.BeatmapInfo.Ruleset.OnlineID;
            var targets = Modes.Where(m => m.RulesetInfo.OnlineID == own || m.CreateBeatmapConverter(original).CanConvert()).Select(m => m.RulesetInfo).ToArray();

            if (leftOut != null && targets.Any(t => !leftOut.Contains(t.OnlineID)))
                targets = targets.Where(t => !leftOut.Contains(t.OnlineID)).ToArray();

            if (targets.Length == 0)
                targets = new[] { original.BeatmapInfo.Ruleset };

            if (objects.Count == 0)
                return Array.Empty<Beatmap>();

            shuffle?.Shuffle(targets);

            return targets.Select(target =>
            {
                var map = new Beatmap
                {
                    BeatmapInfo = original.BeatmapInfo.Clone(),
                    ControlPointInfo = original.ControlPointInfo,
                    Difficulty = difficultyIn(original, target),
                    Breaks = original.Breaks,
                    PlaysIn = target,
                };

                var notes = placed(own == 3 && target.OnlineID != 3 ? oneAtATime(asTaps(objects, original), target) : objects, original, target, map.Difficulty);
                map.HitObjects.AddRange(own is 1 or 3 && target.OnlineID is 0 or 2 ? CircleNumbers.For(notes, original.ControlPointInfo) : notes);
                return map;
            }).ToList();
        }

        /// <summary>
        /// A mania map's circle size is its number of keys: in osu! and catch it would make the notes tiny, so those get the game's usual size.
        /// </summary>
        private static BeatmapDifficulty difficultyIn(IBeatmap original, RulesetInfo target)
        {
            var difficulty = original.Difficulty.Clone();

            if (original.BeatmapInfo.Ruleset.OnlineID == 3 && target.OnlineID is 0 or 2)
                difficulty.CircleSize = IBeatmapDifficultyInfo.DEFAULT_DIFFICULTY;

            return difficulty;
        }

        /// <summary>
        /// A mania long note, in another mode, as a note to hit where it starts: the other modes would make it a spinner, a drum swell or a banana shower.
        /// </summary>
        // A mania chord can't be played as circles or fruit in different places at once: its first note stays, as taiko's own conversion keeps it (as a big note).
        private static IEnumerable<HitObject> oneAtATime(IEnumerable<HitObject> objects, RulesetInfo target) =>
            target.OnlineID is 0 or 2 ? objects.GroupBy(h => h.StartTime).Select(chord => chord.First()) : objects;

        // A taiko or mania map has no places for osu!'s circles: mania's notes are in a row (their columns), taiko's all on one spot.
        // So each note gets a direction from the middle: a mania column its own (the left columns up and to the left, round to the right ones),
        // in taiko dons on the left and kats on the right, higher or lower by where in the measure the note is.
        // How far out goes by the time since the note before: a beat or more reaches the edge, faster notes stay closer together.
        // A trill becomes jumps back and forth, a roll goes round, a jack stays on its spot.
        private static IEnumerable<HitObject> placed(IEnumerable<HitObject> objects, IBeatmap original, RulesetInfo target, IBeatmapDifficultyInfo difficulty)
        {
            int own = original.BeatmapInfo.Ruleset.OnlineID;

            if (target.OnlineID != 0 || own is not (1 or 3))
                return objects;

            // The playfield osu! maps are made for, less a circle's radius at the edges.
            var middle = new Vector2(256, 192);
            float radius = 32 * (1 - 0.7f * (difficulty.CircleSize - 5) / 5);
            var reach = middle - new Vector2(radius);
            double? lastEnd = null;
            var result = new List<HitObject>();

            foreach (var h in objects.OrderBy(h => h.StartTime))
            {
                double gap = lastEnd == null ? double.PositiveInfinity : h.StartTime - lastEnd.Value;
                lastEnd = h.GetEndTime();

                if (h is not ConvertHitCircle circle)
                {
                    result.Add(h);
                    continue;
                }

                var timing = original.ControlPointInfo.TimingPointAt(h.StartTime);
                double angle;

                if (own == 3)
                    angle = Math.PI * 1.5 - Math.Clamp(circle.Position.X / 512, 0, 1) * Math.PI * 2;
                else
                {
                    int beats = timing.TimeSignature.Numerator;
                    double measure = (h.StartTime - timing.Time) / (timing.BeatLength * beats);
                    // Off the very top and bottom, so a don and a kat on the same beat aren't on the same spot.
                    double down = ((measure - Math.Floor(measure)) * beats + 0.5) / (beats + 1);
                    bool kat = h.Samples.Any(s => s.Name == HitSampleInfo.HIT_CLAP || s.Name == HitSampleInfo.HIT_WHISTLE);
                    angle = Math.PI * 1.5 + (kat ? 1 : -1) * down * Math.PI;
                }

                float distance = (float)Math.Min(1, gap / timing.BeatLength);

                result.Add(new ConvertHitCircle
                {
                    StartTime = h.StartTime,
                    Position = middle + new Vector2((float)Math.Cos(angle) * reach.X, (float)Math.Sin(angle) * reach.Y) * distance,
                    NewCombo = circle.NewCombo,
                    ComboOffset = circle.ComboOffset,
                    Samples = h.Samples,
                });
            }

            return result;
        }

        /// <summary>
        /// Mania long notes in another mode. One alone, a beat long at least with nothing else starting until it ends, stays long: up to a measure a slider
        /// (a drum roll in taiko, a juice stream in catch), going back and forth when it's too long for one pass; longer a spinner, a drum swell or a banana shower.
        /// The others become notes to hit where they start, as those can't be played along with other notes.
        /// </summary>
        private static IEnumerable<HitObject> asTaps(IEnumerable<HitObject> objects, IBeatmap original)
        {
            var all = objects.ToList();
            double[] starts = all.Select(h => h.StartTime).ToArray();

            return all.Select(h => h is IHasDuration && h.GetEndTime() - h.StartTime >= original.ControlPointInfo.TimingPointAt(h.StartTime).BeatLength
                                                     && starts.Count(t => t >= h.StartTime && t <= h.GetEndTime()) == 1
                ? asSlider(h, original)
                : asTap(h));
        }

        private static HitObject asSlider(HitObject hitObject, IBeatmap original)
        {
            var timing = original.ControlPointInfo.TimingPointAt(hitObject.StartTime);
            double duration = hitObject.GetEndTime() - hitObject.StartTime;

            if (hitObject is not ConvertHitObject hold || duration > timing.BeatLength * timing.TimeSignature.Numerator)
                return hitObject;

            // How fast it'll move, in osu! pixels a millisecond, and as long a pass as fits well in the playfield: going back as often as it takes.
            double velocity = 100 * original.Difficulty.SliderMultiplier / timing.BeatLength;
            int spans = Math.Max(1, (int)Math.Ceiling(duration * velocity / longest_slider_pass));
            double length = duration * velocity / spans;

            return new ConvertSlider
            {
                StartTime = hold.StartTime,
                Position = hold.Position,
                NewCombo = hold.NewCombo,
                Samples = hold.Samples,
                // Towards the middle, so it stays in the playfield.
                Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(hold.Position.X > 256 ? -(float)length : (float)length, 0) }, length),
                RepeatCount = spans - 1,
                NodeSamples = Enumerable.Range(0, spans + 1).Select(_ => (IList<HitSampleInfo>)hold.Samples.ToList()).ToList(),
            };
        }

        /// <summary>
        /// The longest pass of a slider made from a mania long note, in osu! pixels: about half the playfield's height.
        /// </summary>
        private const double longest_slider_pass = 200;

        private static HitObject asTap(HitObject hitObject)
        {
            if (hitObject is not ConvertHitObject hold || hitObject is not IHasDuration)
                return hitObject;

            return new ConvertHitCircle
            {
                StartTime = hold.StartTime,
                Position = hold.Position,
                NewCombo = hold.NewCombo,
                Samples = hold.Samples,
            };
        }

    }

    /// <summary>
    /// Only in all modes: the modes take turns in a random order, so any of them can come first or next.
    /// </summary>
    public class AllModesModRandomModes : Mod, IApplicableToBeatmapConverter
    {
        public override string Name => "Random Modes";
        public override string Acronym => "RM";
        public override LocalisableString Description => "The map is played through in each mode in a random order: any mode can come first or next.";
        public override ModType Type => ModType.Conversion;
        public override IconUsage? Icon => FontAwesome.Solid.Random;
        public override double ScoreMultiplier => 1;

        public void ApplyToBeatmapConverter(IBeatmapConverter beatmapConverter)
        {
            if (beatmapConverter is AllModesBeatmapConverter converter)
                converter.Shuffle = new Random();
        }
    }

    /// <summary>
    /// Only in all modes: a mode is left out of the play. At most <see cref="MOST_LEFT_OUT"/> of the four at once, so there are always modes to switch between.
    /// </summary>
    public abstract class AllModesModLeaveOut : Mod, IApplicableToBeatmapConverter, IModWithPickLimit
    {
        public const int MOST_LEFT_OUT = 2;

        public static IEnumerable<Mod> All => new Mod[] { new AllModesModNoOsu(), new AllModesModNoTaiko(), new AllModesModNoCatch(), new AllModesModNoMania() };

        /// <summary>
        /// The mode left out, by its online ID.
        /// </summary>
        public abstract int Mode { get; }

        protected abstract string ModeName { get; }

        public override string Name => $"No {ModeName}";
        public override LocalisableString Description => $"Leaves {ModeName} out: the map plays in the other modes only. At most {MOST_LEFT_OUT} modes can be left out.";
        public override ModType Type => ModType.Conversion;
        public override double ScoreMultiplier => 1;

        public string PickGroup => nameof(AllModesModLeaveOut);
        public int MostPicked => MOST_LEFT_OUT;

        public void ApplyToBeatmapConverter(IBeatmapConverter beatmapConverter)
        {
            if (beatmapConverter is AllModesBeatmapConverter converter)
                converter.LeftOut.Add(Mode);
        }
    }

    public class AllModesModNoOsu : AllModesModLeaveOut
    {
        public override int Mode => 0;
        protected override string ModeName => "osu!";
        public override string Acronym => "XO";
    }

    public class AllModesModNoTaiko : AllModesModLeaveOut
    {
        public override int Mode => 1;
        protected override string ModeName => "taiko";
        public override string Acronym => "XT";
    }

    public class AllModesModNoCatch : AllModesModLeaveOut
    {
        public override int Mode => 2;
        protected override string ModeName => "catch";
        public override string Acronym => "XC";
    }

    public class AllModesModNoMania : AllModesModLeaveOut
    {
        public override int Mode => 3;
        protected override string ModeName => "mania";
        public override string Acronym => "XM";
    }

    public class AllModesModNoFail : ModNoFail
    {
        public override Type[] IncompatibleMods => base.IncompatibleMods.Concat(AllModesMods.IncompatibleWith(Acronym)).ToArray();
    }

    public class AllModesBeatmapConverter : BeatmapConverter<HitObject>
    {
        public AllModesBeatmapConverter(IBeatmap beatmap, Ruleset ruleset)
            : base(beatmap, ruleset)
        {
        }

        // A map of parts of every mode, or any map of the four modes: it's split into parts for the modes it can be turned into.
        /// <summary>
        /// Set by <see cref="AllModesModRandomModes"/>.
        /// </summary>
        public Random? Shuffle { get; set; }

        /// <summary>
        /// Modes left out by their online ID: set by <see cref="AllModesModLeaveOut"/>.
        /// </summary>
        public HashSet<int> LeftOut { get; } = new HashSet<int>();

        public override bool CanConvert() => Beatmap.ModeBeatmaps.Count > 0 || (Beatmap.BeatmapInfo.Ruleset.OnlineID is >= 0 and <= 3 && AllModesRuleset.Modes.Count > 0);

        protected override Beatmap<HitObject> ConvertBeatmap(IBeatmap original, CancellationToken cancellationToken)
        {
            var beatmap = base.ConvertBeatmap(original, cancellationToken);

            if (original.ModeBeatmaps.Count == 0)
            {
                beatmap.ModeBeatmaps = AllModesRuleset.SplitIntoModes(original, Shuffle, LeftOut);
            }
            else if (LeftOut.Count > 0)
                leaveOut(beatmap);

            return beatmap;
        }

        // A map of parts of every mode: the parts of modes left out become breaks, which can be skipped.
        private void leaveOut(Beatmap<HitObject> beatmap)
        {
            var kept = beatmap.ModeBeatmaps.Where(m => !LeftOut.Contains(AllModesRuleset.ModeOf(m).OnlineID)).ToList();

            if (kept.Count == 0 || kept.Count == beatmap.ModeBeatmaps.Count)
                return;

            var keptObjects = kept.SelectMany(m => m.HitObjects).OrderBy(h => h.StartTime).ToList();
            var keptTimes = keptObjects.Select(h => h.StartTime).ToHashSet();
            var leftOutTimes = beatmap.ModeBeatmaps.Except(kept).SelectMany(m => m.HitObjects).Select(h => h.StartTime).Order().ToList();

            beatmap.ModeBeatmaps = kept;
            beatmap.PracticeParts = kept.SelectMany(m => m.PracticeParts).OrderBy(p => p.At).ToList();
            beatmap.HitObjects = beatmap.HitObjects.Where(h => keptTimes.Contains(h.StartTime)).ToList();

            // As the editor makes breaks: from a little after the last note to two beats before the next.
            for (int i = 1; i < keptObjects.Count; i++)
            {
                double end = keptObjects.Take(i).Max(h => h.GetEndTime());
                double next = keptObjects[i].StartTime;

                if (!leftOutTimes.Any(t => t > end && t < next))
                    continue;

                var period = new BreakPeriod(end + BreakPeriod.GAP_BEFORE_BREAK, next - Math.Max(BreakPeriod.GAP_AFTER_BREAK, beatmap.ControlPointInfo.TimingPointAt(next).BeatLength * 2));

                if (period.HasEffect)
                    beatmap.Breaks.Add(period);
            }
        }

        protected override IEnumerable<HitObject> ConvertHitObject(HitObject original, IBeatmap beatmap, CancellationToken cancellationToken)
        {
            yield return original;
        }
    }

    /// <summary>
    /// No star rating: what's hard is the player's own, and differs in each mode.
    /// </summary>
    public class AllModesDifficultyCalculator : DifficultyCalculator
    {
        public AllModesDifficultyCalculator(IRulesetInfo ruleset, IWorkingBeatmap beatmap)
            : base(ruleset, beatmap)
        {
        }

        // The map's own stars, so the song list keeps its order.
        protected override DifficultyAttributes CreateDifficultyAttributes(IBeatmap beatmap, Mod[] mods, Skill[] skills) => new DifficultyAttributes(mods, beatmap.BeatmapInfo.StarRating);

        protected override IEnumerable<DifficultyHitObject> CreateDifficultyHitObjects(IBeatmap beatmap, Mod[] mods) => Enumerable.Empty<DifficultyHitObject>();

        protected override Skill[] CreateSkills(IBeatmap beatmap, Mod[] mods) => Array.Empty<Skill>();
    }

    public partial class AllModesScoreProcessor : ScoreProcessor
    {
        public AllModesScoreProcessor(Ruleset ruleset)
            : base(ruleset)
        {
        }

        public override void ApplyBeatmap(IBeatmap beatmap) => base.ApplyBeatmap(AllModesRuleset.PlayableObjectsOf(beatmap, Mods.Value));
    }

    public partial class AllModesHealthProcessor : DrainingHealthProcessor
    {
        public AllModesHealthProcessor(double drainStartTime)
            : base(drainStartTime)
        {
        }

        private double? lastFrameTime;

        // This runs on the song's clock, not on a mode's frame-stable one, and a jump of the song's time (a rewind, a lap starting over) may come with no elapsed time.
        // Every jump back has to give back what it drained, or each rewind drains the same stretch again.
        protected override double PreviousFrameTime => lastFrameTime ?? Time.Current;

        protected override void Update()
        {
            base.Update();
            lastFrameTime = Time.Current;
        }

        /// <summary>
        /// The slowest drain of one mode played alone.
        /// </summary>
        private double? oneMode;

        // A map played through in each mode has every mode's notes at the same times of the song, but only one mode's are played at a time:
        // from all of them together it drained four times too fast, and the screen went red with no miss (2026-12-18).
        public override void ApplyBeatmap(IBeatmap beatmap)
        {
            oneMode = null;

            if (beatmap.ModeBeatmaps.Count > 0)
            {
                double slowest = double.MaxValue;

                foreach (var mode in AllModesRuleset.PlayableModes(beatmap, null))
                {
                    var alone = new Beatmap<HitObject> { BeatmapInfo = beatmap.BeatmapInfo, ControlPointInfo = beatmap.ControlPointInfo, Difficulty = beatmap.Difficulty, Breaks = beatmap.Breaks };
                    alone.HitObjects.AddRange(mode.playable.HitObjects);
                    base.ApplyBeatmap(alone);
                    slowest = Math.Min(slowest, DrainRate);
                }

                oneMode = slowest;
            }

            base.ApplyBeatmap(AllModesRuleset.PlayableObjectsOf(beatmap, null));
        }

        protected override double ComputeDrainRate() => Math.Min(base.ComputeDrainRate(), oneMode ?? double.MaxValue);
    }
}
