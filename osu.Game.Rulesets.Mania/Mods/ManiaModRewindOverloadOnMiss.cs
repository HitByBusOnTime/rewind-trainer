// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Bindables;
using osu.Framework.Localisation;
using osu.Game.Configuration;
using osu.Game.Rulesets.Judgements;

namespace osu.Game.Rulesets.Mania.Mods
{
    public class ManiaModRewindOverloadOnMiss : ManiaModRewindOverload
    {
        public override string Name => "Rewind Overload on Miss";
        public override string Acronym => "RO";
        public override LocalisableString Description => "Rewinds on a miss, slows down the spots you get stuck at, and speeds the map up while it's easy for you.";

        [SettingSource("Rewind on every slip", "A slip is a stray press, a key held too long, a split chord, or notes pressed together. Off, the first one only lowers your speed and the map plays on. It rewinds if you slip again within the same few notes, or at the same note next time.")]
        public BindableBool RewindOnEverySlip { get; } = new BindableBool();

        protected override bool ForgivesSlips => !RewindOnEverySlip.Value;

        public override bool ShouldRewind(JudgementResult result) => HoldBroken(result) || IsMiss(result) || ChordSplit(result) || PressedTogether(result);
    }
}
