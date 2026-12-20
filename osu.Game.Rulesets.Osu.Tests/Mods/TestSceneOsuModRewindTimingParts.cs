// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Logging;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Scoring;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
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
                        var windows = Player.DrawableRuleset.Objects.First(o => o.StartTime == circle).HitWindows;
                        double great = windows.WindowFor(HitResult.Great);

                        // A 300, or the late one not a 300 until it has been: later than a 300 can be, before it's a miss.
                        // The test clock moves in steps, so each is as wide as it can be.
                        var (from, to) = circle == late_circle && !lateResults.Any(notBest)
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
