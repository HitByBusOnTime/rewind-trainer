// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Localisation;
using osu.Game.Rulesets.Judgements;

namespace osu.Game.Rulesets.Mania.Mods
{
    public class ManiaModRewindOnMiss : ManiaModRewind
    {
        public override string Name => "Rewind on Miss";
        public override string Acronym => "RW";
        public override LocalisableString Description => "Goes back a few notes when you miss, so you can try again.";

        public override bool ShouldRewind(JudgementResult result) => HoldBroken(result) || IsMiss(result) || ChordSplit(result) || PressedTogether(result);
    }
}
