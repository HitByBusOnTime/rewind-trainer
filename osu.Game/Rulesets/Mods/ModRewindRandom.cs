// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: with one of the rewind mods, the notes that are played again after a rewind are somewhere else each time (2026-12-24: "it rewinds but its like random so it shift its
    /// positions after every rewind"). What goes wrong at the same place over and over is a habit, and the same move doesn't work any more when the notes aren't there ("this should break them").
    /// </summary>
    /// <remarks>
    /// Only notes that were tried already move. What comes after them is where the map has it, so the first try at every note stays the map's own, as the record of the player needs it to be.
    /// They're as hard as before: the same distances and the same turns between them, or the same patterns in other columns or colours. Getting through because it became easier teaches nothing.
    /// As it's the same pattern, the mark of what went wrong goes with it (<see cref="MissCauses.Moved(MissMark, NotesMoved)"/>), and the same mistake is counted on.
    /// </remarks>
    public abstract class ModRewindRandom : Mod, IApplicableMod
    {
        public const string NAME = "Rewind Random";
        public const string ACRONYM = "RR";

        public override string Name => NAME;
        public override string Acronym => ACRONYM;
        public override IconUsage? Icon => FontAwesome.Solid.Random;

        // Next to the mods it belongs to.
        public override ModType Type => ModType.DifficultyReduction;

        public override LocalisableString Description => "After every rewind, the notes you play again are somewhere else. Only together with a rewind mod.";

        public override Type[] RequiredMods => new[] { typeof(ModRewind) };

        public override bool ValidForMultiplayer => false;
        public override bool ValidForMultiplayerAsFreeMod => false;

        /// <summary>
        /// Puts notes somewhere else, each time in a new way. Called when gameplay is back before the first of them, and none of them is judged.
        /// </summary>
        /// <param name="ruleset">What the map is played in.</param>
        /// <param name="beatmap">The map as it's being played.</param>
        /// <param name="from">The first note to move is the first one from here on.</param>
        /// <param name="to">When the last note to move starts.</param>
        /// <returns>Where things went, or null if nothing moved.</returns>
        public abstract NotesMoved? Move(DrawableRuleset ruleset, IBeatmap beatmap, double from, double to);

        /// <summary>
        /// Whether two notes are in the same part of a map made of parts. The one before the first of a part is another song's.
        /// </summary>
        protected static bool SamePart(IBeatmap beatmap, double time, double other) => beatmap.PracticeParts.PartAt(time) == beatmap.PracticeParts.PartAt(other);
    }

    /// <summary>
    /// Where a <see cref="ModRewindRandom"/> took the notes.
    /// </summary>
    /// <param name="First">The first note that's played again.</param>
    /// <param name="Lane">In modes with lanes: which one now is what a lane was at a time.</param>
    /// <param name="Way">In modes with a cursor or a catcher: where it would have been.</param>
    public record NotesMoved(HitObject First, Func<double, int, int>? Lane = null, MovedWay? Way = null);
}
