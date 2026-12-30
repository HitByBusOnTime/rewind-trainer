// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Graphics.Containers;
using osu.Framework.Logging;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Graphics.Sprites;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Scoring;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play;
using osu.Game.Tests.Visual;
using osuTK;
using osuTK.Input;

namespace osu.Game.Rulesets.Osu.Tests.Mods
{
    /// <summary>
    /// In a part of a Practice map chosen for the player's timing, a hit that isn't a 300 rewinds as a miss does. Elsewhere it doesn't
    /// (2026-12-20, "do all of them" to "Accuracy, not only misses. Getting good also means turning 100s into 300s").
    /// </summary>
    public partial class TestSceneOsuModRewindTimingParts : OsuModTestScene
    {
        /// <summary>
        /// The circle hit late, not a 300, until it has been once. In the first part.
        /// </summary>
        private const double late_circle = 1900;

        /// <summary>
        /// How many times that one is hit late.
        /// </summary>
        private int timesLate = 1;

        /// <summary>
        /// A circle that isn't pressed the first time.
        /// </summary>
        private double? forgotten;

        private bool wasForgotten;

        private ScheduledDelegate? player;
        private double lastPress;
        private IReadOnlyList<PracticePart> parts = Array.Empty<PracticePart>();

        /// <summary>
        /// The results of the late circle, in turn.
        /// </summary>
        private readonly List<HitResult> lateResults = new List<HitResult>();

        /// <summary>
        /// What the mod says it rewound for, with the result and the circle. A busy computer can skip over a press, which is a miss and rewinds too.
        /// </summary>
        private readonly List<string> rewoundFor = new List<string>();

        private static bool notBest(HitResult result) => result is HitResult.Ok or HitResult.Meh;

        private void listen(LogEntry entry)
        {
            if (!entry.Message.StartsWith("[rewind] ", StringComparison.Ordinal))
                return;

            lock (rewoundFor)
                rewoundFor.Add(entry.Message);
        }

        /// <summary>
        /// How many rewinds were for a hit that wasn't a 300, at a circle or at any.
        /// </summary>
        private int rewoundForNotBest(double? circle = null)
        {
            lock (rewoundFor)
            {
                return rewoundFor.Count(m => (m.Contains(": Ok on ", StringComparison.Ordinal) || m.Contains(": Meh on ", StringComparison.Ordinal))
                                             && (circle == null || m.Contains($" on HitCircle at {circle:N0},", StringComparison.Ordinal)));
            }
        }

        [SetUpSteps]
        public void SetUpClock() => AddStep("refuse big jumps, as release builds do", () =>
        {
            // Still pressing keys if an earlier test failed.
            player?.Cancel();
            FrameStabilityContainer.StrictClockJumpsInTests = true;
            lastPress = double.NegativeInfinity;
            timesLate = 1;
            forgotten = null;
            wasForgotten = false;
            LocalConfig.SetValue(OsuSetting.AudioOffset, 0.0);
            lateResults.Clear();

            lock (rewoundFor)
                rewoundFor.Clear();

            Logger.NewEntry -= listen;
            Logger.NewEntry += listen;
        });

        [TearDownSteps]
        public void TearDownPlayer() => AddStep("stop playing", () =>
        {
            player?.Cancel();
            Logger.NewEntry -= listen;
        });

        [OneTimeTearDown]
        public void TearDownStrictClock() => FrameStabilityContainer.StrictClockJumpsInTests = false;

        /// <summary>
        /// Around a ring, so all are as far from the one before.
        /// </summary>
        private static Vector2 positionOf(int index)
        {
            float angle = index % 8 * MathF.PI / 4;
            return new Vector2(256, 192) + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 130;
        }

        private void createPlay(Mod mod, params double[] circles)
        {
            CreateModTest(new ModTestData
            {
                Mod = mod,
                Autoplay = false,
                CreateBeatmap = () => new Beatmap { PracticeParts = parts.ToList(), HitObjects = circles.Select((t, i) => (HitObject)new HitCircle { StartTime = t, Position = positionOf(i) }).ToList() },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            // Test steps only run every so often, too coarse to hit a circle on time, so check every frame instead.
            AddStep("play, hitting one circle late", () =>
            {
                Player.DrawableRuleset.NewResult += r =>
                {
                    if (r.HitObject.StartTime == late_circle)
                        lateResults.Add(r.Type);

                    if (r.HitObject.StartTime == forgotten && !r.IsHit)
                        wasForgotten = true;
                };

                player = Scheduler.AddDelayed(() =>
                {
                    // A failed step leaves this running into the next test, after its player has gone.
                    if (Player?.GameplayClockContainer == null || !Player.IsLoaded || !Player.GameplayClockContainer.IsRunning)
                        return;

                    double t = Player.GameplayClockContainer.CurrentTime;

                    if (t < lastPress - 100)
                        lastPress = double.NegativeInfinity;

                    for (int i = 0; i < circles.Length; i++)
                    {
                        double circle = circles[i];

                        if (circle == forgotten && !wasForgotten)
                            continue;

                        var windows = Player.DrawableRuleset.Objects.First(o => o.StartTime == circle).HitWindows;
                        double great = windows.WindowFor(HitResult.Great);

                        // A 300, or the late one not a 300 until it has been: later than a 300 can be, before it's a miss.
                        // The test clock moves in steps, so each is as wide as it can be.
                        var (from, to) = circle == late_circle && lateResults.Count(notBest) < timesLate
                            ? (great + 5, windows.WindowFor(HitResult.Meh) - 10)
                            : (-60, great - 20);

                        if (t < circle + from || t > circle + to || lastPress >= circle + from)
                            continue;

                        lastPress = t;
                        InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(positionOf(i)));
                        InputManager.PressKey(Key.Z);
                        InputManager.ReleaseKey(Key.Z);
                    }
                }, 0, true);
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TestALateHitRewindsOnlyInAPartForTiming(bool forTiming)
        {
            AddStep(forTiming ? "a map whose first part is for timing" : "a map of two parts for misses", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(PracticeLog.NOTES_FILENAME);

                // With wide hit windows, so the other circles are 300s.
                var easy = new BeatmapDifficulty { OverallDifficulty = 0 };
                parts = new[] { new PracticePart("one", 11000, 12500, 1000, easy, Timing: forTiming), new PracticePart("two", 53800, 55300, 3800, easy) };
            });

            createPlay(new OsuModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } },
                Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("hit late, not a 300", () => lateResults.Count(notBest), () => Is.GreaterThan(0));

            if (forTiming)
                AddAssert("rewound for every such hit", () => rewoundForNotBest(late_circle), () => Is.EqualTo(lateResults.Count(notBest)));
            else
                AddAssert("never rewound for a hit", () => rewoundForNotBest(), () => Is.Zero);

            JArray late = null!;
            AddUntilStep("its first try was recorded", () => (late = firstTryAt(late_circle)) != null);
            AddAssert(forTiming ? "recorded as missed" : "recorded as hit if it was", () => (int)late[2]!, () => Is.EqualTo(forTiming || !notBest(lateResults[0]) ? 1 : 0));

            AddAssert("with how late, if it was hit", () => !notBest(lateResults[0]) || (double?)late[1] > greatAtEasiest);

            if (forTiming)
            {
                AddAssert("the play says which part is for timing", () => readRecord()?.First(l => (string?)l["t"] == "play")["parts"]?.Select(p => (bool?)p["timing"] == true),
                    () => Is.EqualTo(new[] { true, false }));
            }
        }

        /// <summary>
        /// Where the player usually has some hits that aren't 300s, fewer than that in a pass through the part play on: they pass it by beating their usual
        /// (2026-12-20: "the circles required SS presses nearly to count as hit", then "whathever its the best for improving the player").
        /// </summary>
        [Test]
        public void TestFewerThanUsualPlaysOn()
        {
            AddStep("a map whose first part is for timing, where 2 in 5 hits usually aren't 300s", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(PracticeLog.NOTES_FILENAME);

                var easy = new BeatmapDifficulty { OverallDifficulty = 0 };
                parts = new[] { new PracticePart("one", 11000, 12500, 1000, easy, Timing: true, UsualNotBest: 0.4), new PracticePart("two", 53800, 55300, 3800, easy) };
            });

            createPlay(new OsuModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } },
                Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("hit late, not a 300", () => lateResults.Count(notBest), () => Is.GreaterThan(0));
            AddAssert("never rewound for it: one of six is fewer than usual", () => rewoundForNotBest(), () => Is.Zero);

            JArray late = null!;
            AddUntilStep("its first try was recorded", () => (late = firstTryAt(late_circle)) != null);
            AddAssert("recorded as hit", () => (int)late[2]!, () => Is.Zero);
        }

        /// <summary>
        /// In a foundation only an SS will do with Rewind Overload, whichever part it is: it says so where it begins, and that the hit wasn't perfect where it goes back
        /// (2026-12-24: "make it so it needs to be done SS", "visual inticators for SS that say not pressed perfectly or something", "just to be a small pause and to be writhen just SS").
        /// </summary>
        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true, true)]
        public void TestAFoundationNeedsAnSS(bool slowsDown, bool first, bool hidden = false)
        {
            var said = new List<string>();
            var signs = new List<(bool running, double at)>();
            bool lateInIt = slowsDown && first;

            AddStep($"a map whose {(first ? "first" : "second")} part is a foundation", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(PracticeLog.NOTES_FILENAME);
                said.Clear();
                signs.Clear();

                var easy = new BeatmapDifficulty { OverallDifficulty = 0 };
                parts = new[] { new PracticePart("one", 11000, 12500, 1000, easy, Foundation: first, Hidden: hidden ? true : null), new PracticePart("two", 53800, 55300, 3800, easy, Foundation: !first) };
            });

            createPlay(slowsDown ? new OsuModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } } : new OsuModRewindOnMiss(),
                Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            ScheduledDelegate? watcher = null;
            AddStep("watch what it says", () =>
            {
                var watched = Player;
                watcher = Scheduler.AddDelayed(() =>
                {
                    if (Player != watched || !watched.IsLoaded)
                        return;

                    said.AddRange(wordsOfMarks(watched).Except(said).ToList());

                    if (watched.ChildrenOfType<FoundationSign>().Any(s => s.Shown == (hidden ? "SS Hidden" : "SS")))
                        signs.Add((watched.GameplayClockContainer.IsRunning, watched.GameplayClockContainer.CurrentTime));
                }, 0, true);
            });

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop watching", () => watcher?.Cancel());
            AddAssert("hit late, not a 300", () => lateResults.Count(notBest), () => Is.GreaterThan(0));

            if (!lateInIt)
                AddAssert("never rewound for a hit", () => rewoundForNotBest(), () => Is.Zero);
            else
            {
                AddAssert("rewound for every such hit", () => rewoundForNotBest(late_circle), () => Is.EqualTo(lateResults.Count(notBest)));
                AddAssert("says it wasn't perfect", () => said, () => Has.Some.StartsWith("not perfect, too late"));

                JObject rewind = null!;
                AddUntilStep("the rewind was recorded", () => (rewind = readRecord()?.FirstOrDefault(l => (string?)l["t"] == "rewind" && (double?)l["missed"] == late_circle)!) != null);
                AddAssert("as one that says nothing about misses", () => ((bool?)rewind["forSS"], (bool?)rewind["first"]), () => Is.EqualTo(((bool?)true, (bool?)false)));

                JArray late = null!;
                AddUntilStep("its first try was recorded", () => (late = firstTryAt(late_circle)) != null);
                AddAssert("as hit", () => (int)late[2]!, () => Is.EqualTo(notBest(lateResults[0]) ? 0 : 1));
                AddAssert("nor does it teach the next play", () => PracticeHistory.AllLines(LocalStorage).Any(l => l.Contains("\"forSS\"", StringComparison.Ordinal)), () => Is.False);
            }

            if (!slowsDown)
            {
                AddAssert("nothing is said", () => signs, () => Is.Empty);
                return;
            }

            AddAssert("says SS", () => signs, () => Is.Not.Empty);

            if (first)
                AddAssert("from the start, before the first note", () => signs[0].at, () => Is.LessThan(1000));
            else
            {
                AddAssert("in a pause between the parts", () => signs.Where(s => !s.running).Select(s => s.at).ToList(), () => Has.Count.GreaterThan(1).And.All.InRange(2500, 3800));
                AddAssert("only there", () => signs.Select(s => s.at), () => Has.None.LessThan(2500));
            }

            JToken? foundation = null;
            AddUntilStep("the record says how it went", () => (foundation = readRecord()?.LastOrDefault(l => (string?)l["t"] == "end")?["foundations"]?.Single()) != null);
            AddAssert("done", () => (bool)foundation!["done"]!, () => Is.True);
            AddAssert("and how many times it went back", () => (int)foundation!["rewinds"]!, () => lateInIt ? Is.GreaterThan(0) : Is.GreaterThanOrEqualTo(0));
        }

        private static IEnumerable<string> wordsOfMarks(Player player) => player.ChildrenOfType<CompositeDrawable>().Where(d => d.GetType().Name == "MissMarkDisplay")
                                                                                 .SelectMany(m => m.ChildrenOfType<OsuSpriteText>()).Select(t => t.Text.ToString());

        /// <summary>
        /// Where a part says how accurate it has to be played, a hit that's further off goes back as a miss does and says why. It isn't one in the record. Before its first note it says how accurate
        /// (2026-12-24: "if you miss because it uses that for the visual indicator to say that and when a section uses this to tell at the start of it").
        /// </summary>
        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void TestAPartHasToBeAccurate(bool overload, bool first)
        {
            var said = new List<string>();
            var signs = new List<(string text, double at)>();

            AddStep($"a map whose {(first ? "first" : "second")} part is stricter", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(PracticeLog.NOTES_FILENAME);
                said.Clear();
                signs.Clear();

                // A 300 is always good enough, and what isn't one (the late circle) never is.
                var easy = new BeatmapDifficulty { OverallDifficulty = 0 };
                parts = new[]
                {
                    new PracticePart("one", 11000, 12500, 1000, easy, Accuracy: first ? 0.6 : null),
                    new PracticePart("two", 53800, 55300, 3800, easy, Accuracy: first ? null : 0.6),
                };
            });

            createPlay(overload ? new OsuModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } } : new OsuModRewindOnMiss(),
                Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            ScheduledDelegate? watcher = null;
            AddStep("watch what it says", () =>
            {
                var watched = Player;
                watcher = Scheduler.AddDelayed(() =>
                {
                    if (Player != watched || !watched.IsLoaded)
                        return;

                    said.AddRange(wordsOfMarks(watched).Except(said).ToList());

                    if (watched.ChildrenOfType<PartSign>().Select(s => s.Shown).FirstOrDefault(s => s != null) is string sign)
                        signs.Add((sign, watched.GameplayClockContainer.CurrentTime));
                }, 0, true);
            });

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop watching", () => watcher?.Cancel());
            AddAssert("hit late", () => lateResults.Count(notBest), () => Is.GreaterThan(0));

            AddAssert("says how accurate", () => signs.Select(s => s.text).Distinct(), () => Is.EqualTo(new[] { "Accuracy 60%" }));
            AddAssert("before it begins", () => signs[0].at, () => first ? Is.LessThan(1000) : Is.InRange(1300, 3800));

            if (!first)
            {
                AddAssert("never rewound for a hit", () => rewoundForNotBest(), () => Is.Zero);
                return;
            }

            AddAssert("rewound for every such hit", () => rewoundForNotBest(late_circle), () => Is.EqualTo(lateResults.Count(notBest)));
            AddAssert("says it wasn't accurate enough", () => said, () => Has.Some.StartsWith("not accurate enough, too late"));

            JObject rewind = null!;
            AddUntilStep("the rewind was recorded", () => (rewind = readRecord()?.FirstOrDefault(l => (string?)l["t"] == "rewind" && (double?)l["missed"] == late_circle)!) != null);
            AddAssert("as one that says nothing about misses", () => !notBest(lateResults[0]) || ((bool?)rewind["forSS"] == true && (bool?)rewind["first"] == false));

            JArray late = null!;
            AddUntilStep("its first try was recorded", () => (late = firstTryAt(late_circle)) != null);
            AddAssert("as hit", () => (int)late[2]!, () => Is.EqualTo(notBest(lateResults[0]) ? 0 : 1));
            AddAssert("the play says how accurate", () => readRecord()?.First(l => (string?)l["t"] == "play")["parts"]?.Select(p => (double?)p["accuracy"]), () => Is.EqualTo(new double?[] { 0.6, null }));
        }

        /// <summary>
        /// In a hard part any hit will do until something is missed. The pass that gets past that has to be accurate, and asks for less each time it wasn't
        /// (2026-12-30: "whouldnt the accuracy be in this to make more mistakes to learn more so why its so insenificant").
        /// </summary>
        [TestCase(true, true)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        public void TestHasToBeAccurateAfterAMiss(bool overload, bool misses)
        {
            var said = new List<string>();

            AddStep("a hard part, played with one circle always late", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                LocalStorage.Delete(PracticeLog.NOTES_FILENAME);
                timesLate = int.MaxValue;
                forgotten = misses ? 2200 : null;

                // Within 60 of the 200 ms it can be off, and within 130 the time after. It's late by more than the 80 ms a 300 can be.
                var easy = new BeatmapDifficulty { OverallDifficulty = 0 };
                parts = new[] { new PracticePart("one", 11000, 12500, 1000, easy, Accuracy: 0.7, AccurateAfterMiss: true), new PracticePart("two", 53800, 55300, 3800, easy, AccurateAfterMiss: false) };
            });

            createPlay(overload ? new OsuModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } } : new OsuModRewindOnMiss(),
                Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            ScheduledDelegate? watcher = null;
            AddStep("watch what it says", () =>
            {
                var watched = Player;
                watcher = Scheduler.AddDelayed(() =>
                {
                    if (Player == watched && watched.IsLoaded)
                        said.AddRange(wordsOfMarks(watched).Except(said).ToList());
                }, 0, true);
            });

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop watching", () => watcher?.Cancel());
            AddAssert("hit late the first time", () => notBest(lateResults[0]));

            if (!misses)
            {
                AddAssert("any hit will do", () => rewoundForNotBest(), () => Is.Zero);
                return;
            }

            AddAssert("any hit will do until the miss", () =>
            {
                lock (rewoundFor)
                    return rewoundFor[0];
            }, () => Does.Contain("Miss on HitCircle at 2,200"));

            // Then too far off for the level, and for half and a quarter of it if a busy computer pressed it as late as that.
            AddAssert("then it has to be closer", () => rewoundForNotBest(late_circle), () => Is.InRange(1, 3));
            AddAssert("it goes on all the same", () => notBest(lateResults[^1]));
            AddAssert("says it wasn't accurate enough", () => said, () => Has.Some.StartsWith("not accurate enough, too late"));

            List<JObject> late = null!;
            AddUntilStep("the rewinds were recorded", () => (late = readRecord()?.Where(l => (string?)l["t"] == "rewind" && (double?)l["missed"] == late_circle).ToList()!) != null && late.Count > 0);
            AddAssert("as ones that say nothing about misses", () => late.Select(l => (bool?)l["forSS"]), () => Has.All.EqualTo(true));
            AddAssert("nothing got slower for it", () => late.Select(l => (double)l["speed"]!), () => Has.All.EqualTo(1));
            AddAssert("the miss is one", () => (bool?)readRecord()!.First(l => (string?)l["t"] == "rewind")["forSS"], () => Is.Null);
            AddAssert("the play says which parts", () => readRecord()?.First(l => (string?)l["t"] == "play")["parts"]?.Select(p => (bool?)p["accurateAfterMiss"]), () => Is.EqualTo(new bool?[] { true, false }));
        }

        /// <summary>
        /// How late a 300 can be at the easiest overall difficulty.
        /// </summary>
        private static double greatAtEasiest
        {
            get
            {
                var windows = new OsuHitWindows();
                windows.SetDifficulty(0);
                return windows.WindowFor(HitResult.Great);
            }
        }

        /// <summary>
        /// The first try at a note in the latest play, as recorded for <see cref="PracticeSpots.TimingSpots"/>: when, how late, whether missed and the speed.
        /// </summary>
        private JArray? firstTryAt(double time)
        {
            try
            {
                if (!LocalStorage.Exists(PracticeLog.NOTES_FILENAME))
                    return null;

                if (readRecord() is not List<JObject> record)
                    return null;

                using (var stream = LocalStorage.GetStream(PracticeLog.NOTES_FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    var notes = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse)
                                      .LastOrDefault(l => (string?)l["t"] == "notes" && (string?)l["id"] == (string?)record[0]["id"]);
                    return notes?["tries"]?.OfType<JArray>().FirstOrDefault(t => (double?)t[0] == time);
                }
            }
            catch (IOException)
            {
                // Being written to right now.
                return null;
            }
        }

        /// <summary>
        /// The lines of the latest play: an earlier test's play can still be ending, into the same file.
        /// </summary>
        private List<JObject>? readRecord()
        {
            try
            {
                if (!LocalStorage.Exists(PracticeLog.FILENAME))
                    return null;

                List<JObject> lines;

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                    lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToList();

                string? id = (string?)lines.LastOrDefault(l => (string?)l["t"] == "play")?["id"];
                lines.RemoveAll(l => (string?)l["id"] != id);
                return lines.Count == 0 ? null : lines;
            }
            catch (IOException)
            {
                return null;
            }
        }
    }
}
