// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Localisation;
using osu.Game.Rulesets.Judgements;

namespace osu.Game.Rulesets.Catch.Mods
{
    public class CatchModRewindOnNotSS : CatchModRewind
    {
        public override string Name => "Rewind on Not SS";
        public override string Acronym => "RS";
        public override LocalisableString Description => "Goes back a few notes when anything isn't perfect, so you can try again.";

        public override bool ShouldRewind(JudgementResult result) => CostsSS(result);
    }
}
