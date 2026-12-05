// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Configuration;
using osu.Game.Online.API;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Utils;

namespace osu.Game.Overlays.Mods
{
    /// <summary>
    /// Remembers the selected mods, with their settings, for each mode on its own, and keeps them between launches.
    /// Changing mode brings back the mods last picked in that mode, so osu! mods stay osu!'s and mania mods stay mania's.
    /// </summary>
    public partial class SelectedModsMemory : Component
    {
        public const string FILENAME = "selected-mods.json";

        [Resolved]
        private Bindable<IReadOnlyList<Mod>> selectedMods { get; set; } = null!;

        [Resolved]
        private Bindable<RulesetInfo> ruleset { get; set; } = null!;

        [Resolved]
        private Storage storage { get; set; } = null!;

        private ModSettingChangeTracker? settingTracker;

        /// <summary>
        /// The mods remembered for each mode, by the mode's short name.
        /// </summary>
        private Dictionary<string, List<APIMod>> memory = new Dictionary<string, List<APIMod>>();

        /// <summary>
        /// The mode the selected mods belong to. While the game changes mode they are still the old mode's mods for a moment,
        /// and they aren't remembered until the new mode's mods are in.
        /// </summary>
        private string modsMode = string.Empty;

        protected override void LoadComplete()
        {
            base.LoadComplete();

            try
            {
                memory = Read(storage);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Couldn't read the mods selected last time");
            }

            modsMode = ruleset.Value.ShortName;

            if (!selectedMods.Disabled && selectedMods.Value.Count == 0)
                restore();

            selectedMods.BindValueChanged(mods =>
            {
                settingTracker?.Dispose();
                settingTracker = new ModSettingChangeTracker(mods.NewValue) { SettingChanged = _ => save() };
                save();
            }, true);

            // Waits until the game has finished changing mode: it carries the old mode's mods across, and the mod menu still lists the old mode's mods
            // for a moment, dropping any of the new mode's picked before then. The mods remembered for the new mode go in after all that.
            ruleset.BindValueChanged(_ => Scheduler.AddOnce(followMode));
            selectedMods.BindDisabledChanged(_ => Scheduler.AddOnce(followMode));
        }

        private void followMode()
        {
            if (selectedMods.Disabled || ruleset.Value.ShortName == modsMode)
                return;

            modsMode = ruleset.Value.ShortName;

            // Nothing remembered for this mode yet: keep what the game carried across, and remember that.
            if (!restore())
                save();
        }

        /// <summary>
        /// Selects the mods remembered for the current mode. False if there are none.
        /// </summary>
        private bool restore()
        {
            List<Mod>? mods;

            try
            {
                mods = ModsFor(memory, ruleset.Value.CreateInstance());
            }
            catch (Exception e)
            {
                Logger.Error(e, $"Couldn't restore the mods selected in {modsMode}");
                return false;
            }

            if (mods == null)
                return false;

            selectedMods.Value = mods;
            return true;
        }

        private void save()
        {
            if (ruleset.Value.ShortName != modsMode)
                return;

            try
            {
                memory[modsMode] = selectedMods.Value.Select(m => new APIMod(m)).ToList();
                Write(storage, memory);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Couldn't save the selected mods");
            }
        }

        /// <summary>
        /// The mods remembered for each mode, by the mode's short name.
        /// </summary>
        public static Dictionary<string, List<APIMod>> Read(Storage storage)
        {
            var memory = new Dictionary<string, List<APIMod>>();

            if (!storage.Exists(FILENAME))
                return memory;

            string json;

            using (var stream = storage.GetStream(FILENAME))
            using (var reader = new StreamReader(stream))
                json = reader.ReadToEnd();

            var saved = JsonConvert.DeserializeObject<SavedMods>(json);

            if (saved?.Modes != null)
            {
                foreach (var (mode, mods) in saved.Modes)
                {
                    if (mods != null)
                        memory[mode] = mods;
                }
            }

            // Earlier versions kept the mods of one mode only.
            if (saved?.Ruleset != null && saved.Mods != null && !memory.ContainsKey(saved.Ruleset))
                memory[saved.Ruleset] = saved.Mods;

            return memory;
        }

        public static void Write(Storage storage, IReadOnlyDictionary<string, List<APIMod>> memory)
        {
            var saved = new SavedMods { Modes = memory.ToDictionary(m => m.Key, m => (List<APIMod>?)m.Value) };

            using (var stream = storage.CreateFileSafely(FILENAME))
            using (var writer = new StreamWriter(stream))
                writer.Write(JsonConvert.SerializeObject(saved));
        }

        /// <summary>
        /// The mods remembered for <paramref name="ruleset"/>, or null if nothing was remembered for that mode.
        /// Ones that aren't played by the player, like Autoplay, are left out.
        /// </summary>
        public static List<Mod>? ModsFor(IReadOnlyDictionary<string, List<APIMod>> memory, Ruleset ruleset)
        {
            if (!memory.TryGetValue(ruleset.ShortName, out var saved))
                return null;

            var mods = new List<Mod>();

            foreach (var apiMod in saved)
            {
                Mod mod;

                try
                {
                    mod = apiMod.ToMod(ruleset);
                }
                catch (Exception e)
                {
                    Logger.Log($"Couldn't restore the {apiMod.Acronym} mod: {e.Message}");
                    continue;
                }

                if (mod is UnknownMod || !mod.UserPlayable)
                    continue;

                mods.Add(mod);
            }

            if (!ModUtils.CheckValidForGameplay(mods, out var invalid))
                mods.RemoveAll(m => invalid!.Contains(m));

            return mods;
        }

        protected override void Dispose(bool isDisposing)
        {
            settingTracker?.Dispose();
            base.Dispose(isDisposing);
        }

        private class SavedMods
        {
            /// <summary>
            /// The mods of each mode, by the mode's short name.
            /// </summary>
            [JsonProperty("modes", NullValueHandling = NullValueHandling.Ignore)]
            public Dictionary<string, List<APIMod>?>? Modes { get; set; }

            /// <summary>
            /// The mode earlier versions saved mods for.
            /// </summary>
            [JsonProperty("ruleset", NullValueHandling = NullValueHandling.Ignore)]
            public string? Ruleset { get; set; }

            /// <summary>
            /// The mods earlier versions saved.
            /// </summary>
            [JsonProperty("mods", NullValueHandling = NullValueHandling.Ignore)]
            public List<APIMod>? Mods { get; set; }
        }
    }
}
