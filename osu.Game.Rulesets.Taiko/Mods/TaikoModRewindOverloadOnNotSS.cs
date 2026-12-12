// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Localisation;
using osu.Game.Rulesets.Judgements;

namespace osu.Game.Rulesets.Taiko.Mods
{
    public class TaikoModRewindOverloadOnNotSS : TaikoModRewindOverload
    {
        public override string Name => "Rewind Overload on Not SS";
        public override string Acronym => "OS";
        public override LocalisableString Description => "Rewinds on anything that isn't perfect, slows down the spots you get stuck at, and speeds the map up while it's easy for you.";

        // The drumroll check runs first: it keeps track of every tick.
        public override bool ShouldRewind(JudgementResult result) => DrumRollWasSkipped(result) || CostsSS(result);
    }
}
