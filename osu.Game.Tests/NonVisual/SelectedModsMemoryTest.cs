// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Online.API;
using osu.Game.Overlays.Mods;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class SelectedModsMemoryTest
    {
        private static List<APIMod> remembered(params Mod[] mods) => mods.Select(m => new APIMod(m)).ToList();

        [Test]
        public void TestModsAndTheirSettingsComeBack()
        {
            using (var storage = new TemporaryNativeStorage("selected-mods-memory"))
            {
                SelectedModsMemory.Write(storage, new Dictionary<string, List<APIMod>>
                {
                    ["mania"] = remembered(
                        new ManiaModRewindOnMiss { ChordLimitMilliseconds = { Value = 75 }, RewindOnStrayPresses = { Value = false } },
                        new ManiaModColumnColours(),
                        new ManiaModAutoplay()),
                });

                var restored = SelectedModsMemory.ModsFor(SelectedModsMemory.Read(storage), new ManiaRuleset());

                Assert.That(restored!.Select(m => m.Acronym), Is.EquivalentTo(new[] { "RW", "CC" }), "Autoplay isn't played by the player, so it's left out");

                var rewind = restored.OfType<ManiaModRewindOnMiss>().Single();
                Assert.That(rewind.ChordLimitMilliseconds.Value, Is.EqualTo(75));
                Assert.That(rewind.RewindOnStrayPresses.Value, Is.False);
            }
        }

        [Test]
        public void TestEachModeKeepsItsOwnMods()
        {
            using (var storage = new TemporaryNativeStorage("selected-mods-memory"))
            {
                SelectedModsMemory.Write(storage, new Dictionary<string, List<APIMod>>
                {
                    ["osu"] = remembered(new OsuModRewindOnMiss { RewindSeconds = { Value = 2 } }, new OsuModHidden()),
                    ["mania"] = remembered(new ManiaModRewindOnMiss { RewindSeconds = { Value = 1 } }, new ManiaModColumnColours()),
                });

                var memory = SelectedModsMemory.Read(storage);

                var osu = SelectedModsMemory.ModsFor(memory, new OsuRuleset())!;
                Assert.That(osu.Select(m => m.Acronym), Is.EquivalentTo(new[] { "RW", "HD" }));
                Assert.That(osu.OfType<ModRewind>().Single().RewindSeconds.Value, Is.EqualTo(2));

                var mania = SelectedModsMemory.ModsFor(memory, new ManiaRuleset())!;
                Assert.That(mania.Select(m => m.Acronym), Is.EquivalentTo(new[] { "RW", "CC" }));
                Assert.That(mania.OfType<ModRewind>().Single().RewindSeconds.Value, Is.EqualTo(1));
            }
        }

        [Test]
        public void TestAModeWithNothingRememberedGivesNothing()
        {
            using (var storage = new TemporaryNativeStorage("selected-mods-memory"))
            {
                SelectedModsMemory.Write(storage, new Dictionary<string, List<APIMod>> { ["mania"] = remembered(new ManiaModColumnColours()) });

                Assert.That(SelectedModsMemory.ModsFor(SelectedModsMemory.Read(storage), new OsuRuleset()), Is.Null, "mania's mods don't spill into osu!");
            }
        }

        [Test]
        public void TestNoModsIsRememberedToo()
        {
            using (var storage = new TemporaryNativeStorage("selected-mods-memory"))
            {
                SelectedModsMemory.Write(storage, new Dictionary<string, List<APIMod>> { ["osu"] = remembered() });

                Assert.That(SelectedModsMemory.ModsFor(SelectedModsMemory.Read(storage), new OsuRuleset()), Is.Empty);
            }
        }

        [Test]
        public void TestWhatEarlierVersionsSavedStillComesBack()
        {
            using (var storage = new TemporaryNativeStorage("selected-mods-memory"))
            {
                using (var stream = storage.CreateFileSafely(SelectedModsMemory.FILENAME))
                using (var writer = new StreamWriter(stream))
                    writer.Write(@"{""ruleset"":""mania"",""mods"":[{""acronym"":""CC""},{""acronym"":""RW"",""settings"":{""rewind_seconds"":1.0}}]}");

                var mania = SelectedModsMemory.ModsFor(SelectedModsMemory.Read(storage), new ManiaRuleset())!;

                Assert.That(mania.Select(m => m.Acronym), Is.EquivalentTo(new[] { "CC", "RW" }));
            }
        }

        [Test]
        public void TestNothingSavedGivesNothing()
        {
            using (var storage = new TemporaryNativeStorage("selected-mods-memory"))
                Assert.That(SelectedModsMemory.Read(storage), Is.Empty);
        }
    }
}
