// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Graphics.Containers;
using osu.Framework.Logging;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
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

        /// <summary>
        /// Each play is on a day of its own, as only the first try of a day shows whether something stuck.
        /// </summary>
        private int playedDays;

        /// <param name="share">Played in every mode: this mode's share of the map.</param>
        /// <param name="keys">Played in mania with this many keys (a mod of the number of keys).</param>
        /// <param name="other">Another map of the set, by its place among the osu! maps.</param>
        /// <param name="seconds">How long it took.</param>
        /// <param name="upTo">The last note it got to, if not that of the map: the fewer there are, the faster the shapes of notes are learnt from them.</param>
        private void play(bool stuck, int? seed = null, string ruleset = "osu", bool today = false, bool share = false, int? keys = null, int other = 0, double? seconds = null, int? upTo = null) => AddStep($"play it in {ruleset}{(keys == null ? "" : $" {keys}K")}, {(stuck ? "getting stuck" : "without a miss")}", () =>
        {
            var source = importedSet.Beatmaps.Where(b => b.Ruleset.OnlineID == 0).ElementAt(other);
            double[] notes = beatmaps.GetWorkingBeatmap(source).Beatmap.HitObjects.Select(o => o.StartTime).ToArray();
            object[] mods = new object[] { new { acronym = "RO" } };

            if (seed != null)
                mods = mods.Append(new { acronym = "RD", settings = new { seed } }).ToArray();
            if (keys != null)
                mods = mods.Append(new { acronym = $"{keys}K" }).ToArray();

            string id = Guid.NewGuid().ToString("N")[..12];
            var text = new StringBuilder();

            void add(object line) => text.AppendLine(JsonConvert.SerializeObject(line));

            add(new
            {
                t = "play", v = 15, id, at = today ? DateTimeOffset.UtcNow : DateTimeOffset.UtcNow.AddDays(++playedDays - 1000), ruleset, mod = "RO", mods, map = share ? $"{source.MD5Hash}-{ruleset}" : source.MD5Hash,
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

            if (seconds == null)
                add(new { t = "end", id, reached = notes[^1], finished = true });
            else
                add(new { t = "end", id, reached = notes[upTo ?? notes.Length - 1], finished = true, real = seconds });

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
                Add(updater = new PracticeMapUpdater { FillsUp = false });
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
        /// Each part comes after what prepares it (<see cref="PatternChain"/>), whichever was played last, in the map of the mode and in the map of every mode.
        /// </summary>
        [Test]
        public void TestPartsComeAfterWhatPreparesThem()
        {
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });
            });

            play(stuck: true, other: 1);
            play(stuck: true, other: 0);
            update();

            AddAssert("parts of two maps", () => working.Beatmap.PracticeParts.Select(p => p.Map).Distinct().Count(), () => Is.EqualTo(2));
            AddAssert("not in the order they were played in", () => ordered(working.Beatmap.PracticeParts, false), () => Is.Not.EqualTo(placesOf(working.Beatmap.PracticeParts)));
            AddAssert("each after what prepares it", () => ordered(working.Beatmap.PracticeParts, true), () => Is.EqualTo(placesOf(working.Beatmap.PracticeParts)));
            AddAssert("also in the map of every mode", () => ofEveryMode.PracticeParts.Count, () => Is.GreaterThan(1));

            static IEnumerable<(string, double)> placesOf(IEnumerable<PracticePart> parts) => parts.Select(p => (p.Map, Math.Round(p.Start))).ToList();

            IEnumerable<(string, double)> ordered(IReadOnlyList<PracticePart> parts, bool chains)
            {
                var ruleset = new OsuRuleset();
                string[] record;

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME))
                using (var reader = new StreamReader(stream!))
                    record = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);

                var spots = new PracticeSpots(record, "osu", 0, hash =>
                {
                    var map = beatmaps.GetWorkingBeatmap(beatmaps.QueryBeatmap(b => b.MD5Hash == hash)!);
                    return new PracticeSpots.Map(map.Beatmap, map.GetPlayableBeatmap(ruleset.RulesetInfo));
                }, ((ModRewind)ruleset.CreateModFromAcronym("RO")!).MeasureEffort);

                var here = spots.Find().Where(s => parts.Any(p => p.Map == s.Map && Math.Abs(p.Start - s.Start) < 1));

                return PracticeMapBuilder.Arrange(here, false, chains ? s => spots.PieceOf(s) : null).Select(s => (s.Map, Math.Round(s.Start))).ToList();
            }
        }

        /// <summary>
        /// What the player got stuck at the last day they played comes first (<see cref="PracticeSpots.StuckYesterday"/>), in the map of the mode and in the one of every mode, and only until
        /// it was tried. The other half of the places is where it would be anyway.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestYesterdayComesFirst(bool half)
        {
            AddStep("choose the half", () => PracticeHalves.InTests = half);
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(YesterdayRecord.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater());
            });

            play(stuck: true, other: 1);
            play(stuck: true, other: 0);
            update();

            AddAssert("those of the last day", () => working.Beatmap.PracticeParts.Where(p => p.Yesterday == half).Select(p => p.Map), () => Is.EqualTo(Enumerable.Repeat(mapOf(0), 2)));
            AddAssert("nothing else", () => working.Beatmap.PracticeParts.Any(p => p.Yesterday == !half), () => Is.False);
            AddAssert("the ones of the day before are there too", () => working.Beatmap.PracticeParts.Any(p => p.Map == mapOf(1)));

            if (half)
            {
                AddAssert("they come first", () => working.Beatmap.PracticeParts.Take(3).Select(p => p.Yesterday), () => Is.EqualTo(new bool?[] { true, true, null }));
                AddAssert("also with every mode", () => ofEveryMode.PracticeParts.Take(3).Select(p => p.Yesterday), () => Is.EqualTo(new bool?[] { true, true, null }));
            }

            AddAssert("written down", () =>
            {
                using var stream = LocalStorage.GetStream(YesterdayRecord.FILENAME);
                using var reader = new StreamReader(stream!);
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Contains("\"first\":true", StringComparison.Ordinal));
            }, () => Is.EqualTo(new[] { half, half }));

            play(stuck: true, today: true);
            update();
            AddAssert("tried today, so they had their turn", () => working.Beatmap.PracticeParts.Count(p => p.Yesterday != null && p.Map == mapOf(0)), () => Is.Zero);
            AddStep("both halves again", () => PracticeHalves.InTests = null);

            string mapOf(int other) => importedSet.Beatmaps.Where(b => b.Ruleset.OnlineID == 0).ElementAt(other).MD5Hash;
        }

        /// <summary>
        /// Half of the spots come back the day they were missed at the first try, and more than once in a map. The others are there once, and once missed not before the next day
        /// (<see cref="SameDayTrial"/>).
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestMissedTodayComesBackOrWaits(bool again)
        {
            AddStep("choose the half", () => PracticeHalves.InTests = again);
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(SameDayTrial.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater());
            });

            play(stuck: true, other: 1);
            play(stuck: true);
            update();

            AddAssert("both are in the map", () => spotsIn(working.Beatmap.PracticeParts), () => Is.EqualTo(2));
            AddAssert("nothing was missed today", () => missed(), () => Is.Empty);

            play(stuck: true, today: true);
            update();

            AddAssert(again ? "they're back today" : "they wait for tomorrow", () => spotsIn(working.Beatmap.PracticeParts), () => Is.EqualTo(again ? 2 : 0));
            AddAssert("the same in the map of every mode", () => spotsIn(ofEveryMode.PracticeParts), () => Is.EqualTo(again ? 2 : 0));
            AddAssert("the ones that are back come first", () => string.Concat(working.Beatmap.PracticeParts.Select(p => p.Due ? '1' : '0')).TrimEnd('0'), () => Is.EqualTo(again ? "11" : string.Empty));
            AddAssert("the others are there", () => working.Beatmap.PracticeParts.Count(p => p.Map != source.MD5Hash), () => Is.GreaterThanOrEqualTo(2));
            AddAssert("nothing else brings their notes back", () => again || !working.Beatmap.PracticeParts.Any(p => missed().Any(m => p.Map == m.map && p.Start <= m.end && p.End >= m.start)));
            AddAssert("written down, whether they come back or not", () => missed().Select(m => m.again), () => Is.EqualTo(new[] { again, again }));

            update();
            AddAssert("only once a day", () => missed(), () => Has.Length.EqualTo(2));
            AddStep("both halves again", () => PracticeHalves.InTests = null);

            int spotsIn(IEnumerable<PracticePart> parts) => parts.Where(p => p.Map == source.MD5Hash && p.Chosen == null && !p.Foundation && !p.Timing).Select(p => p.Start).Distinct().Count();

            (string map, double start, double end, bool again)[] missed()
            {
                using var stream = LocalStorage.GetStream(SameDayTrial.FILENAME);
                using var reader = new StreamReader(stream!);
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith("{\"t\":\"missed\"", StringComparison.Ordinal)).Select(JObject.Parse)
                             .Select(l => ((string)l["map"]!, (double)l["start"]!, (double)l["end"]!, (bool)l["again"]!)).ToArray();
            }
        }

        /// <summary>
        /// Once the misses are predicted, spots practised on many days give their room to as hard ones that came less often: half of them rest, the others stay (<see cref="PracticeSpots.WithRests"/>).
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestPractisedOftenRestsOrStays(bool rests)
        {
            int daysBefore = 0;

            AddStep("choose the half", () => PracticeHalves.InTests = rests);
            AddStep("a record that says what's missed", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(SameDayTrial.FILENAME);
                LocalStorage.Delete(WornRecord.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });

                // Parts of maps that aren't there any more, half of them hard.
                var random = new Random(1);
                var text = new StringBuilder();

                for (int day = 0; day < 8; day++)
                {
                    var parts = Enumerable.Range(0, 60).Select(i => (map: $"gone{i / 2}", start: 10000d + i % 2 * 20000, at: 1000d + i * 6000, missed: random.NextDouble() < (i % 4 < 2 ? 0.9 : 0.15))).ToList();

                    text.AppendLine(JsonConvert.SerializeObject(new
                    {
                        t = "play", v = 21, id = $"practice{day}", at = DateTimeOffset.UtcNow.AddDays(day - 1100), ruleset = "osu", mod = "RO", mods = new[] { new { acronym = "RO" } }, map = "practice",
                        title = "Rewind Trainer - Practice [osu!: some parts]", start = 1000, end = 361000, between = 10,
                        parts = parts.Select(p => new { map = p.map, start = p.start, end = p.start + 4000, at = p.at, countIn = 2 })
                    }));

                    foreach (var p in parts.Where(p => p.missed))
                        text.AppendLine(JsonConvert.SerializeObject(new { t = "rewind", id = $"practice{day}", missed = p.at + 2000, speed = 1.0, first = true }));

                    text.AppendLine(JsonConvert.SerializeObject(new { t = "end", id = $"practice{day}", reached = 361000, finished = true, real = 361 }));
                }

                using var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Append);
                stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
            });

            // The first map's spots are missed on the last five days, the third's on two, and the second's are passed now and then.
            AddStep("in the last days", () =>
            {
                daysBefore = playedDays;
                playedDays = 1000 - 13;
            });

            for (int i = 0; i < 5; i++)
                play(stuck: i % 2 == 0, other: 1, seconds: 16, upTo: 110);

            for (int i = 0; i < 2; i++)
                play(stuck: true, other: 2, seconds: 16, upTo: 110);

            for (int i = 0; i < 5; i++)
                play(stuck: true, seconds: 16, upTo: 110);

            // Learning the shapes of notes from all of that takes longer than a step may.
            Task update = null!;
            Stopwatch taken = null!;

            AddStep("update", () =>
            {
                taken = Stopwatch.StartNew();
                update = Task.Run(() => updater.Update());
            });

            for (int i = 1; i <= 6; i++)
            {
                int turn = i;
                AddUntilStep("wait for it", () => update.IsCompleted || taken.Elapsed.TotalSeconds > turn * 8);
            }

            AddAssert("updated", () => update.IsCompletedSuccessfully);

            AddAssert("both halves are written down", () => written().Select(l => (string?)l["map"]).ToHashSet(), () => Is.EqualTo(new[] { source.MD5Hash }));
            AddAssert("whether they rest too", () => written().Select(l => (bool?)l["rests"]), () => Has.All.EqualTo(rests));
            AddAssert(rests ? "they aren't there" : "they're there as before", () => working.Beatmap.PracticeParts.Any(p => p.Map == source.MD5Hash && p.Chosen == null), () => Is.EqualTo(!rests));
            AddAssert("in the map of every mode as well", () => ofEveryMode.PracticeParts.Any(p => p.Map == source.MD5Hash && p.Chosen == null), () => Is.EqualTo(!rests));
            AddAssert("nothing brings their notes back", () => !rests || !working.Beatmap.PracticeParts.Any(p => written().Any(w => p.Map == (string?)w["map"] && p.Start <= (double?)w["end"] && p.End >= (double?)w["start"])));
            AddStep("both halves again, and the days as they were", () =>
            {
                PracticeHalves.InTests = null;
                playedDays = daysBefore;
            });

            JObject[] written()
            {
                if (!LocalStorage.Exists(WornRecord.FILENAME))
                    return Array.Empty<JObject>();

                using var stream = LocalStorage.GetStream(WornRecord.FILENAME);
                using var reader = new StreamReader(stream!);
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToArray();
            }
        }

        /// <summary>
        /// On a player's first day all there is was missed that day. A Practice map without any of it would look broken.
        /// </summary>
        [Test]
        public void TestNothingWaitsWhenThereIsNothingElse()
        {
            AddStep("all of them would wait", () => PracticeHalves.InTests = false);
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(SameDayTrial.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });
            });

            play(stuck: true, today: true);
            update();
            AddAssert("both are there", () => working.Beatmap.PracticeParts.Count, () => Is.EqualTo(2));
            AddStep("both halves again", () => PracticeHalves.InTests = null);
        }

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
                Add(updater = new PracticeMapUpdater { FillsUp = false });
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

        /// <summary>
        /// "its the hidden and accuracy for all the gamemodes as well", "then make it part of it" (2026-12-30): a part asks for the same there as in the map of its own mode.
        /// </summary>
        [Test]
        public void TestMapOfEveryModeAsksForAccuracyToo()
        {
            string before = string.Empty;

            AddStep("nothing played yet", () =>
            {
                // Every place is in the half where it's tried.
                PracticeHalves.InTests = true;
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(PracticeLog.NOTES_FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });
            });

            play(stuck: true);
            play(stuck: true, ruleset: "taiko");
            AddStep("with twenty passes that were never more than 20 ms off", () =>
            {
                using var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open);
                using var reader = new StreamReader(stream);
                using var notes = LocalStorage.GetStream(PracticeLog.NOTES_FILENAME, FileAccess.Write, FileMode.Create);
                using var writer = new StreamWriter(notes);

                foreach (var line in reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).Where(l => (string?)l["t"] == "play"))
                {
                    writer.Write(JsonConvert.SerializeObject(new
                    {
                        t = "notes", id = (string)line["id"]!, ruleset = (string)line["ruleset"]!, tries = Array.Empty<double[]>(),
                        again = Enumerable.Range(0, 20).SelectMany(_ => Enumerable.Range(0, 6).Select(i => new[] { 1000 + i * 300, i % 2 == 0 ? 20 : -20, 0, 1d })),
                    }) + "\n");
                }
            });
            update();

            AddAssert("two parts of osu! and two of taiko", () => ofEveryMode.ModeBeatmaps.Select(m => m.PracticeParts.Count), () => Is.EqualTo(new[] { 2, 2 }));
            AddAssert("all have to be accurate after a miss", () => ofEveryMode.ModeBeatmaps.SelectMany(m => m.PracticeParts).Select(p => p.Accuracy > 0.2 && p.AccurateAfterMiss == true), () => Is.All.True);
            AddAssert("as in the map of that mode", () => ofEveryMode.ModeBeatmaps.SelectMany(m => m.PracticeParts.Select(asked)).Order(),
                () => Is.EqualTo(new[] { 0, 1 }.SelectMany(mode => beatmaps.GetWorkingBeatmap(practice!.Beatmaps.Single(b => b.Ruleset.OnlineID == mode), true).Beatmap.PracticeParts.Select(asked)).Order()));

            AddStep("remember it", () => before = practice!.Beatmaps.Single(b => b.Ruleset.ShortName == AllModesRuleset.SHORT_NAME).MD5Hash);
            update();
            AddAssert("nothing new, so it's the same", () => practice!.Beatmaps.Single(b => b.Ruleset.ShortName == AllModesRuleset.SHORT_NAME).MD5Hash, () => Is.EqualTo(before));

            string asked(PracticePart part) => $"{part.Map} {part.Start:0} {part.Accuracy:0.0000} {part.AccurateAfterMiss} {part.Hidden}";
        }

        private RunningUpdater? running;
        private readonly List<string> logged = new List<string>();

        /// <summary>
        /// What happens once the osu! map is being made.
        /// </summary>
        private volatile Action? whileMaking;

        private void listen(LogEntry entry)
        {
            lock (logged)
                logged.Add(entry.Message);

            if (whileMaking is Action action && entry.Message.StartsWith("[practice] osu!: parts start", StringComparison.Ordinal))
            {
                whileMaking = null;
                action();
            }
        }

        [TearDown]
        public void StopRunning()
        {
            PracticeHalves.InTests = null;
            Logger.NewEntry -= listen;
            whileMaking = null;
            running?.Expire();
            running = null;
        }

        private int madeOsu()
        {
            lock (logged)
                return logged.Count(l => l.StartsWith("[practice] osu!: ", StringComparison.Ordinal) && !l.Contains("parts start", StringComparison.Ordinal));
        }

        private bool saidLetGo() => said("[practice] a song starts: what was half made is let go of") > 0;

        private int said(string start)
        {
            lock (logged)
                return logged.Count(l => l.StartsWith(start, StringComparison.Ordinal));
        }

        /// <summary>
        /// A Practice map is as long as the player gets through, and then it's over (2026-12-28: "just remove endless from the end of the practice map"). Made again after a part, it's only as long as
        /// what's left ("when the practice map updates mid map can i actualy finish it or it just keeps adding to it").
        /// </summary>
        [Test]
        public void TestIsOverAlsoWhenMadeAgainAfterParts()
        {
            double length = 0;
            int parts = 0;

            AddStep("choose the half", () => PracticeHalves.InTests = true);
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(SameDayTrial.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { WorthMakingAgainInTests = (_, _) => true });
            });

            update();
            play(stuck: true, seconds: 100);
            AddStep("how long the player plays", () =>
            {
                var notes = beatmaps.GetWorkingBeatmap(source).Beatmap.HitObjects;
                length = notes[^1].StartTime - notes[0].StartTime;
            });

            make();
            AddAssert("filled up to that length, and no longer", () => working.Beatmap.HitObjects[^1].StartTime, () => Is.InRange(10000, length));
            AddStep("remember it", () => parts = partsInIt());
            AddAssert("with more than the two parts", () => parts, () => Is.GreaterThan(2));

            make(() => length - 20000);
            AddAssert("20 seconds are left: no longer than that", () => working.Beatmap.HitObjects[^1].StartTime, () => Is.LessThanOrEqualTo(20000));
            AddAssert("with fewer parts", partsInIt, () => Is.InRange(2, parts - 1));
            AddAssert("may be made again", worthIt, () => Is.True);

            make(() => 20000);
            AddAssert("those were played too: one part more", partsInIt, () => Is.EqualTo(1));
            AddAssert("not made again, so it's over after that", worthIt, () => Is.False);

            make();
            AddAssert("a whole one the next time", partsInIt, () => Is.GreaterThan(2));
            AddAssert("which may be made again", worthIt, () => Is.True);
            AddStep("both halves again", () => PracticeHalves.InTests = null);

            int partsInIt() => working.Beatmap.PracticeParts.Count;
            bool worthIt() => updater.IsWorthMakingAgain(Array.Empty<PracticeMapUpdate.Played>(), 0);

            void make(Func<double>? playedUntil = null)
            {
                Task<BeatmapInfo?> made = null!;
                AddStep(playedUntil == null ? "make it" : "make it again after a part", () => made = updater.NextRound(inOsu.ID, playedUntil: playedUntil?.Invoke()));
                AddUntilStep("made", () => made.IsCompleted);
                AddAssert("without an error", () => made.Exception, () => Is.Null);
            }
        }

        /// <summary>
        /// Nothing is made while a player loads, plays or shows the results, and what's half made when one comes is let go of. Paused, it held every map it had opened while
        /// the song played (2026-12-19: "its lag in osu on any map actualy", the game at 2-3.5 GB). What's left is made once the player is gone.
        /// </summary>
        [Test]
        public void TestNothingIsMadeWhileAPlayerIsThere()
        {
            var player = new Container();
            var later = new Container();

            AddStep("played, and it runs by itself", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                lock (logged)
                    logged.Clear();
                Logger.NewEntry += listen;
            });
            play(stuck: true);
            AddStep("start it", () => Add(running = new RunningUpdater { FillsUp = false }));
            AddUntilStep("made by itself", () => madeOsu() > 0 && !running!.IsBehind(inOsu.ID));

            AddStep("a player comes", () => running!.PlayerComing(player));
            play(stuck: true);
            AddUntilStep("3 s go by, longer than it waits between looks", () => waited(3000));
            AddAssert("nothing made while the player is there", () => running!.IsBehind(inOsu.ID));

            AddStep("the player is gone", () => running!.PlayerGone(player));
            madeAgain();

            AddStep("a player comes while it's being made", () => whileMaking = () => running!.PlayerComing(later));
            play(stuck: true, today: true);
            AddUntilStep("what was half made is let go of", saidLetGo);
            AddAssert("so it isn't made", () => running!.IsBehind(inOsu.ID));
            AddAssert("its memory given back before the song starts", () =>
            {
                lock (logged)
                    return logged.Last(l => l.StartsWith("[practice] a song starts", StringComparison.Ordinal));
            }, () => Does.Contain(" -> "));

            AddStep("that player is gone too", () => running!.PlayerGone(later));
            madeAgain();
        }

        /// <summary>
        /// A player leaves while the round they wait for is being made. It went on as if they still waited, through the map they played instead
        /// (2026-12-29: "the map was updating and i left it and entered another map and i have lag").
        /// </summary>
        [TestCase(LeavesFor.AnotherMap)]
        [TestCase(LeavesFor.TheSameAgain)]
        [TestCase(LeavesFor.SongSelect)]
        [TestCase(LeavesFor.AnotherPracticeMap)]
        public void TestLeavingARoundWhileItsMade(LeavesFor where)
        {
            var player = new Container();
            var later = new Container();
            Task<BeatmapInfo?> round = null!;
            Task<BeatmapInfo?>? again = null;
            Guid taiko = Guid.Empty;

            AddStep("played, and it runs by itself", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Logger.NewEntry += listen;
            });
            play(stuck: true);
            AddStep("start it", () => Add(running = new RunningUpdater { FillsUp = false }));
            for (int i = 0; i < 5; i++)
                AddUntilStep("made by itself", () => practice != null && !running!.IsBehind(inOsu.ID) || waited(9000));
            AddAssert("made", () => running!.IsBehind(inOsu.ID), () => Is.False);
            AddStep("the taiko one", () => taiko = practice!.Beatmaps.Single(b => b.Ruleset.OnlineID == 1).ID);

            // The map that ended still counts as this player's.
            AddStep("a player comes", () => running!.PlayerComing(player, source.ID));
            play(stuck: true, today: true);
            AddStep("waits for the Practice map, and leaves while it's made", () =>
            {
                lock (logged)
                    logged.Clear();

                whileMaking = () =>
                {
                    running!.PlayerLeft(player);

                    switch (where)
                    {
                        case LeavesFor.AnotherMap:
                            running.PlayerComing(later, source.ID);
                            break;

                        case LeavesFor.TheSameAgain:
                            running.PlayerComing(later, inOsu.ID);
                            break;

                        case LeavesFor.AnotherPracticeMap:
                            running.PlayerComing(later, taiko);
                            again = running.NextRound(taiko, player: later);
                            break;
                    }
                };

                round = running!.NextRound(inOsu.ID, player: player);
            });
            for (int i = 0; i < 5; i++)
                AddUntilStep("it doesn't wait any more", () => round.IsCompleted || waited(9000));
            AddAssert("without a map", () => round.IsCanceled, () => Is.True);

            switch (where)
            {
                case LeavesFor.AnotherMap:
                    AddUntilStep("what was half made is let go of", saidLetGo);
                    AddAssert("so it isn't made", () => running!.IsBehind(inOsu.ID));
                    AddUntilStep("3 s go by, longer than it waits between looks", () => waited(3000));
                    AddAssert("nothing is made while that map plays", () => said("[practice] osu!: parts start"), () => Is.EqualTo(1));
                    AddStep("that player is gone too", () => running!.PlayerGone(later));
                    break;

                case LeavesFor.TheSameAgain:
                    AddUntilStep("it loads for a second", () => waited(1000));
                    AddStep("and waits for what isn't made yet", () => again = running!.IsBehind(inOsu.ID) ? running.NextRound(inOsu.ID, player: later) : Task.FromResult<BeatmapInfo?>(inOsu));
                    getsIt();
                    AddAssert("nothing was let go of", saidLetGo, () => Is.False);
                    AddAssert("it was made once", () => said("[practice] osu!: parts start"), () => Is.EqualTo(1));
                    AddStep("that player is gone too", () => running!.PlayerGone(later));
                    break;

                case LeavesFor.AnotherPracticeMap:
                    getsIt();
                    AddAssert("that one first", () => said("[practice] a round is waited for"), () => Is.EqualTo(1));
                    AddAssert("the one they left isn't made", () => running!.IsBehind(inOsu.ID));
                    AddStep("that player is gone too", () => running!.PlayerGone(later));
                    break;
            }

            madeAgain();

            if (where == LeavesFor.SongSelect)
            {
                AddUntilStep("the round was made", () => said("[practice] round made in"), () => Is.EqualTo(1));
                AddAssert("nothing was let go of", saidLetGo, () => Is.False);
            }

            void getsIt()
            {
                for (int i = 0; i < 5; i++)
                    AddUntilStep("it's made", () => again?.IsCompleted == true || waited(9000));

                AddAssert("the player gets it", () => again?.IsCompletedSuccessfully == true && again.GetResultSafely() != null);
            }
        }

        public enum LeavesFor
        {
            AnotherMap,
            TheSameAgain,
            SongSelect,
            AnotherPracticeMap,
        }

        /// <summary>
        /// Made from the record as it is now, in up to 45 s: in a test the game takes the computer, and this runs at the lowest priority.
        /// </summary>
        private void madeAgain()
        {
            for (int i = 0; i < 5; i++)
                AddUntilStep("made then", () => !running!.IsBehind(inOsu.ID) || waited(9000));

            AddAssert("made", () => running!.IsBehind(inOsu.ID), () => Is.False);
        }

        private System.Diagnostics.Stopwatch? waiting;

        private bool waited(double ms)
        {
            waiting ??= System.Diagnostics.Stopwatch.StartNew();

            if (waiting.ElapsedMilliseconds < ms)
                return false;

            waiting = null;
            return true;
        }

        private partial class RunningUpdater : PracticeMapUpdater
        {
            protected override bool RunsByItself => true;
        }

        /// <summary>
        /// The map of every mode goes on in rounds: the next one is made from the record with the round just played in it, and still has every mode.
        /// </summary>
        [Test]
        public void TestNextRoundHasEveryMode()
        {
            Task<BeatmapInfo?> next = null!;

            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });
            });

            play(stuck: true);
            play(stuck: true, ruleset: "taiko");
            update();

            play(stuck: false, today: true);
            AddStep("next round", () => next = updater.NextRound(practice!.Beatmaps.Single(b => b.Ruleset.ShortName == AllModesRuleset.SHORT_NAME).ID));
            AddUntilStep("made", () => next.IsCompleted);
            AddAssert("the map of every mode", () => next.GetResultSafely()?.Ruleset.ShortName, () => Is.EqualTo(AllModesRuleset.SHORT_NAME));
            AddAssert("still both modes, though osu! was passed today", () => ofEveryMode.ModeBeatmaps.Select(m => m.BeatmapInfo.Ruleset.OnlineID), () => Is.EqualTo(new[] { 0, 1 }));

            AddStep("next round of osu!'s own", () => next = updater.NextRound(practice!.Beatmaps.First(b => b.Ruleset.ShortName == "osu").ID));
            AddUntilStep("made", () => next.IsCompleted);
            AddAssert("osu!'s own again", () => next.GetResultSafely()?.Ruleset.ShortName, () => Is.EqualTo("osu"));
        }

        /// <summary>
        /// A round waited for makes only the map that's played next, so it goes on at once. The others are made later.
        /// </summary>
        [Test]
        public void TestARoundMakesOnlyItsMap()
        {
            string taikoBefore = null!, osuBefore = null!;

            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });
            });

            play(stuck: true);
            play(stuck: true, ruleset: "taiko");
            update();

            AddStep("remember them", () => (osuBefore, taikoBefore) = (hashOf("osu"), hashOf("taiko")));
            play(stuck: false);
            play(stuck: false);
            play(stuck: false, ruleset: "taiko");
            play(stuck: false, ruleset: "taiko");

            Task only = null!;
            AddStep("make osu!'s", () => only = Task.Run(() => updater.Update(practice!.Beatmaps.First(b => b.Ruleset.ShortName == "osu").ID)));
            AddUntilStep("made", () => only.IsCompleted);
            AddAssert("without an error", () => only.Exception, () => Is.Null);
            AddAssert("osu!'s changed", () => hashOf("osu"), () => Is.Not.EqualTo(osuBefore));
            AddAssert("taiko's not yet", () => hashOf("taiko"), () => Is.EqualTo(taikoBefore));

            update();
            AddAssert("then taiko's too", () => hashOf("taiko"), () => Is.Not.EqualTo(taikoBefore));

            string hashOf(string ruleset) => practice!.Beatmaps.First(b => b.Ruleset.ShortName == ruleset).MD5Hash;
        }

        /// <summary>
        /// Mania has one Practice map of every key layout, which switches to each part's own: no map of each number of keys
        /// (2026-12-19: "bro i have like 5 practice maps for mania", "i sayed 1").
        /// </summary>
        [Test]
        public void TestManiaHasOneMapOfEveryKeyLayout()
        {
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });
            });
            update();

            AddStep("a map of 7 keys from before", () => Realm.Write(r =>
            {
                var set = r.Find<BeatmapSetInfo>(PracticeMapUpdater.SET_ID)!;
                byte[] id = PracticeMapUpdater.SET_ID.ToByteArray();
                id[^2] = 3;
                id[^1] = 7;
                set.Beatmaps.Add(new BeatmapInfo(r.Find<RulesetInfo>("mania")!, new BeatmapDifficulty { CircleSize = 7 }, new BeatmapMetadata { Title = "Practice" })
                {
                    ID = new Guid(id),
                    DifficultyName = "7K: 2 parts of 1 map",
                    BeatmapSet = set,
                });
            }));

            play(stuck: true, ruleset: "mania", keys: 4);
            play(stuck: true, ruleset: "mania", keys: 7, other: 1);
            update();

            AddAssert("one map in mania", () => practice!.Beatmaps.Where(b => b.Ruleset.OnlineID == 3).Select(b => b.DifficultyName), () => Has.One.StartsWith("mania: 4 parts of 2 maps"));
            AddAssert("the one from before is gone, with its file", () => practice!.Files.Select(f => f.Filename), () => Has.None.StartsWith("mania7"));
            AddAssert("with both key layouts", () => maniaMap.ModeBeatmaps.Select(m => m.Difficulty.CircleSize), () => Is.EqualTo(new[] { 4f, 7f }));
            AddAssert("each part in its own", () => maniaMap.ModeBeatmaps.Select(m => m.PracticeParts.Select(p => p.Map).Distinct().Single()),
                () => Is.EqualTo(new[] { 0, 1 }.Select(i => importedSet.Beatmaps.Where(b => b.Ruleset.OnlineID == 0).ElementAt(i).MD5Hash)));
            AddAssert("the map of every mode has both", () => beatmaps.GetWorkingBeatmap(practice!.Beatmaps.Single(b => b.Ruleset.ShortName == AllModesRuleset.SHORT_NAME), true).Beatmap.ModeBeatmaps
                                                                     .Select(m => m.Difficulty.CircleSize), () => Is.EqualTo(new[] { 4f, 7f }));

            update();
            AddAssert("still one in mania", () => practice!.Beatmaps.Count(b => b.Ruleset.OnlineID == 3), () => Is.EqualTo(1));
        }

        private IBeatmap maniaMap => beatmaps.GetWorkingBeatmap(practice!.Beatmaps.Single(b => b.Ruleset.OnlineID == 3), true).Beatmap;

        /// <summary>
        /// A whole map played in every mode teaches each mode's Practice map, as playing it in that mode does.
        /// </summary>
        [Test]
        public void TestEveryModePlaysTeachEachMode()
        {
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });
            });

            play(stuck: true, ruleset: "mania", share: true);
            play(stuck: true, ruleset: "taiko", share: true);
            update();
            AddAssert("parts in mania's and taiko's Practice maps", () => practice?.Beatmaps.Where(b => b.Ruleset.ShortName is "mania" or "taiko" && beatmaps.GetWorkingBeatmap(b, true).Beatmap.HitObjects.Count > 0)
                                                                          .Select(b => b.Ruleset.ShortName).Distinct().Order(),
                () => Is.EqualTo(new[] { "mania", "taiko" }));
        }

        /// <summary>
        /// With less to learn than the player gets through, a Practice map is filled up with its parts again, each time with the notes put elsewhere, and the harder ones more often.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestGoesOnWithThePartsElsewhere(bool comeBack)
        {
            AddStep("choose the half", () => PracticeHalves.InTests = comeBack);
            AddStep("nothing played yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(SameDayTrial.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater());
            });

            update();
            play(stuck: true, seconds: 100);

            Task made = null!;
            AddStep("make osu!'s", () => made = Task.Run(() => updater.Update(practice?.Beatmaps.FirstOrDefault(b => b.Ruleset.ShortName == "osu")?.ID ?? Guid.Empty)));
            AddUntilStep("made", () => made.IsCompleted);
            AddAssert("without an error", () => made.Exception, () => Is.Null);
            AddStep("both halves again", () => PracticeHalves.InTests = null);

            if (!comeBack)
            {
                AddAssert("the two parts once, as they'd wait for tomorrow", () => osuParts().Count, () => Is.EqualTo(2));
                return;
            }

            AddAssert("the two parts, then again", () => osuParts().Count, () => Is.GreaterThan(2));
            AddAssert("again they're the same parts", () => osuParts().Select(p => (p.Map, p.Start)).Distinct().Count(), () => Is.EqualTo(2));
            AddAssert("with the notes elsewhere each time", () => osuParts().Skip(2).Select(p => p.Random?.Settings).Distinct().Count(), () => Is.EqualTo(osuParts().Count - 2));

            IReadOnlyList<PracticePart> osuParts() => beatmaps.GetWorkingBeatmap(practice!.Beatmaps.First(b => b.Ruleset.ShortName == "osu"), true).Beatmap.PracticeParts;
        }

        [Test]
        public void TestPartsAreWhereRandomHadPutThem()
        {
            string before = string.Empty;

            AddStep("make it", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
                Add(updater = new PracticeMapUpdater { FillsUp = false });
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
                Add(updater = new PracticeMapUpdater { FillsUp = false });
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
