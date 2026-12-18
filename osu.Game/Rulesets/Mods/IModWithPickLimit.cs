// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// A mod of a group of which only so many can be picked at once. Mods of the group get on with each other otherwise.
    /// </summary>
    public interface IModWithPickLimit
    {
        /// <summary>
        /// Mods with the same group count together.
        /// </summary>
        string PickGroup { get; }

        /// <summary>
        /// How many of the group can be picked at once.
        /// </summary>
        int MostPicked { get; }
    }
}
