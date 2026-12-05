// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Rulesets;

namespace osu.Game.Screens.Select
{
    /// <summary>
    /// Remembers the map selected in each mode on its own, and keeps it between launches.
    /// Changing mode brings back the map last selected in that mode, so the osu! map stays osu!'s and the mania map stays mania's.
    /// </summary>
    public partial class SelectedBeatmapMemory : Component
    {
        public const string FILENAME = "selected-beatmaps.json";

        [Resolved]
        private Bindable<WorkingBeatmap> beatmap { get; set; } = null!;

        [Resolved]
        private Bindable<RulesetInfo> ruleset { get; set; } = null!;

        [Resolved]
        private BeatmapManager beatmaps { get; set; } = null!;

        [Resolved]
        private Storage storage { get; set; } = null!;

        [Resolved]
        private OsuConfigManager config { get; set; } = null!;

        private Dictionary<string, RememberedBeatmap>? memory;

        /// <summary>
        /// The mode the selected map was picked in. While the game changes mode it is still the old mode's map for a moment.
        /// </summary>
        private string mapMode = string.Empty;

        /// <summary>
        /// Whether a map was picked since the last <see cref="settle"/>. A map picked along with a change of mode
        /// (a map opened from the main menu or elsewhere, Fast edit) wins over the remembered one, whichever of the two was set first.
        /// </summary>
        private bool mapPicked;

        protected override void LoadComplete()
        {
            base.LoadComplete();

            mapMode = ruleset.Value.ShortName;

            // Both wait until the game has finished changing map or mode, so a map and a mode set together are seen together.
            beatmap.BindValueChanged(_ =>
            {
                mapPicked = true;
                Scheduler.AddOnce(settle);
            });
            ruleset.BindValueChanged(_ => Scheduler.AddOnce(settle));
        }

        /// <summary>
        /// The map last selected in <paramref name="mode"/>, if it is still there and can be played in that mode.
        /// </summary>
        public BeatmapInfo? RememberedFor(RulesetInfo mode)
        {
            if (!read().TryGetValue(mode.ShortName, out var remembered))
                return null;

            BeatmapInfo? found;

            try
            {
                // By ID first: editing and saving a map changes its hash, not its ID.
                found = beatmaps.QueryBeatmap(b => b.ID == remembered.ID);

                if (found == null && !string.IsNullOrEmpty(remembered.MD5Hash))
                    found = beatmaps.QueryBeatmap(b => b.MD5Hash == remembered.MD5Hash);
            }
            catch (Exception e)
            {
                Logger.Error(e, $"Couldn't look up the map selected in {mode.ShortName}");
                return null;
            }

            return found != null && usable(found, mode) ? found : null;
        }

        private void settle()
        {
            bool picked = mapPicked;
            mapPicked = false;

            if (ruleset.Value.ShortName != mapMode)
            {
                mapMode = ruleset.Value.ShortName;

                if (!picked && !beatmap.Disabled)
                {
                    var remembered = RememberedFor(ruleset.Value);

                    // Nothing remembered for this mode yet: keep the map there is, and remember that below.
                    if (remembered != null && !remembered.Equals(beatmap.Value.BeatmapInfo))
                    {
                        // Remembered once this change settles.
                        beatmap.Value = beatmaps.GetWorkingBeatmap(remembered);
                        return;
                    }
                }
            }

            remember();
        }

        private void remember()
        {
            var info = beatmap.Value.BeatmapInfo;

            if (beatmap.IsDefault || !usable(info, ruleset.Value))
                return;

            try
            {
                var all = read();

                if (all.TryGetValue(mapMode, out var current) && current.ID == info.ID && current.MD5Hash == info.MD5Hash)
                    return;

                all[mapMode] = new RememberedBeatmap { ID = info.ID, MD5Hash = info.MD5Hash };

                using (var stream = storage.CreateFileSafely(FILENAME))
                using (var writer = new StreamWriter(stream))
                    writer.Write(JsonConvert.SerializeObject(all));
            }
            catch (Exception e)
            {
                Logger.Error(e, "Couldn't save the selected map");
            }
        }

        private bool usable(BeatmapInfo info, RulesetInfo mode)
            => !info.Hidden
               && info.BeatmapSet != null
               && !info.BeatmapSet.Protected
               && !info.BeatmapSet.DeletePending
               && info.AllowGameplayWithRuleset(mode, config.Get<bool>(OsuSetting.ShowConvertedBeatmaps));

        private Dictionary<string, RememberedBeatmap> read()
        {
            if (memory != null)
                return memory;

            memory = new Dictionary<string, RememberedBeatmap>();

            try
            {
                if (storage.Exists(FILENAME))
                {
                    using (var stream = storage.GetStream(FILENAME))
                    using (var reader = new StreamReader(stream))
                        memory = JsonConvert.DeserializeObject<Dictionary<string, RememberedBeatmap>>(reader.ReadToEnd()) ?? memory;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e, "Couldn't read the maps selected last time");
            }

            return memory;
        }

        private class RememberedBeatmap
        {
            [JsonProperty("id")]
            public Guid ID { get; set; }

            [JsonProperty("md5")]
            public string MD5Hash { get; set; } = string.Empty;
        }
    }
}
