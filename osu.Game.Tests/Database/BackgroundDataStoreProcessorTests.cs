// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Extensions;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Scoring;
using osu.Game.Scoring.Legacy;
using osu.Game.Screens.Play;
using osu.Game.Tests.Beatmaps.IO;
using osu.Game.Tests.Visual;

namespace osu.Game.Tests.Database
{
    [HeadlessTest]
    public partial class BackgroundDataStoreProcessorTests : OsuTestScene, ILocalUserPlayInfo
    {
        public IBindable<LocalUserPlayingState> PlayingState => isPlaying;

        private readonly Bindable<LocalUserPlayingState> isPlaying = new Bindable<LocalUserPlayingState>();

        private BeatmapSetInfo importedSet = null!;

        [BackgroundDependencyLoader]
        private void load(OsuGameBase osu)
        {
            importedSet = BeatmapImportHelper.LoadQuickOszIntoOsu(osu).GetResultSafely();
        }

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("Set not playing", () => isPlaying.Value = LocalUserPlayingState.NotPlaying);
        }

        [Test]
        public void TestDifficultyProcessing()
        {
            AddAssert("Difficulty is initially set", () =>
            {
                return Realm.Run(r =>
                {
                    var beatmapSetInfo = r.Find<BeatmapSetInfo>(importedSet.ID)!;
                    return beatmapSetInfo.Beatmaps.All(b => b.StarRating > 0);
                });
            });

            AddStep("Reset difficulty", () =>
            {
                Realm.Write(r =>
                {
                    var beatmapSetInfo = r.Find<BeatmapSetInfo>(importedSet.ID)!;
                    foreach (var b in beatmapSetInfo.Beatmaps)
                        b.StarRating = -1;
                });
            });

            TestBackgroundDataStoreProcessor processor = null!;
            AddStep("Run background processor", () => Add(processor = new TestBackgroundDataStoreProcessor()));
            AddUntilStep("Wait for completion", () => processor.Completed);

            AddAssert("Difficulties repopulated", () =>
            {
                return Realm.Run(r =>
                {
                    var beatmapSetInfo = r.Find<BeatmapSetInfo>(importedSet.ID)!;
                    return beatmapSetInfo.Beatmaps.All(b => b.StarRating > 0);
                });
            });
        }

        [Test]
        public void TestDifficultyProcessingWhilePlaying()
        {
            AddAssert("Difficulty is initially set", () =>
            {
                return Realm.Run(r =>
                {
                    var beatmapSetInfo = r.Find<BeatmapSetInfo>(importedSet.ID)!;
                    return beatmapSetInfo.Beatmaps.All(b => b.StarRating > 0);
                });
            });

            AddStep("Set playing", () => isPlaying.Value = LocalUserPlayingState.Playing);

            AddStep("Reset difficulty", () =>
            {
                Realm.Write(r =>
                {
                    var beatmapSetInfo = r.Find<BeatmapSetInfo>(importedSet.ID)!;
                    foreach (var b in beatmapSetInfo.Beatmaps)
                        b.StarRating = -1;
                });
            });

            TestBackgroundDataStoreProcessor processor = null!;
            AddStep("Run background processor", () => Add(processor = new TestBackgroundDataStoreProcessor()));

            AddWaitStep("wait some", 500);
            AddAssert("Difficulty still not populated", () =>
            {
                return Realm.Run(r =>
                {
                    var beatmapSetInfo = r.Find<BeatmapSetInfo>(importedSet.ID)!;
                    return beatmapSetInfo.Beatmaps.All(b => b.StarRating == -1);
                });
            });

            AddStep("Set not playing", () => isPlaying.Value = LocalUserPlayingState.NotPlaying);
            AddUntilStep("Wait for completion", () => processor.Completed);

            AddAssert("Difficulties repopulated", () =>
            {
                return Realm.Run(r =>
                {
                    var beatmapSetInfo = r.Find<BeatmapSetInfo>(importedSet.ID)!;
                    return beatmapSetInfo.Beatmaps.All(b => b.StarRating > 0);
                });
            });
        }

        [TestCase(30000001)]
        [TestCase(30000002)]
        [TestCase(30000003)]
        [TestCase(30000004)]
        [TestCase(30000005)]
        public void TestScoreUpgradeSuccess(int scoreVersion)
        {
            ScoreInfo scoreInfo = null!;

            AddStep("Add score which requires upgrade (and has beatmap)", () =>
            {
                Realm.Write(r =>
                {
                    r.Add(scoreInfo = new ScoreInfo(ruleset: r.All<RulesetInfo>().First(), beatmap: r.All<BeatmapInfo>().First())
                    {
                        TotalScoreVersion = scoreVersion,
                        LegacyTotalScore = 123456,
                        IsLegacyScore = true,
                    });
                });
            });

            TestBackgroundDataStoreProcessor processor = null!;
            AddStep("Run background processor", () => Add(processor = new TestBackgroundDataStoreProcessor()));
            AddUntilStep("Wait for completion", () => processor.Completed);

            AddAssert("Score version upgraded", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.TotalScoreVersion), () => Is.EqualTo(LegacyScoreEncoder.LATEST_VERSION));
            AddAssert("Score not marked as failed", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.BackgroundReprocessingFailed), () => Is.False);
        }

        [TestCase(30000002)]
        [TestCase(30000013)]
        public void TestScoreUpgradeFailed(int scoreVersion)
        {
            ScoreInfo scoreInfo = null!;

            AddStep("Add score which requires upgrade (but has no beatmap)", () =>
            {
                Realm.Write(r =>
                {
                    r.Add(scoreInfo = new ScoreInfo(ruleset: r.All<RulesetInfo>().First(), beatmap: new BeatmapInfo
                    {
                        BeatmapSet = new BeatmapSetInfo(),
                        Ruleset = r.All<RulesetInfo>().First(),
                    })
                    {
                        TotalScoreVersion = scoreVersion,
                        IsLegacyScore = true,
                    });
                });
            });

            TestBackgroundDataStoreProcessor processor = null!;
            AddStep("Run background processor", () => Add(processor = new TestBackgroundDataStoreProcessor()));
            AddUntilStep("Wait for completion", () => processor.Completed);

            AddAssert("Score marked as failed", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.BackgroundReprocessingFailed), () => Is.True);
            AddAssert("Score version not upgraded", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.TotalScoreVersion), () => Is.EqualTo(scoreVersion));
        }

        [Test]
        [FlakyTest]
        public void TestCustomRulesetScoreNotSubjectToUpgrades([Values] bool available)
        {
            RulesetInfo rulesetInfo = null!;
            ScoreInfo scoreInfo = null!;
            TestBackgroundDataStoreProcessor processor = null!;

            AddStep("Add unavailable ruleset", () => Realm.Write(r => r.Add(rulesetInfo = new RulesetInfo
            {
                ShortName = Guid.NewGuid().ToString(),
                Available = available
            })));

            AddStep("Add score for unavailable ruleset", () => Realm.Write(r => r.Add(scoreInfo = new ScoreInfo(
                ruleset: rulesetInfo,
                beatmap: r.All<BeatmapInfo>().First())
            {
                TotalScoreVersion = 30000001
            })));

            AddStep("Run background processor", () => Add(processor = new TestBackgroundDataStoreProcessor()));
            AddUntilStep("Wait for completion", () => processor.Completed);

            AddAssert("Score not marked as failed", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.BackgroundReprocessingFailed), () => Is.False);
            AddAssert("Score version not upgraded", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.TotalScoreVersion), () => Is.EqualTo(30000001));
        }

        [Test]
        public void TestModMultiplierUpgrade()
        {
            ScoreInfo scoreInfo = null!;

            AddStep("Add score which requires upgrade (and has beatmap)", () =>
            {
                Realm.Write(r =>
                {
                    r.Add(scoreInfo = new ScoreInfo(ruleset: r.All<RulesetInfo>().First(), beatmap: r.All<BeatmapInfo>().First())
                    {
                        TotalScoreVersion = 30000016,
                        TotalScore = 1_040_000,
                        TotalScoreWithoutMods = 1_000_000,
                        Mods = [new OsuModDoubleTime { SpeedChange = { Value = 1.25 } }]
                    });
                });
            });

            TestBackgroundDataStoreProcessor processor = null!;
            AddStep("Run background processor", () => Add(processor = new TestBackgroundDataStoreProcessor()));
            AddUntilStep("Wait for completion", () => processor.Completed);

            AddAssert("Score version upgraded", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.TotalScoreVersion), () => Is.EqualTo(LegacyScoreEncoder.LATEST_VERSION));
            AddAssert("Total score corrected", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.TotalScore), () => Is.EqualTo(1_082_000));
            AddAssert("Score not marked as failed", () => Realm.Run(r => r.Find<ScoreInfo>(scoreInfo.ID)!.BackgroundReprocessingFailed), () => Is.False);
        }

        /// <summary>
        /// Rewind Trainer: scores from before the speed was saved get it from the practice record, if it's clear which play they are from.
        /// </summary>
        [Test]
        public void TestRewindScoresGetTheirSpeed()
        {
            Guid played = Guid.Empty, otherCount = Guid.Empty, random = Guid.Empty, plain = Guid.Empty;
            var now = DateTimeOffset.Now;

            AddStep("add scores and their record", () => Realm.Write(r =>
            {
                r.RemoveAll<ScoreInfo>();
                var map = r.All<BeatmapInfo>().AsEnumerable().First(b => b.Ruleset.ShortName == "osu");

                played = add(22, now, new OsuModRewindOverloadOnMiss());
                otherCount = add(5, now, new OsuModRewindOverloadOnMiss());
                random = add(7, now.AddDays(-2), new OsuModRewindOverloadOnMiss(), new OsuModRandom());
                plain = add(22, now, new OsuModRewindOnMiss());

                Guid add(int rewinds, DateTimeOffset date, params Mod[] mods)
                {
                    mods.OfType<ModRewind>().Single().Rewinds = rewinds;
                    double worth = mods.OfType<OsuModRandom>().Any() ? 0.7 : 1;

                    return r.Add(new ScoreInfo(ruleset: map.Ruleset, beatmap: map)
                    {
                        TotalScoreVersion = LegacyScoreEncoder.LATEST_VERSION,
                        TotalScoreWithoutMods = 500_000,
                        TotalScore = (long)(500_000 * worth),
                        Date = date,
                        APIMods = ModRewind.WithRewindCounts(mods),
                    }).ID;
                }

                LocalStorage.Delete(PracticeLog.FILENAME);

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                using (var writer = new StreamWriter(stream))
                {
                    writePlay("a", now.AddDays(-2).AddMinutes(-4), new[] { "RO", "RD" }, 7, 0.9);
                    writePlay("b", now.AddMinutes(-30), new[] { "RO" }, 22, 0.5);
                    writePlay("c", now.AddMinutes(-6), new[] { "RO" }, 22, 0.649);

                    void writePlay(string id, DateTimeOffset at, string[] mods, int rewinds, double topSpeed)
                    {
                        writer.Write(JsonConvert.SerializeObject(new { t = "play", v = 7, id, at = at.ToUniversalTime(), ruleset = "osu", mods = mods.Select(acronym => new { acronym }), map = map.MD5Hash, speedsUp = true }) + "\n");
                        writer.Write(JsonConvert.SerializeObject(new { t = "speed", id, at = 100, speed = topSpeed > 0.64 && topSpeed < 0.65 ? 0.64 : 1.1 }) + "\n");
                        writer.Write(JsonConvert.SerializeObject(new { t = "end", id, rewinds, finished = true, topSpeed }) + "\n");
                    }
                }
            }));

            TestBackgroundDataStoreProcessor processor = null!;
            AddStep("run background processor", () => Add(processor = new TestBackgroundDataStoreProcessor()));
            AddUntilStep("wait for completion", () => processor.Completed);

            // The last play says 64.9%, but it never played faster than 64%.
            AddAssert("its own play's speed", () => of(played), () => Is.EqualTo((0.64, 320_000L, 22)));
            AddAssert("with another mod", () => of(random), () => Is.EqualTo((0.9, 315_000L, 7)));
            AddAssert("no play with as many rewinds", () => of(otherCount), () => Is.EqualTo(((double?)null, 500_000L, 5)));
            AddAssert("other mods left alone", () => of(plain), () => Is.EqualTo(((double?)null, 500_000L, 22)));

            AddStep("run again", () => Add(processor = new TestBackgroundDataStoreProcessor()));
            AddUntilStep("wait for completion", () => processor.Completed);
            AddAssert("not twice", () => of(played), () => Is.EqualTo((0.64, 320_000L, 22)));

            (double?, long, int?) of(Guid id) => Realm.Run(r =>
            {
                var score = r.Find<ScoreInfo>(id)!;
                return (ModRewind.TopSpeedIn(score), score.TotalScore, ModRewind.RewindsIn(score));
            });
        }

        public partial class TestBackgroundDataStoreProcessor : BackgroundDataStoreProcessor
        {
            protected override int TimeToSleepDuringGameplay => 10;

            protected override bool SkipProcessing => false;

            public bool Completed => ProcessingTask.IsCompleted;
        }
    }
}
