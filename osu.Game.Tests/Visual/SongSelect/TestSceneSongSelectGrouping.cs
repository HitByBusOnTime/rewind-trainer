// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics.Containers;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Framework.Utils;
using osu.Game.Beatmaps;
using osu.Game.Collections;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Extensions;
using osu.Game.Localisation;
using osu.Game.Models;
using osu.Game.Online.API;
using osu.Game.Online.API.Requests.Responses;
using osu.Game.Rulesets.Mods;
using osu.Game.Scoring;
using osu.Game.Screens.Select;
using osu.Game.Screens.Select.Filter;
using osu.Game.Tests.Resources;

namespace osu.Game.Tests.Visual.SongSelect
{
    /// <summary>
    /// Test suite for grouping modes which require the presence of API / realm.
    /// All other grouping modes are tested separately in <see cref="BeatmapCarouselFilterGroupingTest"/>.
    /// </summary>
    public partial class TestSceneSongSelectGrouping : SongSelectTestScene
    {
        private BeatmapCarouselFilterGrouping grouping => Carousel.Filters.OfType<BeatmapCarouselFilterGrouping>().Single();

        [SetUp]
        public void SetUp() => Schedule(() => API.Logout());

        [Test]
        public void TestFolderBarShowsInSongSelect()
        {
            double[] stars = { 1.5, 2.5, 3.5 };

            foreach (double star in stars)
                ImportBeatmapForRuleset(set =>
                {
                    foreach (var beatmap in set.Beatmaps)
                        beatmap.StarRating = star;
                }, 2, 0);

            LoadSongSelect();
            SortAndGroupBy(SortMode.Difficulty, GroupMode.Difficulty);
            WaitForFiltering();

            AddUntilStep("the folder bar shows on its own", () => SongSelect.ChildrenOfType<GroupNavigator>().Single().Alpha, () => Is.GreaterThan(0));

            // The first version drew the buttons as two blocks covering the whole list.
            AddUntilStep("small labels stacked at the top of the list: the folder above, the open one, the one below", () =>
            {
                var navigator = SongSelect.ChildrenOfType<GroupNavigator>().Single();
                var list = Carousel.ScreenSpaceDrawQuad;
                var current = navigator.Current.ScreenSpaceDrawQuad;
                var above = navigator.Previous.ScreenSpaceDrawQuad;
                var below = navigator.Next.ScreenSpaceDrawQuad;

                bool small(osu.Framework.Graphics.Primitives.Quad q) => q.Height < 40 && q.Width < list.Width / 3;

                return (navigator.Previous.Alpha > 0 || navigator.Next.Alpha > 0)
                       && small(current) && current.Centre.Y < list.Centre.Y
                       && (navigator.Previous.Alpha == 0 || (small(above) && above.Centre.Y < current.Centre.Y))
                       && (navigator.Next.Alpha == 0 || (small(below) && below.Centre.Y > current.Centre.Y && below.Centre.Y < list.Centre.Y));
            });

            // Song select opens on a map, so a folder is already open: go to the one below it, or above it when it's the last.
            string expected = string.Empty;

            AddUntilStep("a folder is open", () => Carousel.OpenGroup, () => Is.Not.Null);
            AddStep("click the next folder", () =>
            {
                var groups = Carousel.GetGroups();
                int open = groups.ToList().FindIndex(g => g.Equals(Carousel.OpenGroup));
                bool last = open == groups.Count - 1;

                expected = groups[last ? open - 1 : open + 1].Title.ToString();

                var navigator = SongSelect.ChildrenOfType<GroupNavigator>().Single();
                (last ? navigator.Previous : navigator.Next).TriggerClick();
            });
            AddUntilStep("that folder is open and the bar says so", () => SongSelect.ChildrenOfType<GroupNavigator>().Single().CurrentText.ToString(), () => Is.EqualTo(expected));
            AddAssert("the song list agrees", () => Carousel.OpenGroup?.Title.ToString(), () => Is.EqualTo(expected));
        }

        #region Collection grouping

        /// <summary>
        /// Rewind Trainer: the Practice map comes back after every few maps. Playing it the second time must not lead back to the first, or what's next would be wrong.
        /// </summary>
        [Test]
        public void TestPracticeMapMoreThanOnce()
        {
            foreach (double star in new[] { 1.5, 2.5, 3.5 })
                ImportBeatmapForRuleset(set =>
                {
                    foreach (var beatmap in set.Beatmaps)
                        beatmap.StarRating = star;
                }, 1, 0);

            ImportBeatmapForRuleset(set =>
            {
                set.ID = PracticeMapUpdater.SET_ID;
                foreach (var beatmap in set.Beatmaps)
                    beatmap.StarRating = 9;
            }, 1, 0);

            AddStep("nothing played with a rewind mod yet", () => Dependencies.Get<Storage>().Delete(PracticeLog.FILENAME));

            LoadSongSelect();
            SortBy(SortMode.Practice);
            WaitForFiltering();
            AddAssert("after every two maps", () => shown().Select(m => m.Beatmap.StarRating), () => Is.EqualTo(new[] { 9, 1.5, 2.5, 9, 3.5, 9 }));
            AddAssert("numbered through", () => shown().Select(m => m.Place), () => Is.EqualTo(new int?[] { 1, 2, 3, 4, 5, 6 }));

            AddStep("select the second one", () => Carousel.ChildrenOfType<PanelBeatmapStandalone>().Single(p => (p.Item?.Model as GroupedBeatmap)?.Place == 4).TriggerClick());
            AddUntilStep("selected", () => Beatmap.Value.BeatmapInfo.StarRating, () => Is.EqualTo(9));
            isStillTheSecond();
            AddAssert("only one is", () => Carousel.ChildrenOfType<PanelBeatmapStandalone>().Count(p => p.Item != null && p.Selected.Value), () => Is.EqualTo(1));

            // It's made again after every play.
            AddStep("it changes", () => Dependencies.Get<RealmAccess>().Write(r =>
            {
                var beatmap = r.Find<BeatmapSetInfo>(PracticeMapUpdater.SET_ID)!.Beatmaps.Single();

                beatmap.DifficultyName = "Standard: 5 parts of 2 maps";
                beatmap.Hash = beatmap.MD5Hash = "changed";
            }));
            AddUntilStep("changed in the list", () => shown().Where(m => m.Beatmap.StarRating == 9).Select(m => m.Beatmap.Hash), () => Is.All.EqualTo("changed"));
            WaitForFiltering();
            isStillTheSecond();

            SortBy(SortMode.Difficulty);
            WaitForFiltering();
            AddAssert("once in the other orders", () => shown().Count(m => m.Beatmap.StarRating == 9), () => Is.EqualTo(1));

            void isStillTheSecond() => AddUntilStep("still the second", () => (Carousel.CurrentGroupedBeatmap?.Place, Carousel.CurrentGroupedBeatmap?.Round), () => Is.EqualTo(((int?)4, (int?)1)));

            GroupedBeatmap[] shown() => Carousel.GetCarouselItems()!.Select(i => i.Model).OfType<GroupedBeatmap>().ToArray();
        }

        /// <summary>
        /// Rewind Trainer: sorted by "Practice", the maps to play are one after the other, with their numbers.
        /// </summary>
        [Test]
        public void TestPracticeOrder()
        {
            foreach (double star in new[] { 3.5, 1.5, 2.5 })
                ImportBeatmapForRuleset(set =>
                {
                    foreach (var beatmap in set.Beatmaps)
                    {
                        beatmap.StarRating = star;
                        beatmap.LastPlayed = star > 2 ? DateTimeOffset.Now.AddDays(-star) : null;
                    }
                }, 1, 0);

            AddStep("nothing played with a rewind mod yet", () => Dependencies.Get<Storage>().Delete(PracticeLog.FILENAME));

            LoadSongSelect();
            GroupBy(GroupMode.Difficulty);
            WaitForFiltering();
            AddAssert("no numbers", () => numbers(), () => Is.Empty);

            SortBy(SortMode.Practice);
            WaitForFiltering();
            AddAssert("one list", () => Config.Get<GroupMode>(OsuSetting.SongSelectGroupMode), () => Is.EqualTo(GroupMode.None));
            AddAssert("what's new, then what wasn't played for longest", () => shown().Select(m => m.Beatmap.StarRating), () => Is.EqualTo(new[] { 1.5, 3.5, 2.5 }));
            AddUntilStep("numbered from the first", () => numbers(), () => Is.EqualTo(new[] { "1.", "2.", "3." }));

            AddStep("select the first", () => Beatmap.Value = Beatmaps.GetWorkingBeatmap(shown().First().Beatmap));
            SortBy(SortMode.Difficulty);
            WaitForFiltering();
            AddUntilStep("no numbers", () => numbers(), () => Is.Empty);

            SortBy(SortMode.Practice);
            WaitForFiltering();
            AddUntilStep("numbers again", () => numbers(), () => Is.EqualTo(new[] { "1.", "2.", "3." }));
            AddAssert("still selected", () => Carousel.CurrentGroupedBeatmap?.Beatmap.StarRating, () => Is.EqualTo(1.5));

            GroupBy(GroupMode.Difficulty);
            WaitForFiltering();
            AddAssert("groups can be turned on again", () => shown().Select(m => (m.Beatmap.StarRating, m.Place)), () => Is.EqualTo(new (double, int?)[] { (1.5, 1), (2.5, 3), (3.5, 2) }));

            GroupedBeatmap[] shown() => Carousel.GetCarouselItems()!.Select(i => i.Model).OfType<GroupedBeatmap>().ToArray();

            string[] numbers() => Carousel.ChildrenOfType<PanelBeatmapStandalone>().Where(p => p.Item != null).OrderBy(p => p.Item!.CarouselYPosition)
                                          .Select(p => p.Place.Text.ToString()).Where(t => t.Length > 0).ToArray();
        }

        [Test]
        public void TestCollectionGrouping()
        {
            ImportBeatmapForRuleset(0);
            ImportBeatmapForRuleset(0);
            ImportBeatmapForRuleset(0);

            BeatmapSetInfo[] beatmapSets = null!;

            AddStep("add collections", () =>
            {
                beatmapSets = Beatmaps.GetAllUsableBeatmapSets().OrderBy(b => b.OnlineID).ToArray();

                Dependencies.Get<RealmAccess>().Write(r =>
                {
                    r.RemoveAll<BeatmapCollection>();
                    r.Add(new BeatmapCollection("My Collection #1", beatmapSets[0].Beatmaps.Select(b => b.MD5Hash).ToList()));
                    r.Add(new BeatmapCollection("My Collection #2", beatmapSets[1].Beatmaps.Select(b => b.MD5Hash).ToList()));
                    r.Add(new BeatmapCollection("My Collection #3"));
                });
            });

            LoadSongSelect();
            GroupBy(GroupMode.Collections);
            WaitForFiltering();

            assertGroupPresent("My Collection #1", () => new[] { beatmapSets[0] });
            assertGroupPresent("My Collection #2", () => new[] { beatmapSets[1] });
            assertGroupPresent("Not in collection", () => new[] { beatmapSets[2] });
            assertGroupsCount(3);
        }

        [Test]
        public void TestCollectionGroupingUpdatesOnChange()
        {
            ImportBeatmapForRuleset(0);

            BeatmapSetInfo beatmapSet = null!;

            AddStep("add collections", () =>
            {
                beatmapSet = Beatmaps.GetAllUsableBeatmapSets().Single();

                Dependencies.Get<RealmAccess>().Write(r =>
                {
                    r.RemoveAll<BeatmapCollection>();
                    r.Add(new BeatmapCollection("My Collection #4"));
                });
            });

            LoadSongSelect();
            GroupBy(GroupMode.Collections);
            WaitForFiltering();

            AddAssert("collection not present", () => grouping.GroupItems.All(g => g.Key.Title != "My Collection #4"));

            AddAssert("no-collection group present", () =>
            {
                var group = grouping.GroupItems.Single(g => g.Key.Title == BeatmapCarouselFilterGroupingStrings.NotInCollection);
                return group.Value.Select(i => i.Model).OfType<GroupedBeatmapSet>().Single().BeatmapSet.Equals(beatmapSet);
            });

            AddStep("add beatmap to collection", () =>
            {
                Dependencies.Get<RealmAccess>().Write(r =>
                {
                    var collection = r.All<BeatmapCollection>().Single();
                    collection.BeatmapMD5Hashes.AddRange(beatmapSet.Beatmaps.Select(b => b.MD5Hash));
                });
            });

            WaitForFiltering();

            assertGroupPresent("My Collection #4", () => new[] { beatmapSet });
            assertGroupsCount(1);
        }

        #endregion

        #region My Maps grouping

        [Test]
        public void TestMyMapsGrouping()
        {
            ImportBeatmapForRuleset(s => ((RealmUser)s.Metadata.Author).Username = "user1", 3, 0);
            ImportBeatmapForRuleset(s => ((RealmUser)s.Metadata.Author).Username = "user2", 3, 0);
            ImportBeatmapForRuleset(s => ((RealmUser)s.Metadata.Author).Username = "user3", 3, 0);

            BeatmapSetInfo[] beatmapSets = null!;

            AddStep("get beatmaps", () => beatmapSets = Beatmaps.GetAllUsableBeatmapSets().OrderBy(b => b.OnlineID).ToArray());

            AddStep("log in", () =>
            {
                API.Login("user1", string.Empty);
                API.AuthenticateSecondFactor("abcdefgh");
            });

            LoadSongSelect();
            GroupBy(GroupMode.MyMaps);
            WaitForFiltering();

            assertGroupPresent("My maps", () => new[] { beatmapSets[0] });
            assertGroupsCount(1);
        }

        [Test]
        public void TestMyMapsGroupingRenamedUsername()
        {
            ImportBeatmapForRuleset(s =>
            {
                ((RealmUser)s.Metadata.Author).Username = "user1_old";
                ((RealmUser)s.Metadata.Author).OnlineID = DummyAPIAccess.DUMMY_USER_ID;
            }, 3, 0);
            ImportBeatmapForRuleset(s => ((RealmUser)s.Metadata.Author).Username = "user2", 3, 0);
            ImportBeatmapForRuleset(s => ((RealmUser)s.Metadata.Author).Username = "user3", 3, 0);

            BeatmapSetInfo[] beatmapSets = null!;

            AddStep("get beatmaps", () => beatmapSets = Beatmaps.GetAllUsableBeatmapSets().OrderBy(b => b.OnlineID).ToArray());

            AddStep("log in", () =>
            {
                API.Login("user1", string.Empty);
                API.AuthenticateSecondFactor("abcdefgh");
            });

            LoadSongSelect();
            GroupBy(GroupMode.MyMaps);
            WaitForFiltering();

            assertGroupPresent("My maps", () => new[] { beatmapSets[0] });
            assertGroupsCount(1);
        }

        [Test]
        public void TestMyMapsGroupingUpdatesOnUserChange()
        {
            ImportBeatmapForRuleset(s => ((RealmUser)s.Metadata.Author).Username = "user1", 3, 0);
            ImportBeatmapForRuleset(s => ((RealmUser)s.Metadata.Author).Username = "user2", 3, 0);
            ImportBeatmapForRuleset(s => ((RealmUser)s.Metadata.Author).Username = new GuestUser().Username, 3, 0);

            BeatmapSetInfo[] beatmapSets = null!;

            AddStep("get beatmaps", () => beatmapSets = Beatmaps.GetAllUsableBeatmapSets().OrderBy(b => b.OnlineID).ToArray());

            // stay logged out

            LoadSongSelect();
            GroupBy(GroupMode.MyMaps);
            WaitForFiltering();

            AddUntilStep("wait for placeholder visible", () => getPlaceholder()?.State.Value == Visibility.Visible);
            checkMatchedBeatmaps(0);

            AddStep("log in", () =>
            {
                API.Login("user2", string.Empty);
                API.AuthenticateSecondFactor("abcdefgh");
            });

            WaitForFiltering();

            assertGroupPresent("My maps", () => new[] { beatmapSets[1] });
            assertGroupsCount(1);
        }

        #endregion

        #region Rank Achieved grouping

        [Test]
        public void TestRankAchievedGrouping()
        {
            ImportBeatmapForRuleset(_ => { }, 1, 0);
            ImportBeatmapForRuleset(_ => { }, 1, 0);
            ImportBeatmapForRuleset(_ => { }, 1, 0);
            ImportBeatmapForRuleset(_ => { }, 1, 0);
            ImportBeatmapForRuleset(_ => { }, 1, 0);

            AddStep("log in", () =>
            {
                API.Login("user1", string.Empty); // match username in test scores.
                API.AuthenticateSecondFactor("abcdefgh");
            });

            BeatmapSetInfo[] beatmapSets = null!;

            AddStep("add scores", () =>
            {
                beatmapSets = Beatmaps.GetAllUsableBeatmapSets().OrderBy(b => b.OnlineID).ToArray();

                ScoreManager.Import(createTestScoreInfo(beatmapSets[0].Beatmaps[0], ScoreRank.SH));
                ScoreManager.Import(createTestScoreInfo(beatmapSets[1].Beatmaps[0], ScoreRank.A));
                ScoreManager.Import(createTestScoreInfo(beatmapSets[2].Beatmaps[0], ScoreRank.C));

                // score belonging to another user on an unplayed beatmap.
                ScoreManager.Import(createTestScoreInfo(beatmapSets[3].Beatmaps[0], ScoreRank.XH, s => s.User = new APIUser { Id = 1337, Username = "user2" }));

                // score belonging to another user on a played beatmap.
                ScoreManager.Import(createTestScoreInfo(beatmapSets[0].Beatmaps[0], ScoreRank.XH, s => s.User = new APIUser { Id = 1337, Username = "user2" }));

                // score belonging to local user but with less rank.
                ScoreManager.Import(createTestScoreInfo(beatmapSets[0].Beatmaps[0], ScoreRank.D));
            });

            LoadSongSelect();
            GroupBy(GroupMode.RankAchieved);
            WaitForFiltering();

            assertGroupPresent("Silver S", () => new[] { beatmapSets[0] });
            assertGroupPresent("A", () => new[] { beatmapSets[1] });
            assertGroupPresent("C", () => new[] { beatmapSets[2] });
            assertGroupPresent("Unplayed", () => new[] { beatmapSets[3], beatmapSets[4] });
            assertGroupsCount(4);
        }

        #endregion

        #region Benchmarks

        [Test]
        [Explicit("Manual benchmark")]
        public void TestPerformance()
        {
            const int sets_count = 100;
            const int diffs_count = 100;

            AddStep("log in", () =>
            {
                API.Login("user1", string.Empty); // match username in test scores.
                API.AuthenticateSecondFactor("abcdefgh");
            });

            int count = 0;

            AddStep("populate database", () =>
            {
                count = 0;

                Task.Factory.StartNew(() =>
                {
                    for (int i = 0; i < sets_count; i++)
                    {
                        var liveSet = Beatmaps.Import(TestResources.CreateTestBeatmapSetInfo(diffs_count, Rulesets.AvailableRulesets.ToArray()))!;

                        liveSet.PerformRead(s =>
                        {
                            foreach (var beatmap in s.Beatmaps
                                                     .GroupBy(b => b.Ruleset.OnlineID)
                                                     .Select(g => g.OrderBy(_ => RNG.Next()).Take(4)) // take 4 difficulties from each ruleset randomly
                                                     .SelectMany(g => g))
                            {
                                for (int k = 0; k < 3; k++) // create 3 scores per difficulty
                                    ScoreManager.Import(createTestScoreInfo(beatmap));
                            }
                        });

                        count++;
                    }
                }, TaskCreationOptions.LongRunning);
            });

            AddUntilStep("wait for population", () => count, () => Is.GreaterThan(sets_count / 3));
            AddUntilStep("this takes a while", () => count, () => Is.GreaterThan(sets_count / 3 * 2));
            AddUntilStep("maybe they are done now", () => count, () => Is.EqualTo(sets_count));

            LoadSongSelect();
        }

        #endregion

        private void assertGroupsCount(int expected)
        {
            AddAssert($"groups = {expected}", () => grouping.GroupItems, () => Has.Count.EqualTo(expected));
        }

        private void assertGroupPresent(string name, Func<IEnumerable<BeatmapSetInfo>> getBeatmaps)
        {
            AddAssert($"\"{name}\" present", () =>
            {
                var group = grouping.GroupItems.Single(g => g.Key.Title.ToString() == name);
                var actualBeatmaps = group.Value.Select(i => i.Model).OfType<GroupedBeatmap>().Select(gb => gb.Beatmap).OrderBy(b => b.ID);
                var expectedBeatmaps = getBeatmaps().SelectMany(s => s.Beatmaps).OrderBy(b => b.ID);
                return actualBeatmaps.SequenceEqual(expectedBeatmaps);
            });
        }

        private NoResultsPlaceholder? getPlaceholder() => SongSelect.ChildrenOfType<NoResultsPlaceholder>().FirstOrDefault();

        private void checkMatchedBeatmaps(int expected) => AddUntilStep($"{expected} matching shown", () => Carousel.MatchedBeatmapsCount, () => Is.EqualTo(expected));

        private ScoreInfo createTestScoreInfo(BeatmapInfo beatmap, ScoreRank? rank = null, Action<ScoreInfo>? applyToScore = null)
        {
            var score = TestResources.CreateTestScoreInfo(beatmap);
            score.User = API.LocalUser.Value;
            score.Rank = rank ?? Enum.GetValues<ScoreRank>().MinBy(_ => RNG.Next());
            score.TotalScore = (long)(((double)score.Rank + 1) / (Enum.GetValues<ScoreRank>().Length + 1) * 1000000);
            score.Date = DateTimeOffset.Now;
            applyToScore?.Invoke(score);
            return score;
        }
    }
}
