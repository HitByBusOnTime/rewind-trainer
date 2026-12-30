// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Scoring;
using osu.Game.Scoring;
using osu.Game.Screens.Play;

namespace osu.Game.Rulesets.AllModes
{
    /// <summary>
    /// A mod that is played in each game mode by that mode's own mod of the same name.
    /// </summary>
    public interface IHasModeMods
    {
        /// <summary>
        /// The mods a game mode plays this with, made once for each mode.
        /// </summary>
        /// <param name="ruleset">The mode.</param>
        /// <param name="key">Which of the map's modes it is (<see cref="AllModesRuleset.KeysOf"/>): one mode may have more than one, like mania's key layouts.</param>
        IEnumerable<Mod> ModsFor(Ruleset ruleset, string key);

        /// <summary>
        /// All of them so far.
        /// </summary>
        IEnumerable<Mod> ModeMods { get; }

        /// <summary>
        /// Called when another mode takes over, with its key (<see cref="AllModesRuleset.KeysOf"/>).
        /// </summary>
        void Playing(string key);
    }

    public abstract class AllModesMod : Mod, IHasModeMods, IApplicableToTrack, IApplicableFailOverride,
                                        IApplicableToScoreProcessor, IApplicableToHealthProcessor, IApplicableToPlayer, IApplicableToHUD
    {
        public override IconUsage? Icon => FontAwesome.Solid.History;

        public override ModType Type => ModType.DifficultyReduction;

        public override double ScoreMultiplier => 1;

        // Not with a mod that any mode doesn't play it with.
        public override Type[] IncompatibleMods => AllModesMods.IncompatibleWith(Acronym);

        public override LocalisableString Description => $"{Name}, in every mode with that mode's own rules.";

        private readonly Dictionary<string, Mod> modes = new Dictionary<string, Mod>();

        /// <summary>
        /// What each mode's mod does to the music. Only the one playing now is heard.
        /// </summary>
        private readonly Dictionary<string, AudioAdjustments> music = new Dictionary<string, AudioAdjustments>();

        private readonly BindableDouble tempo = new BindableDouble(1);
        private readonly BindableDouble frequency = new BindableDouble(1);
        private IBindable<double>? playingTempo;
        private IBindable<double>? playingFrequency;
        private bool appliedToTrack;

        public IEnumerable<Mod> ModsFor(Ruleset ruleset, string key)
        {
            if (!modes.TryGetValue(key, out var mod))
            {
                mod = modes[key] = CreateFor(ruleset)!;

                if (mod == null)
                    return Array.Empty<Mod>();

                // A mode's own last part isn't the end of the map. Where parts take turns it goes back once all of them are over (ComingBackInTurn).
                if (mod is ModRewind rewind)
                    rewind.MayLeaveSpots = false;

                if (appliedToTrack)
                    applyToMusic(key, mod);
            }

            return mod == null ? Array.Empty<Mod>() : new[] { mod };
        }

        /// <summary>
        /// A mode's own mod for this, with its default settings.
        /// </summary>
        protected virtual Mod? CreateFor(Ruleset ruleset) => ruleset.CreateModFromAcronym(Acronym);

        public IEnumerable<Mod> ModeMods => modes.Values.Where(m => m != null);

        public void ApplyToTrack(IAdjustableAudioComponent track)
        {
            appliedToTrack = true;
            track.AddAdjustment(AdjustableProperty.Tempo, tempo);
            track.AddAdjustment(AdjustableProperty.Frequency, frequency);

            foreach (var (name, mod) in modes)
            {
                if (mod != null)
                    applyToMusic(name, mod);
            }

            // The first mode was playing before the music was there.
            if (playing != null)
                Playing(playing);
        }

        private void applyToMusic(string shortName, Mod mod)
        {
            if (mod is not IApplicableToTrack toTrack || music.ContainsKey(shortName))
                return;

            var adjustments = music[shortName] = new AudioAdjustments();
            toTrack.ApplyToTrack(adjustments);
        }

        private string? playing;

        public void Playing(string key)
        {
            playing = key;
            playingTempo?.UnbindAll();
            playingFrequency?.UnbindAll();

            if (!music.TryGetValue(key, out var adjustments))
            {
                tempo.Value = frequency.Value = 1;
                return;
            }

            playingTempo = adjustments.AggregateTempo.GetBoundCopy();
            playingTempo.BindValueChanged(t => tempo.Value = t.NewValue, true);
            playingFrequency = adjustments.AggregateFrequency.GetBoundCopy();
            playingFrequency.BindValueChanged(f => frequency.Value = f.NewValue, true);
        }

        public bool PerformFail() => ModeMods.OfType<IApplicableFailOverride>().All(m => m.PerformFail());

        public bool RestartOnFail => ModeMods.OfType<IApplicableFailOverride>().Any(m => m.RestartOnFail);

        // What the game gives the mod itself, each mode's mod gets.
        public void ApplyToScoreProcessor(ScoreProcessor scoreProcessor)
        {
            foreach (var mod in ModeMods.OfType<IApplicableToScoreProcessor>())
                mod.ApplyToScoreProcessor(scoreProcessor);
        }

        public ScoreRank AdjustRank(ScoreRank rank, double accuracy) => ModeMods.OfType<IApplicableToScoreProcessor>().Aggregate(rank, (r, m) => m.AdjustRank(r, accuracy));

        public void ApplyToHealthProcessor(HealthProcessor healthProcessor)
        {
            foreach (var mod in ModeMods.OfType<IApplicableToHealthProcessor>())
                mod.ApplyToHealthProcessor(healthProcessor);
        }

        public void ApplyToPlayer(Player player)
        {
            foreach (var mod in ModeMods.OfType<IApplicableToPlayer>())
                mod.ApplyToPlayer(player);
        }

        public void ApplyToHUD(HUDOverlay overlay)
        {
            foreach (var mod in ModeMods.OfType<IApplicableToHUD>())
                mod.ApplyToHUD(overlay);
        }
    }

    /// <summary>
    /// One of a mode's own mods, in a map of that mode that switches between key layouts (2026-12-19, the mania Practice map: "i want just 1 map that switches when a section
    /// its finished to the key layout of the section"). Each layout plays with its own copy, with the player's settings, as each mode does in a map of every mode.
    /// </summary>
    public class LayoutMod : AllModesMod
    {
        public readonly Mod Mod;

        public LayoutMod(Mod mod)
        {
            Mod = mod;
        }

        public override string Name => Mod.Name;
        public override string Acronym => Mod.Acronym;
        public override IconUsage? Icon => Mod.Icon;
        public override ModType Type => Mod.Type;
        public override double ScoreMultiplier => Mod.ScoreMultiplier;
        public override LocalisableString Description => Mod.Description;
        public override Type[] IncompatibleMods => Mod.IncompatibleMods;

        // Only the player's own choice has to be right, and they choose the mod itself.
        public override Type[] RequiredMods => Array.Empty<Type>();

        protected override Mod CreateFor(Ruleset ruleset) => Mod.DeepClone();

        public override Mod DeepClone() => new LayoutMod(Mod.DeepClone());

        /// <summary>
        /// The mods to play a map with: for one that switches between key layouts of its own mode, a <see cref="LayoutMod"/> for each.
        /// A map of every mode has its own mods for that (<see cref="AllModesMods"/>).
        /// </summary>
        public static Mod[] For(IBeatmap beatmap, IRulesetInfo ruleset, Mod[] mods)
            => beatmap.ModeBeatmaps.Count == 0 || ruleset.ShortName == AllModesRuleset.SHORT_NAME ? mods : mods.Select(m => (Mod)new LayoutMod(m)).ToArray();

        /// <summary>
        /// The player's own mods, as they chose them.
        /// </summary>
        public static IEnumerable<Mod> Unwrap(IEnumerable<Mod> mods) => mods.Select(m => m is LayoutMod layout ? layout.Mod : m);
    }

    /// <summary>
    /// Any other mod of the four modes, played by each mode that has it, with its default settings.
    /// </summary>
    public class AllModesModOf<T> : AllModesMod
        where T : Mod, new()
    {
        private static readonly T inner = new T();

        public override string Name => inner.Name;
        public override string Acronym => inner.Acronym;
        public override IconUsage? Icon => inner.Icon;
        public override ModType Type => inner.Type;
        public override double ScoreMultiplier => inner.ScoreMultiplier;
        public override LocalisableString Description => $"{inner.Description} In {AllModesMods.ModesWith(Acronym)}.";
    }

    /// <summary>
    /// The mods of all four modes, one for each name.
    /// </summary>
    public static class AllModesMods
    {
        private static IReadOnlyList<Mod>? all;
        private static Dictionary<string, Type[]> incompatible = new Dictionary<string, Type[]>();
        private static Dictionary<string, string> modesWith = new Dictionary<string, string>();

        public static IReadOnlyList<Mod> All => all ?? build();

        public static Type[] IncompatibleWith(string acronym)
        {
            _ = All;
            return incompatible.TryGetValue(acronym, out var types) ? types : Array.Empty<Type>();
        }

        public static string ModesWith(string acronym)
        {
            _ = All;
            return modesWith.TryGetValue(acronym, out string? modes) ? modes : string.Empty;
        }

        // Autoplay and Cinema would need a replay of each mode; settings would need passing on to each mode's mod.
        private static bool playable(Mod mod) => mod.UserPlayable && mod.HasImplementation && mod.Type != ModType.System && mod is not ModAutoplay && !mod.RequiresConfiguration;

        private static IReadOnlyList<Mod> build()
        {
            var modes = AllModesRuleset.Modes;
            var modsOf = modes.Select(r => r.CreateAllMods().Where(playable).ToList()).ToList();
            var own = new Mod[] { new AllModesModNoFail(), new AllModesModRewindOnMiss(), new AllModesModRewindOnNotSS(), new AllModesModRewindOverloadOnMiss(), new AllModesModRewindOverloadOnNotSS(), new AllModesModRewindRandom() }
                .ToDictionary(m => m.Acronym);
            var wrappers = new Dictionary<string, Mod>();

            foreach (var mod in modsOf.SelectMany(m => m))
            {
                if (wrappers.ContainsKey(mod.Acronym))
                    continue;

                if (own.TryGetValue(mod.Acronym, out var ours))
                {
                    wrappers[mod.Acronym] = ours;
                    continue;
                }

                try
                {
                    wrappers[mod.Acronym] = (Mod)Activator.CreateInstance(typeof(AllModesModOf<>).MakeGenericType(mod.GetType()))!;
                }
                catch (ArgumentException)
                {
                    // No way to make one without settings.
                }
            }

            var newIncompatible = new Dictionary<string, Type[]>();

            foreach (string acronym in wrappers.Keys)
            {
                newIncompatible[acronym] = modsOf.SelectMany(list => list.Where(a => a.Acronym == acronym)
                                                                       .SelectMany(a => list.Where(b => b.Acronym != acronym && incompatibleWith(a, b))))
                                                 .Select(b => b.Acronym).Distinct()
                                                 .Where(wrappers.ContainsKey)
                                                 .Select(b => wrappers[b].GetType()).ToArray();
            }

            incompatible = newIncompatible;
            modesWith = wrappers.Keys.ToDictionary(a => a, a => string.Join(", ", modes.Where((_, i) => modsOf[i].Any(m => m.Acronym == a)).Select(r => r.Description)));

            var result = wrappers.Values.ToList();

            if (modes.Count == 4)
                all = result;

            return result;
        }

        private static bool incompatibleWith(Mod a, Mod b) => a.IncompatibleMods.Any(t => t.IsInstanceOfType(b)) || b.IncompatibleMods.Any(t => t.IsInstanceOfType(a));
    }

    public class AllModesModRewindOnMiss : AllModesMod
    {
        public override string Name => "Rewind on Miss";
        public override string Acronym => "RW";
    }

    public class AllModesModRewindOnNotSS : AllModesMod
    {
        public override string Name => "Rewind on Not SS";
        public override string Acronym => "RS";
    }

    public class AllModesModRewindOverloadOnMiss : AllModesMod
    {
        public override string Name => "Rewind Overload on Miss";
        public override string Acronym => "RO";
    }

    public class AllModesModRewindOverloadOnNotSS : AllModesMod
    {
        public override string Name => "Rewind Overload on Not SS";
        public override string Acronym => "OS";
    }

    public class AllModesModRewindRandom : AllModesMod
    {
        public override string Name => ModRewindRandom.NAME;
        public override string Acronym => ModRewindRandom.ACRONYM;
        public override IconUsage? Icon => FontAwesome.Solid.Random;

        public override Type[] RequiredMods => new[] { typeof(AllModesModRewindOnMiss), typeof(AllModesModRewindOnNotSS), typeof(AllModesModRewindOverloadOnMiss), typeof(AllModesModRewindOverloadOnNotSS) };
    }
}
