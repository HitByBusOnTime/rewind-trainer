// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Game.Configuration;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Rulesets.Catch.Mods
{
    /// <summary>
    /// A rewind mod which keeps the map as hard as the player can handle: it slows down the spots they get stuck at, and speeds the map up while it's easy.
    /// </summary>
    [HidesSetting(nameof(RunUpNotes))]
    public abstract class CatchModRewindOverload : CatchModRewind, IApplicableToTrack
    {
        protected override bool SlowsDownWhenStuck => true;

        [SettingSource("Rewinds before slowing down", "How many rewinds at the same spot slow it down. Two are enough at a place you kept missing in earlier plays.")]
        public override BindableInt RewindsBeforeSlowing => base.RewindsBeforeSlowing;

        [SettingSource("Measure the slow speed", "Works out the speed for each spot from how many of its notes you hit in a row before missing. Turn off to choose it below.")]
        public override BindableBool MeasureSlowSpeed => base.MeasureSlowSpeed;

        [SettingSource("Slow speed if not measured", "The speed a spot slows down to at first. Each clean pass makes it 10% faster.", SettingControlType = typeof(MultiplierSettingsSlider))]
        public override BindableDouble SlowSpeed => base.SlowSpeed;

        [SettingSource("Choose the clean passes", "How many times in a row to play a spot at full speed without a miss before the map goes on: as many as are worth the time they take. More at a short spot that goes well by now, fewer where each one is a fight. It learns from how your spots go the next time. Turn off to choose the number below.")]
        public override BindableBool ChooseCleanPasses => base.ChooseCleanPasses;

        [SettingSource("Clean passes if not chosen", "The same number for every spot. Full speed is the map's speed, or what you can do there by now once it takes long.")]
        public override BindableInt CleanPasses => base.CleanPasses;

        [SettingSource("Follow your speed", "Plays the map as fast as you can handle, slower or faster than normal. Goes up as you hit notes and down when you miss, up to the fastest you've kept up. The next play of the map starts at your speed, and slows down a bit at the places you kept missing. Your score is multiplied by the fastest speed you kept up.")]
        public override BindableBool SpeedUpEasyParts => base.SpeedUpEasyParts;

        [SettingSource("Notes between misses", "How hard the map's speed pushes you: to where you'd miss about once in this many notes. Fewer is harder. It's more on a map with very fast notes, so you don't wait longer than you play.")]
        public override BindableInt NotesBetweenMisses => base.NotesBetweenMisses;

        public void ApplyToTrack(IAdjustableAudioComponent track) => AddSpeedTo(track);
    }
}
