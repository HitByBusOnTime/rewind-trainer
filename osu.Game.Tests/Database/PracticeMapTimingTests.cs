// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Scoring;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Tests.Beatmaps.IO;
using osu.Game.Tests.Visual;

namespace osu.Game.Tests.Database
{
    /// <summary>
    /// The Practice maps have the places where the player's timing is off after the parts for misses, in what's left of their length
    /// (2026-12-20, "do all of them" to "Accuracy, not only misses. Getting good also means turning 100s into 300s").
    /// </summary>
    [HeadlessTest]
    public partial class PracticeMapTimingTests : OsuTestScene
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

        private IBeatmap inOsu => beatmaps.GetWorkingBeatmap(practice!.Beatmaps.Single(b => b.Ruleset.OnlineID == 0), true).Beatmap;

        private IBeatmap osuOfEveryMode => ((Beatmap)beatmaps.GetWorkingBeatmap(practice!.Beatmaps.Single(b => b.Ruleset.ShortName == AllModesRuleset.SHORT_NAME), true).Beatmap)
                                           .ModeBeatmaps.Single(m => m.BeatmapInfo.Ruleset.OnlineID == 0);

        private double[] notes => beatmaps.GetWorkingBeatmap(source).Beatmap.HitObjects.Select(o => o.StartTime).ToArray();

        /// <summary>
        /// The notes hit late at every first try: far from the notes the player gets stuck at (40 and 100).
        /// </summary>
        private static readonly int[] hit_late = Enumerable.Range(150, 6).ToArray();

        private void update()
        {
            Task update = null!;
            AddStep("update", () => update = Task.Run(() => updater.Update()));
            AddUntilStep("updated", () => update.IsCompleted);
            AddAssert("without an error", () => update.Exception, () => Is.Null);
        }

        private void start() => AddStep("nothing played yet", () =>
        {
            LocalStorage.Delete(PracticeLog.FILENAME);
            LocalStorage.Delete(PracticeLog.NOTES_FILENAME);
            Realm.Write(r => r.RemoveRange(r.All<BeatmapSetInfo>().Where(s => s.ID == PracticeMapUpdater.SET_ID)));
            Add(updater = new PracticeMapUpdater { Endless = false });
        });

        private int playedDays;

        private static void append(Storage storage, string file, StringBuilder text)
        {
            using (var stream = storage.GetStream(file, FileAccess.Write, FileMode.Append))
                stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
        }

        /// <summary>
        /// A play on a day of its own, stuck at notes 40 and 100 and with the notes of <see cref="hit_late"/> hit late, 100s, at the first try. The others are 300s.
        /// </summary>
        /// <param name="lateToo">How late the notes around the ones it's stuck at are pressed.</param>
        private void play(double lateToo = 0) => AddStep("play it, stuck twice and late at some notes", () =>
        {
            double[] starts = notes;
            string id = Guid.NewGuid().ToString("N")[..12];
            var text = new StringBuilder();
            var windows = new OsuHitWindows();
            windows.SetDifficulty(source.Difficulty.OverallDifficulty);
            double late = (windows.WindowFor(HitResult.Great) + windows.WindowFor(HitResult.Ok)) / 2;

            void add(object line) => text.AppendLine(JsonConvert.SerializeObject(line));

            add(new
            {
                t = "play", v = 15, id, at = DateTimeOffset.UtcNow.AddDays(++playedDays - 1000), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } },
                map = source.MD5Hash, title = "song [hard]", stars = source.StarRating, start = starts[0], end = starts[^1], speedsUp = true
            });

            foreach (int note in new[] { 40, 100 })
            {
                add(new { t = "rewind", id, missed = starts[note + 4], speed = 1, hit = 4 });
                add(new { t = "section", id, start = starts[note], end = starts[note + 8] + 1 });
                add(new { t = "clean", id, from = starts[note], speed = 1, next = (double?)null });
            }

            add(new { t = "end", id, reached = starts[^1], finished = true });
            append(LocalStorage, PracticeLog.FILENAME, text);

            bool missed(int i) => i == 44 || i == 104;
            bool isAround(int i) => i is >= 40 and <= 48 or >= 100 and <= 108;

            var tries = Enumerable.Range(0, starts.Length).Select(i => new object?[] { starts[i], missed(i) ? null : hit_late.Contains(i) ? late : isAround(i) ? lateToo : 0, missed(i) ? 1 : 0, 1 }).ToArray();
            text.Clear();
            add(new { t = "notes", id, ruleset = "osu", objects = Array.Empty<object>(), tries });
            append(LocalStorage, PracticeLog.NOTES_FILENAME, text);
        });

        /// <summary>
        /// A play that took a millisecond for a millisecond of its song, so the Practice map is as short as can be: only one part fits.
        /// </summary>
        private void playQuickly() => AddStep("a quick play without a miss", () =>
        {
            double[] starts = notes;
            string id = Guid.NewGuid().ToString("N")[..12];
            var text = new StringBuilder();

            void add(object line) => text.AppendLine(JsonConvert.SerializeObject(line));

            add(new
            {
                t = "play", v = 15, id, at = DateTimeOffset.UtcNow.AddDays(++playedDays - 1000), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } },
                map = source.MD5Hash, title = "song [hard]", stars = source.StarRating, start = starts[0], end = starts[^1], speedsUp = true
            });
            add(new { t = "end", id, reached = starts[0] + 1, finished = true, real = 0.001 });
            append(LocalStorage, PracticeLog.FILENAME, text);
        });

        private static bool overlap(PracticePart a, PracticePart b) => a.Map == b.Map && a.Start <= b.End && a.End >= b.Start;

        /// <summary>
        /// The parts for misses, and after them a part for timing where the notes were hit late: in osu!'s own map and in the map of every mode.
        /// </summary>
        [Test]
        public void TestTimingPartsAfterThePartsForMisses()
        {
            start();
            play();
            play();
            play();
            update();

            AddAssert("both parts for misses", () => inOsu.PracticeParts.Count(isForMisses), () => Is.EqualTo(2));
            AddAssert("and one for timing", () => inOsu.PracticeParts.Count(p => p.Timing), () => Is.EqualTo(1));
            AddAssert("where the notes were hit late", () =>
            {
                var part = inOsu.PracticeParts.Single(p => p.Timing);
                return hit_late.Select(i => notes[i]).Count(t => t >= part.Start && t <= part.End);
            }, () => Is.GreaterThan(0));
            AddAssert("not where a part for misses is", () => inOsu.PracticeParts.Where(p => p.Timing).Any(t => inOsu.PracticeParts.Where(isForMisses).Any(m => overlap(t, m))), () => Is.False);
            AddAssert("also in the map of every mode", () => osuOfEveryMode.PracticeParts.Where(p => !p.Foundation).Select(p => p.Timing).Order(), () => Is.EqualTo(new[] { false, false, true }));
        }

        /// <summary>
        /// Four maps that aren't there any more, played on two days, in which one in three sliders with the next note right after them was let go of too early, or none.
        /// </summary>
        private void playSliders(bool letGo) => AddStep(letGo ? "let go of sliders too early" : "hold every slider", () =>
        {
            var log = new StringBuilder();
            var notesLines = new StringBuilder();

            // As hard as the map there is, so that one fits.
            var playable = beatmaps.GetWorkingBeatmap(source).GetPlayableBeatmap(source.Ruleset);
            double? effort = new MeasuredMapSpeed(playable.HitObjects, 30, effortOf: new OsuModRewindOverloadOnMiss().MeasureEffort).Effort;

            for (int play = 0; play < (letGo ? 8 : 60); play++)
            {
                string id = Guid.NewGuid().ToString("N")[..12];

                log.AppendLine(JsonConvert.SerializeObject(new
                {
                    t = "play", v = 26, id, at = DateTimeOffset.UtcNow.AddDays(++playedDays - 1000), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } },
                    map = $"gone{play % 4}", title = "gone [hard]", stars = source.StarRating, start = 1000, end = 37000, speedsUp = true
                }));

                log.AppendLine(JsonConvert.SerializeObject(new { t = "demands", id, effort }));

                for (int i = 0; i < 60 && letGo; i += 9)
                    log.AppendLine(JsonConvert.SerializeObject(new { t = "rewind", id, missed = 1000 + i * 600 + 40, speed = 1, first = true, cause = "timing" }));

                log.AppendLine(JsonConvert.SerializeObject(new { t = "end", id, reached = 37000, finished = true }));
                notesLines.AppendLine(JsonConvert.SerializeObject(new
                {
                    t = "notes", id, ruleset = "osu", objects = Enumerable.Range(0, 60).Select(i => new[] { 1000 + i * 600, 1000 + i * 600 + (i % 3 == 0 ? 450 : 200) }),
                    tries = Enumerable.Range(0, 60).Select(i => new object?[] { 1000 + i * 600, 0, 0, 1 })
                }));
            }

            append(LocalStorage, PracticeLog.FILENAME, log);
            append(LocalStorage, PracticeLog.NOTES_FILENAME, notesLines);
        });

        /// <summary>
        /// Parts for sliders are only there for a player who needs them, and gone again after (2026-12-26: "make the sliders thing apear when its visible its needed not all the time").
        /// </summary>
        [Test]
        public void TestSliderPartsOnlyWhenNeeded()
        {
            start();
            play();
            play();
            update();
            AddAssert("a map, with none", () => inOsu.PracticeParts.Count > 0 && !inOsu.PracticeParts.Any(p => p.Sliders));

            playSliders(true);
            update();
            AddAssert("one now", () => inOsu.PracticeParts.Count(p => p.Sliders), () => Is.GreaterThan(0));
            AddAssert("with sliders in it", () => inOsu.PracticeParts.Where(p => p.Sliders).All(p =>
                beatmaps.GetWorkingBeatmap(source).Beatmap.HitObjects.Count(o => o is IHasPath && o.StartTime >= p.Start && o.StartTime <= p.End) >= 3));
            AddAssert("not where a part for misses is", () => inOsu.PracticeParts.Where(p => p.Sliders).Any(t => inOsu.PracticeParts.Where(p => isForMisses(p) && !p.Sliders).Any(m => overlap(t, m))),
                () => Is.False);
            AddAssert("also in the map of every mode", () => osuOfEveryMode.PracticeParts.Any(p => p.Sliders));

            playSliders(false);
            update();
            AddAssert("gone", () => inOsu.PracticeParts.Any(p => p.Sliders) || osuOfEveryMode.PracticeParts.Any(p => p.Sliders), () => Is.False);
        }

        /// <summary>
        /// Four maps that aren't there any more, played on two days, in which one in three short quick jumps was left for too late, or none.
        /// </summary>
        private void playJumps(bool leftLate) => AddStep(leftLate ? "leave circles too late" : "leave them in time", () =>
        {
            var log = new StringBuilder();
            var notesLines = new StringBuilder();

            // As hard as the map there is, so that one fits.
            var playable = beatmaps.GetWorkingBeatmap(source).GetPlayableBeatmap(source.Ruleset);
            double? effort = new MeasuredMapSpeed(playable.HitObjects, 30, effortOf: new OsuModRewindOverloadOnMiss().MeasureEffort).Effort;

            // Every third circle comes 150 ms after the one before and the others 400, each 100 away from it.
            double[] circles = Enumerable.Range(0, 60).Select(i => 1000d + i / 3 * 950 + i % 3 * 400).ToArray();

            for (int play = 0; play < (leftLate ? 8 : 60); play++)
            {
                string id = Guid.NewGuid().ToString("N")[..12];

                log.AppendLine(JsonConvert.SerializeObject(new
                {
                    t = "play", v = 27, id, at = DateTimeOffset.UtcNow.AddDays(++playedDays - 1000), ruleset = "osu", mod = "RO", mods = new object[] { new { acronym = "RO" } },
                    map = $"gone{play % 4}", title = "gone [hard]", stars = source.StarRating, start = circles[0], end = circles[^1], speedsUp = true
                }));

                log.AppendLine(JsonConvert.SerializeObject(new { t = "demands", id, effort }));

                bool missed(int i) => leftLate && i > 0 && i % 9 == 0;

                for (int i = 0; i < 60; i++)
                {
                    if (missed(i))
                        log.AppendLine(JsonConvert.SerializeObject(new { t = "rewind", id, missed = circles[i], speed = 1, first = true, cause = "aim", says = MissMark.LEFT_LATE }));
                }

                log.AppendLine(JsonConvert.SerializeObject(new { t = "end", id, reached = circles[^1], finished = true }));
                notesLines.AppendLine(JsonConvert.SerializeObject(new
                {
                    t = "notes", id, ruleset = "osu", objects = circles.Select(c => new[] { c, c }), tries = circles.Select((c, i) => new object?[] { c, missed(i) ? null : 0, missed(i) ? 1 : 0, 1 }),
                    places = circles.Select((_, i) => new[] { 100 + i % 2 * 100, 200 }), radius = 32
                }));
            }

            append(LocalStorage, PracticeLog.FILENAME, log);
            append(LocalStorage, PracticeLog.NOTES_FILENAME, notesLines);
        });

        /// <summary>
        /// Parts for jumps the player leaves too late for are only there for someone who does that, and gone again after (2026-12-24: "yes, build it when there's enough data").
        /// </summary>
        [Test]
        public void TestLeavingPartsOnlyWhenNeeded()
        {
            start();
            play();
            play();
            update();
            AddAssert("a map, with none", () => inOsu.PracticeParts.Count > 0 && !inOsu.PracticeParts.Any(p => p.Leaving));

            playJumps(true);
            update();
            AddAssert("some now", () => inOsu.PracticeParts.Count(p => p.Leaving), () => Is.GreaterThan(0));
            AddAssert("with jumps in it", () => inOsu.PracticeParts.Where(p => p.Leaving).All(p =>
                LateLeaving.JumpsOf(beatmaps.GetWorkingBeatmap(source).GetPlayableBeatmap(source.Ruleset)).Keys.Count(t => t >= p.Start && t <= p.End) >= 3));
            AddAssert("not where a part for misses is", () => inOsu.PracticeParts.Where(p => p.Leaving).Any(t => inOsu.PracticeParts.Where(p => isForMisses(p) && !p.Leaving).Any(m => overlap(t, m))),
                () => Is.False);
            AddAssert("also in the map of every mode", () => osuOfEveryMode.PracticeParts.Any(p => p.Leaving));

            PracticePart first = null!;
            AddStep("remember it", () => first = inOsu.PracticeParts.First(p => p.Leaving));
            play();
            update();
            AddAssert("it stays, as it wasn't practised yet", () => inOsu.PracticeParts.Any(p => p.Leaving && p.Start == first.Start), () => Is.True);

            playJumps(false);
            update();
            AddAssert("gone", () => inOsu.PracticeParts.Any(p => p.Leaving) || osuOfEveryMode.PracticeParts.Any(p => p.Leaving), () => Is.False);
        }

        /// <summary>
        /// Parts where the player presses late with time enough are played with Hidden, in one half of the places (2026-12-26: "use the hidden mod when necesary for better improvement if there its
        /// a sign").
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestLatePartsAreHidden(bool half)
        {
            AddStep("choose the half", () => PracticeHalves.InTests = half);
            start();
            play();
            play();
            update();
            AddAssert("no sign for it yet", () => inOsu.PracticeParts.Where(isForMisses).Select(p => p.Hidden), () => Is.EqualTo(new bool?[] { null, null }));

            // Not that late, so they're still 300s.
            play(18);
            play(18);
            update();
            AddAssert("a part is late now", () => inOsu.PracticeParts.Where(isForMisses).Select(p => p.Hidden), () => Has.Some.EqualTo(half).And.None.EqualTo(!half));
            AddAssert("not where nothing is wrong", () => inOsu.PracticeParts.Where(p => p.Foundation).Select(p => p.Hidden), () => Is.All.Null);
            AddAssert("also in the map of every mode", () => osuOfEveryMode.PracticeParts.Where(isForMisses).Select(p => p.Hidden).Order(),
                () => Is.EqualTo(inOsu.PracticeParts.Where(isForMisses).Select(p => p.Hidden).Order()));

            AddStep("both halves again", () => PracticeHalves.InTests = null);
        }

        private static bool isForMisses(PracticePart part) => !part.Timing && !part.Foundation;

        /// <summary>
        /// What the parts for misses are built on comes right before one of them, from where every note was hit at every first try: in osu!'s own map and in the map of every mode.
        /// </summary>
        [Test]
        public void TestFoundationsUnderThePartsForMisses()
        {
            start();
            play();
            play();
            play();
            update();

            foreach (bool everyMode in new[] { false, true })
            {
                string where = everyMode ? " in the map of every mode" : string.Empty;
                IReadOnlyList<PracticePart> parts() => (everyMode ? osuOfEveryMode : inOsu).PracticeParts;

                AddAssert("a foundation" + where, () => parts().Count(p => p.Foundation), () => Is.GreaterThan(0));
                AddAssert("a few, not most of the map" + where, () => parts().Count(p => p.Foundation), () => Is.LessThanOrEqualTo(parts().Count(isForMisses) * 2));
                AddAssert("the last one of some is right before a part for misses" + where,
                    () => parts().Zip(parts().Skip(1)).Where(p => p.First.Foundation && !p.Second.Foundation).All(p => isForMisses(p.Second)) && !parts()[^1].Foundation);
                AddAssert("not where a note was missed or late" + where, () => parts().Where(p => p.Foundation).Any(p => new[] { 44, 104 }.Any(i => notes[i] >= p.Start && notes[i] <= p.End)), () => Is.False);
            }

            AddStep("remember them", () => before = inOsu.PracticeParts.Select(p => (p.Start, p.Foundation)).ToArray());
            update();
            AddAssert("the same ones if nothing changed", () => inOsu.PracticeParts.Select(p => (p.Start, p.Foundation)).ToArray(), () => Is.EqualTo(before));
        }

        private (double, bool)[] before = Array.Empty<(double, bool)>();

        /// <summary>
        /// The parts for misses come first: in a map with room for only one, that's one for misses.
        /// </summary>
        [Test]
        public void TestTimingWaitsForRoom()
        {
            start();
            playQuickly();
            play();
            play();
            play();
            update();

            AddAssert("one part", () => inOsu.PracticeParts.Count(p => !p.Foundation), () => Is.EqualTo(1));
            AddAssert("for misses", () => inOsu.PracticeParts.Single(p => !p.Foundation).Timing, () => Is.False);
        }
    }
}
