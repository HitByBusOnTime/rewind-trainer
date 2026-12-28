// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// When the map is over it's played again, for as long as the player goes on (2026-12-24: "when a map ends it plays it again"). See <see cref="Screens.Play.Player"/>.
    /// </summary>
    /// <remarks>
    /// The same in every ruleset. Each time is a play of its own, with its own score. A Practice map is made again before it starts again.
    /// With song select sorted by Practice the next map of the list comes instead (<see cref="Screens.Play.MapsInOrder"/>).
    /// </remarks>
    public class ModContinuousPlay : Mod, IApplicableMod
    {
        public const string ACRONYM = "CP";

        public override string Name => "Continuous Play";
        public override string Acronym => ACRONYM;
        public override IconUsage? Icon => FontAwesome.Solid.SyncAlt;
        public override ModType Type => ModType.Fun;
        public override LocalisableString Description => "When the map ends, it starts again. With the songs sorted by Practice, the next one starts instead. Every score is saved.";

        // The others there would wait for the results.
        public override bool ValidForMultiplayer => false;
        public override bool ValidForMultiplayerAsFreeMod => false;
    }
}
