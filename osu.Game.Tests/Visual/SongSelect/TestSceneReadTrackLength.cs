// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Audio.Track;
using osu.Framework.Extensions;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets;
using osu.Game.Tests.Resources;

namespace osu.Game.Tests.Visual.SongSelect
{
    /// <summary>
    /// Rewind Trainer: the "FROM Easy · 40%" badge needs the song's length as the editor counts it, read in the background.
    /// </summary>
    public partial class TestSceneReadTrackLength : OsuTestScene
    {
        private BeatmapManager manager = null!;
        private BeatmapInfo imported = null!;

        [BackgroundDependencyLoader]
        private void load(GameHost host, AudioManager audio)
        {
            Dependencies.Cache(new RealmRulesetStore(Realm));
            Dependencies.Cache(manager = new BeatmapManager(LocalStorage, Realm, null, audio, Resources, host, Beatmap.Default));
            Dependencies.Cache(Realm);

            // The full test map: the quick one has no song file.
            var set = manager.Import(new ImportTask(TestResources.GetTestBeatmapForImport())).GetResultSafely()!;
            // Detached the way song select's list gets its maps: the set comes without its files.
            imported = set.PerformRead(s => s.Detach()).Beatmaps.First();
        }

        [Test]
        public void TestSameLengthAsTheEditorSees()
        {
            BeatmapInfo beatmap = null!;
            Task<double?> read = null!;
            Track track = null!;

            AddAssert("set came without its files, as in song select", () => imported.BeatmapSet!.Files.Count == 0);
            AddStep("read it in the background", () =>
            {
                beatmap = imported;
                read = Task.Run(() => manager.ReadTrackLength(beatmap));
            });
            AddUntilStep("read", () => read.IsCompleted);
            AddAssert("has a length", () => read.GetResultSafely() > 1000);

            AddStep("load the map's own song", () => track = manager.GetWorkingBeatmap(beatmap).LoadTrack());
            AddUntilStep("loaded", () => track.IsLoaded);
            AddAssert("the same length", () => Math.Abs(track.Length - read.GetResultSafely()!.Value) < 1);
        }
    }
}
