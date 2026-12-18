// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Tests.Beatmaps.IO;
using osu.Game.Tests.Visual;

namespace osu.Game.Tests.Database
{
    [HeadlessTest]
    public partial class PracticeMapUpdaterTests : OsuTestScene
    {
        [Resolved]
        private BeatmapManager beatmaps { get; set; } = null!;

        private BeatmapSetInfo importedSet = null!;
        private PracticeMapUpdater updater = null!;

        private BeatmapInfo source => importedSet.Beatmaps.First(b => b.Ruleset.OnlineID == 0);

        [BackgroundDependencyLoader]
        private void load(OsuGameBase osu)
        {
            importedSet = BeatmapImportHelper.LoadOszIntoOsu(osu).GetResultSafely();
        }

        private BeatmapSetInfo? practice => Realm.Run(r =>
        {
            r.Refresh();
            return r.Find<BeatmapSetInfo>(PracticeMapUpdater.SET_ID)?.Detach();
        });

        private BeatmapInfo inOsu => practice!.Beatmaps.Single(b => b.Ruleset.OnlineID == 0);

        private WorkingBeatmap working => beatmaps.GetWorkingBeatmap(inOsu, true);

        private void update()
        {
            Task update = null!;
            AddStep("update", () => update = Task.Run(() => updater.Update()));
            AddUntilStep("updated", () => update.IsCompleted);
            AddAssert("without an error", () => update.Exception, () => Is.Null);
        }

        private void play(bool stuck, int? seed = null, string ruleset = "osu") => AddStep($"play it in {ruleset}, {(stuck ? "getting stuck" : "without a miss")}", () =>
        {
            double[] notes = beatmaps.GetWorkingBeatmap(source).Beatmap.HitObjects.Select(o => o.StartTime).ToArray();
            string id = Guid.NewGuid().ToString("N")[..12];
            var text = new StringBuilder();

            void add(object line) => text.AppendLine(JsonConvert.SerializeObject(line));

            add(new
            {
                t = "play", v = 15, id, at = DateTimeOffset.UtcNow, ruleset, mod = "RO", mods = seed == null ? new object[] { new { acronym = "RO" } } : new object[] { new { acronym = "RO" }, new { acronym = "RD", settings = new { seed } } }, map = source.MD5Hash,
                title = "song [hard]", stars = source.StarRating, start = notes[0], end = notes[^1], speedsUp = true
            });

            if (stuck)
            {
                foreach (int note in new[] { 40, 100 })
                {
                    add(new { t = "rewind", id, missed = notes[note + 4], speed = 1, hit = 4 });
                    add(new { t = "section", id, start = notes[note], end = notes[note + 8] + 1 });
                    add(new { t = "clean", id, from = notes[note], speed = 1, next = (double?)null });
                }
            }

            add(new { t = "end", id, reached = notes[^1], finished = true });

            using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Append))
                stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
        });

        [Test]
        public void TestFillsAndEmpties()
        {
            string song = string.Empty;

            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater());
            });

            update();
            AddAssert("there's a map for every ruleset", () => practice!.Beatmaps.Select(b => b.Ruleset.OnlineID), () => Is.EquivalentTo(new[] { 0, 1, 2, 3 }));
            AddAssert("called Practice", () => practice!.Metadata.Title, () => Is.EqualTo("Practice"));
            AddAssert("without notes", () => working.Beatmap.HitObjects, () => Is.Empty);
            AddAssert("it says so", () => inOsu.DifficultyName, () => Does.Contain("nothing to learn yet"));

            play(stuck: true);
            update();
            AddAssert("two parts", () => working.Beatmap.PracticeParts.Count, () => Is.EqualTo(2));
            AddAssert("it says so", () => inOsu.DifficultyName, () => Does.Contain("2 parts of 1 map"));
            AddAssert("with notes", () => working.Beatmap.HitObjects.Count, () => Is.GreaterThanOrEqualTo(18));
            AddAssert("it has stars", () => inOsu.StarRating, () => Is.GreaterThan(1));
            AddAssert("still one map for every ruleset, and one of every mode", () => practice!.Beatmaps.Count, () => Is.EqualTo(5));
            AddAssert("with a song", () => song = working.BeatmapSetInfo.GetPathForFile(inOsu.Metadata.AudioFile) ?? string.Empty, () => Is.Not.Empty);

            AddAssert("as long as the map", () =>
            {
                using var stream = working.GetStream(song);

                // After the header there are 4 bytes for each moment, 44100 times a second.
                return (stream!.Length - 44) / 4 / 44.1 - working.Beatmap.HitObjects.Max(o => o.StartTime);
            }, () => Is.InRange(200, 3000));

            AddAssert("which isn't silent", () =>
            {
                using var stream = working.GetStream(song);
                using var reader = new BinaryReader(stream!);

                stream!.Seek(44 + (long)(working.Beatmap.HitObjects[4].StartTime * 44.1) * 4, SeekOrigin.Begin);
                return Enumerable.Range(0, 8820).Max(_ => Math.Abs((int)reader.ReadInt16()));
            }, () => Is.GreaterThan(1000));

            string before = string.Empty;
            AddStep("remember it", () => before = inOsu.MD5Hash);
            update();
            AddAssert("nothing new, so it's the same", () => inOsu.MD5Hash, () => Is.EqualTo(before));

            play(stuck: false);
            play(stuck: false);
            update();
            AddAssert("all learnt", () => working.Beatmap.HitObjects, () => Is.Empty);
            AddAssert("it says so", () => inOsu.DifficultyName, () => Does.Contain("nothing to learn yet"));
        }

        /// <summary>
        /// What was missed with the mod Random on is where that had put the notes.
        /// </summary>
        private Beatmap ofEveryMode => (Beatmap)beatmaps.GetWorkingBeatmap(practice!.Beatmaps.Single(b => b.Ruleset.ShortName == AllModesRuleset.SHORT_NAME), true).Beatmap;

        /// <summary>
        /// The map of every mode has the hardest parts of each mode, taking turns.
        /// </summary>
        [Test]
        public void TestEveryModeTakesTurns()
        {
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater());
            });

            update();
            AddAssert("no map of every mode yet", () => practice!.Beatmaps.Any(b => b.Ruleset.ShortName == AllModesRuleset.SHORT_NAME), () => Is.False);

            play(stuck: true);
            play(stuck: true, ruleset: "taiko");
            update();

            AddAssert("played in that mode", () => practice!.Beatmaps.Single(b => b.Ruleset.ShortName == AllModesRuleset.SHORT_NAME).Ruleset.OnlineID, () => Is.EqualTo(-1));
            AddAssert("a map for osu! and one for taiko inside", () => ofEveryMode.ModeBeatmaps.Select(m => m.BeatmapInfo.Ruleset.OnlineID), () => Is.EqualTo(new[] { 0, 1 }));
            AddAssert("two parts of each", () => ofEveryMode.ModeBeatmaps.Select(m => m.PracticeParts.Count), () => Is.EqualTo(new[] { 2, 2 }));
            AddAssert("taking turns", () =>
            {
                var modes = ofEveryMode.ModeBeatmaps;
                return ofEveryMode.PracticeParts.Select(p => modes.First(m => m.PracticeParts.Any(q => q.At == p.At)).BeatmapInfo.Ruleset.OnlineID);
            }, () => Is.EqualTo(new[] { 0, 1, 0, 1 }));
            AddAssert("with notes", () => ofEveryMode.HitObjects.Count, () => Is.GreaterThanOrEqualTo(30));
        }

        [Test]
        public void TestPartsAreWhereRandomHadPutThem()
        {
            string before = string.Empty;

            AddStep("make it", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater());
            });

            play(stuck: true, seed: 1480379812);
            update();
            AddAssert("two parts", () => working.Beatmap.PracticeParts.Count, () => Is.EqualTo(2));
            AddAssert("they're random", () => working.Beatmap.PracticeParts.Select(p => p.Random?.Settings), () => Is.All.EqualTo("{\"seed\":1480379812}"));
            AddAssert("as in that play", () => furthestFrom(new OsuModRandom { Seed = { Value = 1480379812 } }), () => Is.LessThan(1));
            AddAssert("and not as it was made", () => furthestFrom(), () => Is.GreaterThan(50));

            AddStep("remember it", () => before = inOsu.MD5Hash);
            update();
            AddAssert("nothing new, so it's the same", () => inOsu.MD5Hash, () => Is.EqualTo(before));

            play(stuck: true, seed: 7);
            update();
            AddAssert("still as they were first missed", () => inOsu.MD5Hash, () => Is.EqualTo(before));

            play(stuck: false, seed: 8);
            play(stuck: false, seed: 9);
            play(stuck: false, seed: 10);
            update();
            AddAssert("all learnt", () => working.Beatmap.HitObjects, () => Is.Empty);
        }

        /// <summary>
        /// How far the notes of the parts are from where they are in the map when it's played with some mods.
        /// </summary>
        private double furthestFrom(params Mod[] mods)
        {
            var map = beatmaps.GetWorkingBeatmap(source).GetPlayableBeatmap(source.Ruleset, mods);
            var practiceMap = working.GetPlayableBeatmap(source.Ruleset);

            return practiceMap.PracticeParts.SelectMany(p => practiceMap.HitObjects.Where(o => p.Contains(o.StartTime)).Select(o =>
            {
                var there = map.HitObjects.OfType<OsuHitObject>().MinBy(h => Math.Abs(h.StartTime + p.Shift - o.StartTime))!;
                return (double)Math.Max((there.Position - ((OsuHitObject)o).Position).Length, (there.EndPosition - ((OsuHitObject)o).EndPosition).Length);
            })).Max();
        }

        [Test]
        public void TestDeletedStaysDeletedUntilTheNextStart()
        {
            AddStep("make it", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Add(updater = new PracticeMapUpdater());
            });

            update();
            AddStep("delete it", () => beatmaps.Delete(practice!));
            update();
            AddAssert("still deleted", () => practice!.DeletePending);
            AddStep("cleaned up at the next start", () => Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID))));
            update();
            AddAssert("back again", () => practice?.DeletePending, () => Is.False);
        }
    }
}
