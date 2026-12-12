// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Localisation;
using osu.Game.Rulesets.Judgements;

namespace osu.Game.Rulesets.Osu.Mods
{
    public class OsuModRewindOverloadOnMiss : OsuModRewindOverload
    {
        public override string Name => "Rewind Overload on Miss";
        public override string Acronym => "RO";
        public override LocalisableString Description => "Rewinds on a miss, slows down the spots you get stuck at, and speeds the map up while it's easy for you.";

        public override bool ShouldRewind(JudgementResult result) => IsMiss(result);
    }
}
