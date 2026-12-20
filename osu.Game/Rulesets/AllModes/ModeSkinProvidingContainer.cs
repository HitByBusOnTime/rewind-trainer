// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using osu.Framework.Graphics;
using osu.Game.Beatmaps;
using osu.Game.Skinning;

namespace osu.Game.Rulesets.AllModes
{
    /// <summary>
    /// The player's skin as one mode sees it, in the mode that switches between them: each mode's own look comes from its skin transformer, and all modes has none.
    /// </summary>
    public partial class ModeSkinProvidingContainer : RulesetSkinProvidingContainer
    {
        private RulesetSkinProvidingContainer? outer;

        public ModeSkinProvidingContainer(Ruleset ruleset, IBeatmap beatmap, ISkin? beatmapSkin)
            : base(ruleset, beatmap, beatmapSkin)
        {
            RelativeSizeAxes = Axes.Both;

            // Only the player's own hit sounds and skin (2026-12-18: "i just want to heare mine"; it played the map's and theirs). The map's colours follow the settings.
            BeatmapHitsounds.Value = false;
            BeatmapSkins.Value = false;
        }

        // The skins all modes is given, not what the map's skin layer around this gives: that puts the map's skin first, whatever the settings say.
        protected override IEnumerable<ISkin> SkinsToTransform => ((outer ??= findOuter())?.AllSources ?? base.SkinsToTransform).Where(s => s is not LegacyBeatmapSkin);

        private RulesetSkinProvidingContainer? findOuter()
        {
            var found = this.FindClosestParent<RulesetSkinProvidingContainer>();

            if (found != null)
            {
                BeatmapColours.Current = found.BeatmapColours;
            }

            return found;
        }
    }
}
