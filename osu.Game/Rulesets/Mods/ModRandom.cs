// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Sprites;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Graphics;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Mods
{
    public abstract class ModRandom : Mod, IHasSeed
    {
        public override string Name => "Random";
        public override string Acronym => "RD";
        public override ModType Type => ModType.Conversion;
        public override IconUsage? Icon => OsuIcon.ModRandom;

        [SettingSource("Seed", "Use a custom seed instead of a random one", SettingControlType = typeof(SettingsNumberBox))]
        public Bindable<int?> Seed { get; } = new Bindable<int?>();

        /// <summary>
        /// The objects of a beatmap to shuffle: all of them, except parts of the Practice map which are already random. Those are the way the player missed them, to be learnt like that.
        /// </summary>
        protected static IEnumerable<T> ToShuffle<T>(IBeatmap beatmap, IEnumerable<T> hitObjects)
            where T : HitObject
            => beatmap.PracticeParts.Any(p => p.Random != null) ? hitObjects.Where(o => beatmap.PracticeParts.PartAt(o.StartTime)?.Random == null) : hitObjects;
    }
}
