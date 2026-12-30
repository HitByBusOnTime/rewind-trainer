// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Extensions;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Configuration;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Judgements;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.Objects.Drawables.Connections;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Screens.Play;
using osu.Game.Screens.Ranking;
using osu.Game.Tests.Visual;
using osuTK;
using osuTK.Input;

namespace osu.Game.Rulesets.Osu.Tests.Mods
{
    /// <summary>
    /// Rewind Overload in play: a spot missed over and over slows down, speeds up again as it's hit, then the map goes on.
    /// </summary>
    public partial class TestSceneOsuModRewindOverload : OsuModTestScene
    {
        private const double stuck_at = 3000;

        private ScheduledDelegate? player;
        private bool hitting;
        private bool missing;
        private double lastPress;
        private readonly List<double> speeds = new List<double>();

        private bool showResults;

        protected override TestPlayer CreateModPlayer(Ruleset ruleset) => showResults ? new ResultsPlayer() : base.CreateModPlayer(ruleset);

        private partial class ResultsPlayer : TestPlayer
        {
            public ScoreInfo? ScoreOnResults { get; private set; }

            protected override bool CheckModsAllowFailure() => false;

            protected override ResultsScreen CreateResults(ScoreInfo score)
            {
                ScoreOnResults = score;
                return base.CreateResults(score);
            }
        }

        /// <summary>
        /// A circle to leave alone until there have been this many rewinds.
        /// </summary>
        private (double circle, int untilRewinds) leftOut;

        /// <summary>
        /// Another one.
        /// </summary>
        private (double circle, int untilRewinds) alsoLeftOut;

        /// <summary>
        /// A circle to click so early that it's a miss until there have been this many rewinds.
        /// </summary>
        private (double circle, int untilRewinds) tooEarly;

        /// <summary>
        /// A circle clicked this many milliseconds after its time.
        /// </summary>
        private (int index, double by) late;

        /// <summary>
        /// A circle clicked in time but this far from it, until there have been this many rewinds.
        /// </summary>
        private (int index, Vector2 offset, int untilRewinds) offTarget = (-1, Vector2.Zero, 0);

        private readonly Dictionary<int, double> speedAfterRewinds = new Dictionary<int, double>();

        /// <summary>
        /// What the speed is on its way to, as it changes smoothly.
        /// </summary>
        private readonly Dictionary<int, double> wantedAfterRewinds = new Dictionary<int, double>();

        private ScheduledDelegate? watcher;
        private double lastLook;
        private double stoodSince;

        private ResultsPlayer resultsPlayer => (ResultsPlayer)Player;

        [SetUpSteps]
        public void SetUpClock() => AddStep("refuse big jumps, as release builds do", () =>
        {
            // Still pressing keys if an earlier test failed.
            player?.Cancel();
            FrameStabilityContainer.StrictClockJumpsInTests = true;
            hitting = false;
            missing = false;
            showResults = false;
            jumpsFrom = null;
            approach = IBeatmapDifficultyInfo.DEFAULT_DIFFICULTY;
            parts = Array.Empty<PracticePart>();
            beat = null;
            leftOut = alsoLeftOut = default;
            late = (-1, 0);
            tooEarly = default;
            offTarget = (-1, Vector2.Zero, 0);
            LocalConfig.SetValue(OsuSetting.AudioOffset, 0.0);
            speedAfterRewinds.Clear();
            wantedAfterRewinds.Clear();
            lastPress = double.NegativeInfinity;
            speeds.Clear();
        });

        [TearDownSteps]
        public void TearDownPlayer() => AddStep("stop playing", () =>
        {
            player?.Cancel();
            watcher?.Cancel();
            RunUpChoice.AlwaysInTests = 4;
        });

        [OneTimeTearDown]
        public void TearDownStrictClock() => FrameStabilityContainer.StrictClockJumpsInTests = false;

        private ModRewind mod => Player.GameplayState.Mods.OfType<ModRewind>().Single();

        /// <summary>
        /// Around a ring, so all are as far from the one before and none is harder than the others. Circles soon after each other in the same place would get moved apart.
        /// </summary>
        private Vector2 positionOf(int index)
        {
            if (index >= jumpsFrom)
                return new Vector2(40 + index % 2 * 430, 90 + index % 3 * 100);

            float angle = index % 8 * MathF.PI / 4;
            return new Vector2(256, 192) + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (jumpsFrom == null ? 130 : 50);
        }

        /// <summary>
        /// For a map with an easy part, where circles are close together, the index of the first one which is far from the last.
        /// </summary>
        private int? jumpsFrom;

        private float approach;

        private IReadOnlyList<PracticePart> parts = Array.Empty<PracticePart>();

        /// <summary>
        /// How long a beat of the map takes, if that matters.
        /// </summary>
        private double? beat;

        private void createPlay(Mod mod, params double[] circles)
        {
            CreateModTest(new ModTestData
            {
                Mod = mod,
                Autoplay = false,
                CreateBeatmap = () =>
                {
                    var beatmap = new Beatmap { PracticeParts = parts.ToList(), Difficulty = { ApproachRate = approach }, HitObjects = circles.Select((t, i) => (HitObject)new HitCircle { StartTime = t, Position = positionOf(i) }).ToList() };

                    if (beat != null)
                        beatmap.ControlPointInfo.Add(0, new TimingControlPoint { BeatLength = beat.Value });

                    return beatmap;
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            // Test steps only run every so often, too coarse to hit a circle on time, so check every frame instead.
            AddStep("play, leaving the spot alone at first", () => player = Scheduler.AddDelayed(() =>
            {
                // A failed step leaves this running into the next test, after its player has gone.
                if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                    return;

                double speed = Player.GameplayClockContainer.GetTrueGameplayRate();
                if (speeds.Count == 0 || speeds[^1] != speed)
                    speeds.Add(speed);

                double t = Player.GameplayClockContainer.CurrentTime;

                if (t < lastPress - 100)
                    lastPress = double.NegativeInfinity;

                if (!Player.GameplayClockContainer.IsRunning)
                    return;

                var rewind = Player.GameplayState.Mods.OfType<ModRewind>().FirstOrDefault();
                int rewinds = rewind?.Rewinds ?? 0;
                speedAfterRewinds[rewinds] = speed;
                wantedAfterRewinds[rewinds] = rewind?.Speed.Value ?? 1;

                for (int i = 0; i < circles.Length; i++)
                {
                    double circle = circles[i];

                    if (missing || (circle == stuck_at && !hitting) || (circle == leftOut.circle && rewinds < leftOut.untilRewinds) || (circle == alsoLeftOut.circle && rewinds < alsoLeftOut.untilRewinds))
                        continue;

                    double from = circle == tooEarly.circle && rewinds < tooEarly.untilRewinds ? circle - 250 : i == late.index ? circle + late.by : circle - 20;

                    // Late still hits, up to 150 ms. A busy computer can skip over a hundred at once.
                    if (t < from || t > circle + 140 || lastPress >= from)
                        continue;

                    // Those before where it went back to are still hit. Once the map is over everything is, also what's played again.
                    if (!Player.ScoreProcessor.HasCompleted.Value && Player.ScoreProcessor.HitEvents.Any(e => e.HitObject.StartTime == circle && e.Result.IsHit()))
                        continue;

                    lastPress = t;
                    Vector2 at = positionOf(i) + (i == offTarget.index && rewinds < offTarget.untilRewinds ? offTarget.offset : Vector2.Zero);
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(at));
                    InputManager.PressKey(Key.Z);
                    InputManager.ReleaseKey(Key.Z);
                }
            }, 0, true));
        }

        /// <summary>
        /// A circle clicked in time with the cursor still on its way there: the rewind shows where the click was, and the record says how it was missed
        /// (2026-12-21: "show me what I did wrong"; in the player's replays 39% of misses by aim were short of the circle, 26% past it, 35% to the side).
        /// </summary>
        [Test]
        public void TestAMissByAimShowsWhereTheClickWas()
        {
            Vector2 clicked = Vector2.Zero;
            List<JObject> lines = null!;
            double previous = double.PositiveInfinity;

            AddStep("click short of the sixth circle", () =>
            {
                Vector2 offset = Vector2.Normalize(positionOf(4) - positionOf(5)) * 55;
                offTarget = (5, offset, 1);
                clicked = positionOf(5) + offset;
                // Every other circle is hit, the one the other tests get stuck at too.
                hitting = true;
            });

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 16).Select(i => 1200d + i * 300).ToArray());

            AddUntilStep("the mark shows where the click was", () => missMarkShownAt() is Vector2 at && Vector2.Distance(at, clicked) < 3);
            AddUntilStep("missed by aim, short of it", () => (lines = readRecord()) != null && lines.Any(l => (string?)l["t"] == "rewind"));
            AddAssert("in the record", () => lines.First(l => (string?)l["t"] == "rewind"), () => Is.Not.Null);
            AddAssert("the cause", () => (string?)lines.First(l => (string?)l["t"] == "rewind")["cause"], () => Is.EqualTo("aim"));
            AddAssert("the kind", () => (string?)lines.First(l => (string?)l["t"] == "rewind")["aimKind"], () => Is.EqualTo("short"));
            AddAssert("about 55 units short", () => (double)lines.First(l => (string?)l["t"] == "rewind")["aimAlong"]!,
                () => Is.EqualTo(-55 / Player.DrawableRuleset.Objects.OfType<HitCircle>().First().Radius).Within(0.05));
            AddUntilStep("the way of the cursor from two circles before to the click", () =>
            {
                var overlay = Player.ChildrenOfType<CompositeDrawable>().First(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal));

                if (((Vector2[] way, (Vector2 dot, string text)[] signs, string says)?)overlay.GetType().GetProperty("LeadUpShown")!.GetValue(overlay) is not { } lead || lead.way.Length < 3)
                    return false;

                var way = lead.way.Select(p => Player.DrawableRuleset.Playfield.ScreenSpaceToGamefield(p)).ToArray();
                return Vector2.Distance(way[^1], clicked) < 5 && way.Any(p => Vector2.Distance(p, positionOf(4)) < 5) && way.Any(p => Vector2.Distance(p, positionOf(3)) < 5)
                       && lead.says == "stopped short" && lead.signs.Length == 2;
            });
            AddUntilStep("still there while the circles before it are played again", () =>
            {
                double t = Player.DrawableRuleset.FrameStableClock.CurrentTime;
                bool forwards = t > previous;
                previous = t;
                return forwards && t > 2000 && t < 2650 && missMarkShownAt() != null;
            });
            AddUntilStep("gone once it's hit", () => missMarkShownAt(), () => Is.Null);
            AddUntilStep("hit the next time", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("no more rewinds", () => mod.Rewinds, () => Is.EqualTo(1));
        }

        /// <summary>
        /// "Late" before a miss is about a circle that's gone by then, so that one is shown with it, and the word is outside it (2026-12-23: "late from what?",
        /// "shouldn't it show the circle it came from?").
        /// </summary>
        [Test]
        public void TestALateCircleBeforeAMissIsShown()
        {
            AddStep("the fifth circle late, then short of the sixth", () =>
            {
                late = (4, 70);
                offTarget = (5, Vector2.Normalize(positionOf(4) - positionOf(5)) * 55, 1);
                hitting = true;
            });

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 16).Select(i => 1200d + i * 300).ToArray());

            AddUntilStep("the circle that was hit late", () =>
            {
                var overlay = Player.ChildrenOfType<CompositeDrawable>().FirstOrDefault(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal));

                if (overlay?.GetType().GetProperty("LeadUpCirclesShown")!.GetValue(overlay) is not (Vector2 at, float radius, string text, Vector2 textAt)[] circles)
                    return false;

                var playfield = Player.DrawableRuleset.Playfield;
                float size = (float)Player.DrawableRuleset.Objects.OfType<HitCircle>().First().Radius;

                return circles.All(c => c.text is "late" or "early") && circles.Any(c =>
                    c.text == "late" && Vector2.Distance(playfield.ScreenSpaceToGamefield(c.at), positionOf(4)) < 3
                                     && Math.Abs(Vector2.Distance(playfield.ScreenSpaceToGamefield(c.at + new Vector2(c.radius, 0)), playfield.ScreenSpaceToGamefield(c.at)) - size) < 1
                                     && Vector2.Distance(c.textAt, c.at) > c.radius);
            });
        }

        /// <summary>
        /// Writes what was recorded of earlier plays in which the note after a late one was missed 1 time in 3, and 1 time in 30 otherwise (<see cref="LateLead"/>).
        /// </summary>
        private void writeMissesAfterLateNotes()
        {
            using (var stream = LocalStorage.GetStream(PracticeLog.NOTES_FILENAME, FileAccess.Write, FileMode.Create))
            using (var writer = new StreamWriter(stream))
            {
                for (int play = 0; play < 10; play++)
                {
                    var tries = Enumerable.Range(0, 200).Select(i => i % 30 == 16 || (i % 30 is 1 or 11 or 21 && play % 3 == 0)
                        ? new object?[] { 1000 + i * 200, null, 1, 1 }
                        : new object?[] { 1000 + i * 200, i % 10 == 0 ? 60 : -20, 0, 1 });

                    writer.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(new { t = "notes", id = $"p{play}", ruleset = "osu", tries }));
                }
            }
        }

        /// <summary>
        /// A circle clicked late, and the next one missed for it: while that spot is repeated, the late one has to be in time too, and the rewind says why (2026-12-25, <see cref="LateLead"/>).
        /// At the other half of the places it's only recorded.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestALateCircleThatAMissComesFromHasToBeInTime(bool strict)
        {
            const double before = 2000;

            // On a busy computer the test's player can skip over a circle, and really misses it.
            var reallyMissed = new HashSet<double>();

            AddStep("one circle late and the next one missed", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                writeMissesAfterLateNotes();
                late = (4, 75);
                leftOut = (2200, 2);
                hitting = true;
                PracticeHalves.InTests = strict;
            });

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 }, MeasureSlowSpeed = { Value = false }, SpeedUpEasyParts = { Value = false } },
                Enumerable.Range(0, 16).Select(i => 1200d + i * 200).ToArray());

            AddStep("look what's missed", () => Player.DrawableRuleset.NewResult += r =>
            {
                if (!r.IsHit)
                    reallyMissed.Add(r.HitObject.StartTime);
            });

            AddUntilStep("missed twice", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(2));
            AddAssert("known where it comes from", () => lines("chain").Select(l => ((double)l["late"]!, (double)l["missed"]!, (bool)l["strict"]!)).First(), () => Is.EqualTo((before, 2200d, strict)));

            if (strict)
            {
                AddUntilStep("goes back for the late one", () => lines("rewind").Any(l => Math.Abs((double)l["missed"]! - before) < 1 && (string?)l["says"] == "too late for the next one"));
                AddStep("in time from now on", () => late = (-1, 0));
            }

            AddUntilStep("played to the end", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("for nothing else", () => lines("rewind").All(l => (string?)l["says"] == "too late for the next one"
                ? strict && Math.Abs((double)l["missed"]! - before) < 1
                : (double)l["missed"]! == 2200 || reallyMissed.Any(m => Math.Abs(m - (double)l["missed"]!) < 1)));
            AddAssert("no longer than its spot", () => lines("clean").Any());
            AddStep("as always again", () =>
            {
                PracticeHalves.InTests = null;
                LocalStorage.Delete(PracticeLog.NOTES_FILENAME);
            });

            IEnumerable<JObject> lines(string type) => (readRecord() ?? new List<JObject>()).Where(l => (string?)l["t"] == type);
        }

        private Vector2? missMarkShownAt()
        {
            var overlay = Player.ChildrenOfType<CompositeDrawable>().FirstOrDefault(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal));
            var shown = ((Vector2 dot, Vector2 ring, float radius)?)overlay?.GetType().GetProperty("MissMarkShown")!.GetValue(overlay);
            return shown is { } s ? Player.DrawableRuleset.Playfield.ScreenSpaceToGamefield(s.dot) : null;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TestStuckSpotSlowsDownThenSpeedsUpUntilLearnt(bool lastInTheMap)
        {
            int rewinds = 0;

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 }, MeasureSlowSpeed = { Value = false }, SpeedUpEasyParts = { Value = false } }, lastInTheMap ? new[] { 1500, stuck_at } : new[] { 1500, stuck_at, 6000 });

            AddUntilStep("slowed down", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.EqualTo(0.75));
            AddAssert("by two rewinds or more", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(2));
            AddAssert("the music keeps its pitch", () => Player.GameplayClockContainer.AdjustmentsFromMods.AggregateFrequency.Value, () => Is.EqualTo(1));

            AddStep("start hitting it", () =>
            {
                hitting = true;
                rewinds = mod.Rewinds;
            });

            AddUntilStep("faster", () => speeds, () => Does.Contain(0.85));
            AddUntilStep("faster still", () => speeds, () => Does.Contain(0.95));
            AddUntilStep("full speed again", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.EqualTo(1));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value && (lastInTheMap || Player.DrawableRuleset.FrameStableClock.CurrentTime > 5900)
                                                                                               && Player.GameplayClockContainer.CurrentTime > stuck_at + 260);
            AddAssert("at full speed", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.EqualTo(1));
            AddAssert("everything was hit", () => Player.ScoreProcessor.Accuracy.Value, () => Is.GreaterThan(0));
            AddAssert("no miss is left", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);
            AddAssert("clean passes weren't counted as rewinds", () => mod.Rewinds, () => Is.LessThanOrEqualTo(rewinds + 2));
        }

        [Test]
        public void TestMeasuredSpeedSlowsDownThenReachesFullSpeed()
        {
            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 3 }, SpeedUpEasyParts = { Value = false } }, 1500, 2600, stuck_at, 6000);

            AddUntilStep("slowed down", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.InRange(0.5, 0.96));
            AddStep("start hitting it", () => hitting = true);
            AddUntilStep("full speed again", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.EqualTo(1));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value && Player.DrawableRuleset.FrameStableClock.CurrentTime > 5900);
            AddAssert("no miss is left", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);
        }

        /// <summary>
        /// Missing the first note after a rewind goes back again, but it isn't the speed's fault.
        /// </summary>
        [Test]
        public void TestFirstNoteAfterARewindDoesntSlowDown()
        {
            int rewinds = 0;

            AddStep("go back to the third note", () => RunUpChoice.AlwaysInTests = 3);

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 5 }, SpeedUpEasyParts = { Value = false } }, 1000, 1400, 1800, 2200, 2600, stuck_at, 6000);

            AddUntilStep("rewound", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(3));
            AddUntilStep("slowed down", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.LessThan(0.96));

            AddStep("miss the first one three times", () =>
            {
                rewinds = mod.Rewinds;
                leftOut = (1800, rewinds + 4);
                hitting = true;
            });

            AddUntilStep("rewound twice", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(rewinds + 2));
            AddUntilStep("rewound for all of them", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(rewinds + 4));
            AddUntilStep("went on", () => speedAfterRewinds.ContainsKey(rewinds + 4));
            // The first of the four can still have been the spot itself.
            AddAssert("at the same speed", () => Enumerable.Range(rewinds + 1, 4).Select(r => speedAfterRewinds[r]).Distinct().Count(), () => Is.EqualTo(1));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value && Player.DrawableRuleset.FrameStableClock.CurrentTime > 5900);
        }

        /// <summary>
        /// Missing only the first note after a rewind goes back to the same place. It went further back each time, into parts that were done long before (2026-12-25: "i did so many mistakes that it puled
        /// me to a early section").
        /// </summary>
        [Test]
        public void TestFirstNoteAfterARewindGoesBackToTheSamePlace()
        {
            AddStep("miss one", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                RunUpChoice.AlwaysInTests = 2;
                leftOut = (3000, 1);
                hitting = true;
            });

            createPlay(new OsuModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } }, Enumerable.Range(0, 12).Select(i => 1000 + i * 400d).ToArray());

            AddUntilStep("rewound", () => mod.Rewinds, () => Is.EqualTo(1));
            AddStep("miss the first one after it twice", () => leftOut = (firstAfter(rewinds()[0]), 3));
            AddUntilStep("played to the end", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("went back for both", () => rewinds().Length, () => Is.EqualTo(3));
            AddAssert("to the same place", () => rewinds().Select(l => (double)l["to"]!).Distinct().Count(), () => Is.EqualTo(1));
            AddAssert("which isn't at the start of the map", () => firstAfter(rewinds()[0]), () => Is.GreaterThan(1500));

            JObject[] rewinds() => readRecord().Where(l => (string?)l["t"] == "rewind").ToArray();
            double firstAfter(JObject rewind) => Enumerable.Range(0, 12).Select(i => 1000 + i * 400d).First(t => t >= (double)rewind["to"]!);
        }

        /// <summary>
        /// The audio offset is a share of the speed, so a faster pass starts with the clock jumping back a little. What was finished before the landing came back then, and was missed straight away,
        /// or stayed on the screen until it was hit by itself.
        /// </summary>
        [TestCase(-150)]
        [TestCase(-36)]
        [TestCase(0)]
        [TestCase(150)]
        public void TestNothingComesBackWhenTheSpeedChanges(double audioOffset)
        {
            bool cameBack = false;
            var shown = new HashSet<string>();

            AddStep("set the audio offset", () =>
            {
                LocalConfig.SetValue(OsuSetting.AudioOffset, audioOffset);
                RunUpChoice.AlwaysInTests = 3;
            });

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 3 }, SpeedUpEasyParts = { Value = false } }, 1000, 1400, 1800, 2200, 2600, stuck_at, 6000);

            AddUntilStep("slowed down", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.LessThan(0.96));

            AddStep("start hitting it", () =>
            {
                hitting = true;
                // It goes back to just before the third one, so these two stay hit.
                leftOut = (1400, int.MaxValue);
                Player.DrawableRuleset.NewResult += r => cameBack |= r.HitObject.StartTime < 1500;

                watcher = Scheduler.AddDelayed(() =>
                {
                    foreach (var circle in Player.ChildrenOfType<DrawableHitCircle>().Where(d => d.HitObject?.StartTime < 1500 && d.IsAlive && d.Alpha > 0))
                        shown.Add($"{circle.HitObject.StartTime:N0} at {Player.DrawableRuleset.FrameStableClock.CurrentTime:N0}");
                }, 0, true);
            });

            AddUntilStep("full speed again", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.EqualTo(1));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value && Player.DrawableRuleset.FrameStableClock.CurrentTime > 5900);
            AddStep("stop looking", () => watcher?.Cancel());
            AddAssert("nothing came back", () => cameBack, () => Is.False);
            AddAssert("nor showed", () => shown, () => Is.Empty);
        }

        /// <summary>
        /// In a stream, the notes before the landing were hit so recently that they're still fading when it goes back, with the marks of how they were hit.
        /// </summary>
        [TestCase(-36, 0.75)]
        [TestCase(-36, 0.3)]
        [TestCase(0, 0.75)]
        [TestCase(100, 0.75)]
        public void TestNothingFromBeforeTheLandingShows(double audioOffset, double slowSpeed)
        {
            const double missed = 2500;

            var shown = new HashSet<string>();
            double landing = 0;
            int looked = 0;

            AddStep("set the audio offset", () =>
            {
                LocalConfig.SetValue(OsuSetting.AudioOffset, audioOffset);
                leftOut = (missed, 4);
            });

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 }, MeasureSlowSpeed = { Value = false }, SlowSpeed = { Value = slowSpeed }, SpeedUpEasyParts = { Value = false } }, Enumerable.Range(0, 20).Select(i => 1000 + i * 150d).ToArray());

            AddStep("look at what's on the screen", () => watcher = Scheduler.AddDelayed(() =>
            {
                if (mod.Rewinds == 0 || Player.GameplayClockContainer == null)
                    return;

                double now = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                // Everything from the landing on is undone by the time it stands still.
                if (!Player.GameplayClockContainer.IsRunning)
                {
                    if (now != lastLook)
                    {
                        lastLook = now;
                        stoodSince = Time.Current;
                    }

                    landing = Time.Current - stoodSince < 100 ? 0 : Player.DrawableRuleset.Objects.Where(o => Player.ScoreProcessor.HitEvents.All(e => e.HitObject != o)).Min(o => o.StartTime);
                }

                if (landing == 0 || now > landing - 20)
                    return;

                looked++;

                foreach (var circle in Player.ChildrenOfType<DrawableHitCircle>().Where(d => d.HitObject?.StartTime < landing && d.IsAlive && d.Alpha > 0))
                    shown.Add($"circle {circle.HitObject.StartTime:N0} at {now:N0}");

                foreach (var mark in Player.ChildrenOfType<DrawableOsuJudgement>().Where(d => d.JudgedHitObject?.StartTime < landing && d.IsAlive && d.Alpha > 0))
                    shown.Add($"mark {mark.JudgedHitObject!.StartTime:N0} at {now:N0}");
            }, 0, true));

            AddUntilStep("rewound", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(4));
            AddUntilStep("faster again", () => mod.Speed.Value, () => Is.GreaterThan(0.55));
            AddUntilStep("faster still", () => mod.Speed.Value, () => Is.GreaterThan(0.75));
            AddUntilStep("at full speed", () => mod.Speed.Value, () => Is.EqualTo(1));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop looking", () => watcher?.Cancel());
            AddAssert("looked", () => looked, () => Is.GreaterThan(10));
            AddAssert("nothing showed", () => shown, () => Is.Empty);
            AddAssert("everything was played", () => Player.ScoreProcessor.HitEvents.Count, () => Is.EqualTo(20));
        }

        [Test]
        public void TestOtherRewindModsNeverSlowDown()
        {
            createPlay(new OsuModRewindOnMiss { RewindsBeforeSlowing = { Value = 2 } }, 1500, stuck_at, 6000);

            AddUntilStep("rewound five times", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(5));
            AddAssert("always at full speed", () => speeds, () => Is.EqualTo(new[] { 1d }));
        }

        /// <summary>
        /// The map speeds up as it's hit, a miss slows it down without making that a stuck spot, and it's recorded with what was played how fast.
        /// </summary>
        [Test]
        public void TestEasyMapSpeedsUpAndAMissSlowsItDown()
        {
            double[] circles = Enumerable.Range(0, 60).Select(i => 1000d + i * 400).ToArray();

            AddStep("never played before", () => LocalStorage.Delete(PracticeLog.FILENAME));
            AddStep("hit everything", () => hitting = true);

            createPlay(new OsuModRewindOverloadOnMiss(), circles);

            AddUntilStep("faster", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.GreaterThan(1.1));
            AddAssert("without a rewind", () => mod.Rewinds, () => Is.Zero);
            AddAssert("never much at once", () => speeds.Zip(speeds.Skip(1), (a, b) => b / a).Max(), () => Is.LessThan(1.03));
            AddAssert("the music keeps its pitch", () => Player.GameplayClockContainer.AdjustmentsFromMods.AggregateFrequency.Value, () => Is.EqualTo(1));

            AddStep("miss one", () => leftOut = (circles.First(c => c > Player.GameplayClockContainer.CurrentTime + 200), 1));
            AddUntilStep("rewound", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(1));
            AddUntilStep("slower", () => wantedAfterRewinds.GetValueOrDefault(1, double.PositiveInfinity), () => Is.LessThan(wantedAfterRewinds[0]));

            // A step may only take ten seconds.
            AddUntilStep("halfway", () => Player.GameplayClockContainer.CurrentTime > 14000);
            AddUntilStep("most of the way", () => Player.GameplayClockContainer.CurrentTime > 20000);
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("no miss is left", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);

            List<JObject> lines = null!;
            AddUntilStep("recorded to the end", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "end") == true);
            AddAssert("says it sped up", () => (bool)lines[0]["speedsUp"]!);
            AddAssert("says how far apart the notes are", () => (double)lines[0]["interval"]!, () => Is.EqualTo(400));
            AddAssert("has the speeds", () => lines.Where(l => (string?)l["t"] == "speed").Max(l => (double)l["speed"]!), () => Is.GreaterThan(1.1));
            AddAssert("has each ten seconds", () => lines.Last()["parts"]!.Select(b => (double)b["at"]!), () => Is.EqualTo(new[] { 1000d, 11000, 21000 }));
            AddAssert("every circle was tried once", () => lines.Last()["parts"]!.Sum(b => (int)b["tried"]!), () => Is.EqualTo(60));
            AddAssert("with the first misses", () => lines.Last()["parts"]!.Sum(b => (int)b["missed"]!), () => Is.EqualTo((int)lines.Last()["firstMisses"]!));
            AddAssert("says how fast the player is", () => (double)lines.Last()["mapSpeed"]!, () => Is.GreaterThan(1));
            AddAssert("says what they kept up", () => (double)lines.Last()["topSpeed"]!, () => Is.InRange(0.95, lines.Where(l => (string?)l["t"] == "speed").Max(l => (double)l["speed"]!) + 0.01));
            AddAssert("and how long the pause was", () => (double)lines.Last()["hold"]!, () => Is.InRange(750, 1500));
        }

        /// <summary>
        /// A map that wasn't played before starts at about what the player could do on others.
        /// </summary>
        [Test]
        public void TestNewMapStartsByTheOtherMaps()
        {
            List<JObject> lines = null!;

            AddStep("played another map at 60%", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write("{\"t\":\"play\",\"v\":9,\"id\":\"other\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{\"acronym\":\"RO\"}],\"map\":\"another\",\"start\":1200,\"end\":8100,\"speedsUp\":true}\n"
                                 + "{\"t\":\"demands\",\"id\":\"other\",\"effort\":2,\"rate\":1,\"of\":[1]}\n"
                                 + "{\"t\":\"end\",\"id\":\"other\",\"reached\":8100,\"finished\":true,\"mapSpeed\":0.6,\"usualSpeed\":0.6,\"topSpeed\":0.7}\n");
                }

                hitting = true;
            });

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 24).Select(i => 1000d + i * 300).ToArray());

            AddUntilStep("recording", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "speed") == true);
            AddAssert("started slower", () => (double)lines.First(l => (string?)l["t"] == "speed")["speed"]!, () => Is.InRange(0.6, 0.95));
            AddAssert("says how hard the map is", () => lines.Single(l => (string?)l["t"] == "demands")["effort"]!.Type, () => Is.EqualTo(JTokenType.Float));
            AddUntilStep("not held back by the other map's top speed", () => speeds.Max(), () => Is.GreaterThan(0.72));
        }

        /// <summary>
        /// What was reported: an easy start took the map to 120%, and the hard part after it was played at that speed.
        /// </summary>
        [Test]
        public void TestSlowsDownBeforeAHardPart()
        {
            const int easy = 45;
            double[] circles = Enumerable.Range(0, easy + 25).Select(i => 1000d + i * 350).ToArray();
            List<JObject> lines = null!;

            double speedAt(double time) => (double)lines.Last(l => (string?)l["t"] == "speed" && (double)l["at"]! <= time)["speed"]!;

            AddStep("never played before", () => LocalStorage.Delete(PracticeLog.FILENAME));
            AddStep("hit everything", () =>
            {
                hitting = true;
                jumpsFrom = easy;
            });

            createPlay(new OsuModRewindOverloadOnMiss(), circles);

            // A step may only take ten seconds.
            AddUntilStep("halfway", () => Player.GameplayClockContainer.CurrentTime > 10000);
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddUntilStep("recorded to the end", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "end") == true);

            AddAssert("without a rewind", () => mod.Rewinds, () => Is.Zero);
            AddAssert("knows which part is hard", () =>
            {
                double[] demands = lines.Single(l => (string?)l["t"] == "demands")["of"]!.Select(d => (double)d!).ToArray();
                return demands.Length == circles.Length && demands.Take(easy).Max() < 1 && demands.Skip(easy + 3).Min() > 1.1;
            });
            AddAssert("the easy part got faster", () => speedAt(circles[easy - 15]), () => Is.GreaterThan(speedAt(circles[0]) + 0.1));
            AddAssert("slower before the hard one starts", () => speedAt(circles[easy]), () => Is.LessThan(speedAt(circles[easy - 15]) - 0.1));
            AddAssert("never much at once", () => speeds.Zip(speeds.Skip(1), (a, b) => Math.Max(b / a, a / b)).Max(), () => Is.LessThan(1.045));
        }

        /// <summary>
        /// What the mod itself shows, as the song progress is in percents too.
        /// </summary>
        private string speedOnScreen => string.Join(", ", Player.ChildrenOfType<CompositeDrawable>().Where(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal))
                                                                .SelectMany(d => d.ChildrenOfType<SpriteText>()).Where(t => t.IsPresent).Select(t => t.Text.ToString()));

        /// <summary>
        /// Plays of somebody who could go a little faster than the fastest they kept up.
        /// </summary>
        private void writeEarlierPlays(double keptUp)
        {
            LocalStorage.Delete(PracticeLog.FILENAME);

            string number(double value) => value.ToString(CultureInfo.InvariantCulture);

            using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
            using (var writer = new StreamWriter(stream))
            {
                for (int i = 0; i < 40; i++)
                {
                    writer.Write($"{{\"t\":\"play\",\"v\":4,\"id\":\"e{i}\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{{\"acronym\":\"NF\"}},{{\"acronym\":\"RO\"}}],\"map\":\"\",\"start\":0,\"end\":100000,\"speedsUp\":true,\"between\":10}}\n"
                                 + $"{{\"t\":\"speed\",\"id\":\"e{i}\",\"at\":0,\"speed\":{number(keptUp * 1.5)}}}\n"
                                 + $"{{\"t\":\"end\",\"id\":\"e{i}\",\"reached\":100000,\"finished\":true,\"mapSpeed\":1.9,\"topSpeed\":{number(keptUp)}}}\n");
                }
            }
        }

        /// <summary>
        /// For someone who keeps up 130%, a spot they're stuck at goes slower than that and back up to it, and then the map goes on at it.
        /// </summary>
        [Test]
        public void TestStuckSpotGoesBackUpToThePlayersOwnSpeed()
        {
            List<JObject> lines = null!;

            AddStep("kept up 130% last time", () => writeEarlierPlays(1.3));

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 3 } }, 1500, stuck_at, 4500, 6000);

            AddUntilStep("rewound three times", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(3));
            AddRepeatStep("no speed on the screen", () => Assert.That(speedOnScreen, Does.Not.Contain("%")), 20);
            AddUntilStep("slower than that", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.InRange(0.5, 1.18));
            AddStep("start hitting it", () => hitting = true);
            AddUntilStep("about 130% again", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.InRange(1.22, 1.43));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value && Player.DrawableRuleset.FrameStableClock.CurrentTime > 5900);
            AddAssert("no miss is left", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);
            AddUntilStep("recorded to the end", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "end") == true);
            AddAssert("with the speed it went up to", () => (double)lines.Single(l => (string?)l["t"] == "section")["full"]!, () => Is.InRange(1.22, 1.43));
            AddAssert("learnt at that speed", () => (double)lines.Last(l => (string?)l["t"] == "clean")["speed"]!, () => Is.EqualTo((double)lines.Single(l => (string?)l["t"] == "section")["full"]!));
        }

        /// <summary>
        /// A circle that was missed in every earlier play: the map is slower by the time it gets there, and it's repeated after two rewinds instead of five.
        /// </summary>
        [Test]
        public void TestRemembersWhereItWasHard()
        {
            double[] circles = Enumerable.Range(0, 24).Select(i => 1200d + i * 300).ToArray();
            List<JObject> lines = null!;

            AddStep("missed the same circle five times", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                using (var writer = new StreamWriter(stream))
                {
                    for (int i = 0; i < 5; i++)
                    {
                        writer.Write($"{{\"t\":\"play\",\"v\":6,\"id\":\"e{i}\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{{\"acronym\":\"RO\"}}],\"map\":\"\",\"start\":1200,\"end\":8100,\"between\":10}}\n"
                                     + $"{{\"t\":\"rewind\",\"id\":\"e{i}\",\"missed\":{stuck_at},\"speed\":1,\"first\":true}}\n"
                                     + $"{{\"t\":\"end\",\"id\":\"e{i}\",\"reached\":8100,\"finished\":true,\"mapSpeed\":1,\"usualSpeed\":1,\"topSpeed\":1}}\n");
                    }
                }
            });

            createPlay(new OsuModRewindOverloadOnMiss(), circles);

            AddUntilStep("rewound twice", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(2));
            AddStep("start hitting it", () => hitting = true);

            // A step may only take ten seconds.
            AddUntilStep("learnt it", () => readRecord()?.Any(l => (string?)l["t"] == "clean" && l["next"]!.Type == JTokenType.Null) == true);
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value && Player.DrawableRuleset.FrameStableClock.CurrentTime > 8000);
            AddUntilStep("recorded to the end", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "end") == true);
            AddAssert("knew the place", () => lines.Single(l => (string?)l["t"] == "hard")["places"]!.Any(p => (double)p[0]! <= stuck_at && (double)p[1]! >= stuck_at));
            AddAssert("slower there at the first try", () => (double)lines.First(l => (string?)l["t"] == "rewind")["speed"]!
                                                             / lines.TakeWhile(l => (string?)l["t"] != "rewind").Where(l => (string?)l["t"] == "speed").Max(l => (double)l["speed"]!), () => Is.InRange(0.8, 0.97));
            AddAssert("repeated after two rewinds", () => lines.TakeWhile(l => (string?)l["t"] != "section").Count(l => (string?)l["t"] == "rewind" && (double)l["missed"]! == stuck_at), () => Is.EqualTo(2));
            // The test scene adds No Fail, which halves the score.
            const double no_fail = 0.5;
            AddAssert("score is worth the speed", () => Player.ScoreProcessor.TotalScore.Value,
                () => Is.EqualTo(Player.ScoreProcessor.TotalScoreWithoutMods.Value * mod.TopSpeed!.Value * no_fail).Within(1));
            AddAssert("which is about what it played at", () => mod.TopSpeed, () => Is.InRange(0.85, 1.11));

            Task<ScoreInfo> saving = null!;
            AddStep("save the score", () => saving = Player.ChildrenOfType<FailOverlay>().Single().SaveReplay!());
            AddUntilStep("saved", () => saving.IsCompletedSuccessfully);
            AddAssert("with the speed", () => ModRewind.TopSpeedIn(saving.GetResultSafely()), () => Is.EqualTo(mod.TopSpeed));
            AddAssert("and the rewinds", () => ModRewind.RewindsIn(saving.GetResultSafely()), () => Is.EqualTo(mod.Rewinds));
            AddAssert("and that score", () => saving.GetResultSafely().TotalScore, () => Is.EqualTo(Player.ScoreProcessor.TotalScore.Value));
            AddAssert("faster again after it", () => (double)lines.Last(l => (string?)l["t"] == "speed")["speed"]!, () => Is.GreaterThan((double)lines.First(l => (string?)l["t"] == "rewind")["speed"]!));
        }

        /// <summary>
        /// Plays up to where the map is over and goes back to the spot that was left early.
        /// </summary>
        private void leaveASpotAndFinish()
        {
            AddStep("practised there before, and came back to it", () =>
            {
                showResults = true;
                LocalStorage.Delete(PracticeLog.FILENAME);

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write("{\"t\":\"play\",\"v\":9,\"id\":\"earlier\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{\"acronym\":\"RO\"}],\"map\":\"\",\"start\":1200,\"end\":8100}\n"
                                 + "{\"t\":\"section\",\"id\":\"earlier\",\"start\":2500,\"end\":3500,\"later\":true}\n"
                                 + "{\"t\":\"end\",\"id\":\"earlier\",\"reached\":8100,\"finished\":true,\"mapSpeed\":1,\"usualSpeed\":1,\"topSpeed\":1}\n");
                }
            });

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 } }, Enumerable.Range(0, 24).Select(i => 1200d + i * 300).ToArray());

            // A step may only take ten seconds.
            foreach (int times in new[] { 1, 3, 5, 7, 8 })
                AddUntilStep($"missed it {times} times while it repeats", () => readRecord()?.Count(l => (string?)l["t"] == "rewind" && (bool)l["repeating"]!) >= times);

            AddStep("start hitting it", () => hitting = true);
            AddUntilStep("left it", () => readRecord()?.Any(l => (string?)l["t"] == "left") == true);
            AddAssert("after one clean pass", () => readRecord()?.Count(l => (string?)l["t"] == "clean"), () => Is.EqualTo(1));
            AddUntilStep("the map was finished", () => mod.ComesBack.Value, () => Is.EqualTo(ModRewind.ComingBack.Now));
            AddAssert("with all of it hit", () => Player.ScoreProcessor.HasCompleted.Value && Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss) == 0);
        }

        /// <summary>
        /// After the map it goes back to the spot that was left, all the way at once. Then the results come, with the score as it was at the end of the map.
        /// </summary>
        [Test]
        public void TestComesBackToASpotAfterTheMap()
        {
            long score = 0;
            int rewinds = 0;
            List<JObject> lines = null!;

            leaveASpotAndFinish();

            AddStep("remember the score, and miss it again", () =>
            {
                score = Player.ScoreProcessor.TotalScore.Value;
                rewinds = mod.Rewinds;
                hitting = false;
            });
            AddUntilStep("it says why", () => speedOnScreen, () => Does.Contain("Back to a hard spot, 1 of 1"));
            AddAssert("went back", () => Player.DrawableRuleset.FrameStableClock.CurrentTime, () => Is.LessThan(stuck_at));
            AddAssert("still playing", () => ((IBindable<LocalUserPlayingState>)Player.PlayingState).Value, () => Is.EqualTo(LocalUserPlayingState.Playing));
            AddUntilStep("missed", () => readRecord()?.Any(l => (string?)l["t"] == "backRewind") == true);
            AddAssert("the map stays finished", () => Player.ScoreProcessor.HasCompleted.Value && Player.GameplayState.HasPassed);
            AddAssert("no results yet", () => resultsPlayer.ScoreOnResults, () => Is.Null);
            AddStep("hit it", () => hitting = true);
            AddUntilStep("enough of it", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "backDone") == true);
            AddUntilStep("the results", () => resultsPlayer.ScoreOnResults, () => Is.Not.Null);
            AddUntilStep("the song stops", () => Player.GameplayClockContainer.IsRunning, () => Is.False);
            AddAssert("without waiting for the rest of the map", () => Player.DrawableRuleset.FrameStableClock.CurrentTime, () => Is.LessThan(7000));
            AddUntilStep("with the music at the map's speed", () => Player.GameplayClockContainer.AdjustmentsFromMods.AggregateTempo.Value,
                () => Is.EqualTo((double)lines.Last(l => (string?)l["t"] == "speed")["speed"]!).Within(0.05));

            AddAssert("with the same score", () => resultsPlayer.ScoreOnResults!.TotalScore, () => Is.EqualTo(score));
            AddAssert("without a miss", () => resultsPlayer.ScoreOnResults!.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);
            AddAssert("and the same rewinds", () => (mod.Rewinds, ModRewind.RewindsIn(resultsPlayer.ScoreOnResults!)), () => Is.EqualTo((rewinds, (int?)rewinds)));
            AddAssert("the play ended before it in the record", () => lines.Select(l => (string?)l["t"]).SkipWhile(t => t != "end").Skip(1).Distinct(),
                () => Is.EquivalentTo(new[] { "back", "backRewind", "backClean", "backDone" }));
        }

        /// <summary>
        /// In a Practice map it says again what's different in that part, as at its start (2026-12-30: "it says as well for practice the accuracy , SS ,hiden").
        /// </summary>
        [TestCase(0.11, true, "Accuracy 11% Hidden")]
        [TestCase(0.11, false, "Accuracy 11%")]
        [TestCase(null, true, "Hidden")]
        [TestCase(null, false, null)]
        public void TestSaysWhatThePartAsksForWhenItComesBack(double? accuracy, bool hidden, string? says)
        {
            AddStep("a practice map", () => parts = new[] { new PracticePart(string.Empty, 1200, 8100, 1200, new BeatmapDifficulty(), Accuracy: accuracy, Hidden: hidden) });

            leaveASpotAndFinish();

            AddUntilStep("it says where it goes", () => shown().Select(t => t.Text.ToString()), () => Is.EqualTo(new[] { "Back to a hard spot, 1 of 1", says }.OfType<string>()));
            AddAssert("one below the other", () => shown().Zip(shown().Skip(1), (over, under) => under.ScreenSpaceDrawQuad.TopLeft.Y - over.ScreenSpaceDrawQuad.BottomLeft.Y), () => Has.All.GreaterThan(0));
            AddAssert("before anything has to be played", () => Player.GameplayClockContainer.IsRunning, () => Is.False);

            AddStep("hit it", () => hitting = true);
            AddUntilStep("playing there", () => Player.GameplayClockContainer.IsRunning && Player.DrawableRuleset.FrameStableClock.CurrentTime < stuck_at);
            AddUntilStep("nothing is said any more", () => shown(), () => Is.Empty);
            AddUntilStep("enough of it", () => readRecord()?.Any(l => (string?)l["t"] == "backDone") == true);
            AddUntilStep("the results", () => resultsPlayer.ScoreOnResults, () => Is.Not.Null);

            // Fully there, not still coming up.
            SpriteText[] shown() => Player.ChildrenOfType<CompositeDrawable>().Where(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal))
                                          .SelectMany(d => d.ChildrenOfType<SpriteText>()).Where(t => t.Alpha > 0.7f && t.Text.ToString().Length > 0).ToArray();
        }

        /// <summary>
        /// While it goes back to spots after the map, the score stays as it was, but health still counts the hits: it drains as the song plays, and the screen went red
        /// while they were hit (2026-12-20: "on endless apeared with red").
        /// </summary>
        [Test]
        public void TestHealthStillCountsHitsAfterTheMap()
        {
            double atTheEnd = 0;

            leaveASpotAndFinish();

            AddStep("hit everything from here", () =>
            {
                atTheEnd = Player.HealthProcessor.Health.Value;
                hitting = true;
            });
            AddUntilStep("practised there", () => readRecord()?.Any(l => (string?)l["t"] == "backDone") == true);
            // Measured: 0.88 -> 0.87 with the hits counted, 0.88 -> 0.74 without them.
            AddAssert("health didn't run down while it was hit", () => Player.HealthProcessor.Health.Value, () => Is.GreaterThan(atTheEnd - 0.05));
        }

        /// <summary>
        /// A spot that was come back to in the last play and still not learnt: practice goes on at the first miss.
        /// </summary>
        [Test]
        public void TestGoesOnWithWhatIsntLearnt()
        {
            List<JObject> lines = null!;

            AddStep("left a spot last time", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write("{\"t\":\"play\",\"v\":9,\"id\":\"earlier\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{\"acronym\":\"RO\"}],\"map\":\"\",\"start\":1200,\"end\":8100}\n"
                                 + "{\"t\":\"section\",\"id\":\"earlier\",\"start\":2500,\"end\":3500,\"later\":true}\n"
                                 + "{\"t\":\"left\",\"id\":\"earlier\",\"start\":2500,\"end\":3500}\n"
                                 + "{\"t\":\"end\",\"id\":\"earlier\",\"hold\":1000,\"reached\":8100,\"finished\":true,\"mapSpeed\":1,\"usualSpeed\":1,\"topSpeed\":1}\n"
                                 + "{\"t\":\"backDone\",\"id\":\"earlier\",\"start\":2500,\"end\":3500,\"learnt\":false}\n");
                }
            });

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 24).Select(i => 1200d + i * 300).ToArray());

            AddUntilStep("playing", () => (lines = readRecord()) != null && (string?)lines[0]["id"] != "earlier");
            AddUntilStep("repeats it", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "section") == true);
            AddAssert("with the pause the last play ended with", () => (double)lines.First(l => (string?)l["t"] == "rewind")["hold"]!, () => Is.EqualTo(1000));
            AddAssert("after one rewind", () => lines.Count(l => (string?)l["t"] == "rewind"), () => Is.EqualTo(1));
            AddAssert("the same way as before", () => (bool)lines.Single(l => (string?)l["t"] == "section")["later"]!);
        }

        private PauseOverlay pauseMenu => Player.ChildrenOfType<PauseOverlay>().Single();

        /// <summary>
        /// Esc pauses there like anywhere else in a map, and going on goes on with the spot (2026-12-26: "make it so when i press esc it pauses when are the 1/something parts and dosent leave
        /// the map"). It went straight to the results before.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestEscapePausesAtASpotAfterTheMap(bool onTheWay)
        {
            long score = 0;
            double pausedAt = 0;
            Stopwatch paused = null!;

            leaveASpotAndFinish();

            AddStep("remember the score", () => score = Player.ScoreProcessor.TotalScore.Value);
            AddUntilStep("going back", () => speedOnScreen, () => Does.Contain("Back to a hard spot"));

            if (!onTheWay)
                AddUntilStep("playing there", () => Player.GameplayClockContainer.IsRunning && Player.DrawableRuleset.FrameStableClock.CurrentTime < stuck_at);

            // Right after the last time it's refused, as anywhere else.
            AddUntilStep("escape pauses", () =>
            {
                if (!Player.GameplayClockContainer.IsPaused.Value)
                    InputManager.Key(Key.Escape);

                return Player.GameplayClockContainer.IsPaused.Value;
            });
            AddUntilStep("with the menu", () => pauseMenu.State.Value, () => Is.EqualTo(Visibility.Visible));

            AddStep("wait", () => paused = Stopwatch.StartNew());
            AddUntilStep("two seconds", () => paused.ElapsedMilliseconds > 2000);
            AddStep("where it stands", () => pausedAt = Player.DrawableRuleset.FrameStableClock.CurrentTime);
            AddAssert("no results", () => resultsPlayer.ScoreOnResults, () => Is.Null);
            AddAssert("still to come back to", () => mod.ComesBack.Value, () => Is.EqualTo(ModRewind.ComingBack.Now));
            AddUntilStep("a little longer", () => paused.ElapsedMilliseconds > 2500);
            AddAssert("nothing moves", () => Player.DrawableRuleset.FrameStableClock.CurrentTime, () => Is.EqualTo(pausedAt).Within(2));

            AddStep("go on", () =>
            {
                hitting = true;
                Player.Resume();
            });
            AddUntilStep("playing again", () =>
            {
                // osu! wants a click where the cursor was.
                if (Player.GameplayClockContainer.IsPaused.Value)
                    InputManager.Key(Key.Z);

                return Player.GameplayClockContainer.IsRunning;
            });
            AddUntilStep("practised there", () => readRecord()?.Any(l => (string?)l["t"] == "backDone") == true);
            AddUntilStep("the results", () => resultsPlayer.ScoreOnResults, () => Is.Not.Null);
            AddAssert("with the same score", () => resultsPlayer.ScoreOnResults!.TotalScore, () => Is.EqualTo(score));
        }

        [Test]
        public void TestResultsCanComeRightAway()
        {
            long score = 0;

            leaveASpotAndFinish();

            AddStep("remember the score", () => score = Player.ScoreProcessor.TotalScore.Value);
            AddUntilStep("going back", () => speedOnScreen, () => Does.Contain("Back to a hard spot"));
            AddUntilStep("pause", () => Player.GameplayClockContainer.IsPaused.Value || Player.Pause());
            AddStep("quit", () => pauseMenu.OnQuit!.Invoke());
            AddUntilStep("the results", () => resultsPlayer.ScoreOnResults, () => Is.Not.Null);
            AddAssert("with the score of the map", () => resultsPlayer.ScoreOnResults!.TotalScore, () => Is.EqualTo(score));
            AddAssert("nothing more to come back to", () => mod.ComesBack.Value, () => Is.EqualTo(ModRewind.ComingBack.Nothing));
            AddAssert("without the menu", () => pauseMenu.State.Value, () => Is.EqualTo(Visibility.Hidden));
            AddAssert("the music stays stopped", () => Player.GameplayClockContainer.IsRunning, () => Is.False);
            // A slider still held when the results came kept its looping sound going there (2026-12-21).
            AddAssert("the map makes no more sounds", () => ((ISamplePlaybackDisabler)Player).SamplePlaybackDisabled.Value);
        }

        /// <summary>
        /// However well it goes, the map stops getting faster a little over what the player kept up the last time.
        /// </summary>
        [Test]
        public void TestStopsAtTheTopSpeed()
        {
            List<JObject> lines = null!;

            AddStep("kept up 105% last time", () => writeEarlierPlays(1.05));
            AddStep("hit everything", () => hitting = true);

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 60).Select(i => 1000d + i * 300).ToArray());

            AddUntilStep("recording", () => (lines = readRecord())?.Count(l => (string?)l["t"] == "speed") > 1);
            AddAssert("started at that speed", () => lines.Where(l => (string?)l["t"] == "speed").Select(l => (double)l["speed"]!).First(), () => Is.InRange(1, 1.05));
            AddUntilStep("as fast as it may", () => speeds.LastOrDefault(), () => Is.EqualTo(1.155).Within(0.03));
            AddAssert("no speed on the screen", () => speedOnScreen, () => Is.Empty);
            // Not much later: it's allowed a little more with every note once they've played at it for as many notes as they may miss one in.
            AddUntilStep("a while later", () => Player.GameplayClockContainer.CurrentTime > 5000);
            AddAssert("without a rewind", () => mod.Rewinds, () => Is.Zero);
            AddAssert("never faster", () => speeds.Max(), () => Is.EqualTo(1.155).Within(0.03));
        }

        /// <summary>
        /// What was pressed early or late the time before mustn't matter: a slider whose start was pressed before where the rewind lands used to play by itself,
        /// and a circle before there that was hit late came back, to be missed if it wasn't hit again.
        /// </summary>
        [TestCase(1990, 2060, true)]
        [TestCase(2080, 2120, true)]
        [TestCase(2080, 2230, true)]
        [TestCase(2080, 2120, false)]
        public void TestEverythingAfterALandingIsPlayedAgain(double circlePress, double sliderPress, bool overload)
        {
            const double circle = 2000;
            const double slider = 2150;
            const double missed = 2700;

            bool circleShown = false, circleUndone = false, sliderDone = false, sliderShown = false;
            double landedAt = double.NaN, markerOff = double.NaN;
            bool clickedEarly = false;
            double firstScale = double.NaN, previousScale = double.NaN, previousTime = double.NaN, preempt = double.NaN;
            var shrinking = new List<double>();
            var pressed = new HashSet<double>();

            AddStep("never played before", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                RunUpChoice.AlwaysInTests = 1;
            });

            CreateModTest(new ModTestData
            {
                // The normal rewind starts again in the same way.
                Mod = overload ? new OsuModRewindOverloadOnMiss() : new OsuModRewindOnMiss { RunUpNotes = { Value = 1 } },
                Autoplay = false,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new HitCircle { StartTime = 1700, Position = positionOf(0) },
                        new HitCircle { StartTime = 1850, Position = positionOf(1) },
                        new HitCircle { StartTime = circle, Position = positionOf(0) },
                        new Slider { StartTime = slider, Position = positionOf(2), Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(25, 0) }) },
                        new HitCircle { StartTime = missed, Position = positionOf(1) },
                    }
                },
                PassCondition = () => true,
            });

            AddStep("play, missing the last one at first", () => player = Scheduler.AddDelayed(() =>
            {
                if (Player?.GameplayClockContainer == null || !Player.IsLoaded)
                    return;

                if (!Player.GameplayClockContainer.IsRunning)
                {
                    var marker = Player.ChildrenOfType<CircularContainer>().FirstOrDefault(c => c.BorderThickness == 6 && c.Alpha == 1 && c.Scale.X == 1);

                    if (marker != null)
                        markerOff = (marker.ScreenSpaceDrawQuad.Centre - Player.DrawableRuleset.Playfield.ToScreenSpace(positionOf(2))).Length;

                    return;
                }

                double t = Player.GameplayClockContainer.CurrentTime;
                bool again = mod.Rewinds > 0;

                if (t < lastPress - 100)
                    pressed.Clear();

                lastPress = t;

                // The approach circle closes as evenly as the song plays, all the way from its full size.
                if (again && t < slider - 50 && Player.ChildrenOfType<DrawableSlider>().FirstOrDefault(d => d.HitObject?.StartTime == slider && d.IsAlive) is { } next)
                {
                    double scale = next.HeadCircle.ApproachCircle.Scale.X;
                    double now = next.Time.Current;
                    preempt = next.HitObject.TimePreempt;

                    if (double.IsNaN(firstScale))
                        firstScale = scale;
                    else if (now - previousTime > 5)
                        shrinking.Add((previousScale - scale) / (now - previousTime));

                    (previousScale, previousTime) = (scale, now);
                }

                // Further from it than the 150 ms it can be hit early. That's a miss in the middle of the map.
                if (again && !clickedEarly && t < slider - 160)
                {
                    clickedEarly = true;
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(positionOf(2)));
                    InputManager.PressKey(Key.Z);
                    InputManager.ReleaseKey(Key.Z);
                }

                if (again && t < slider - 20)
                {
                    if (double.IsNaN(landedAt))
                        landedAt = t;

                    circleUndone |= Player.ScoreProcessor.HitEvents.All(e => e.HitObject.StartTime != circle);
                    sliderDone |= Player.ScoreProcessor.HitEvents.Any(e => e.HitObject.StartTime >= slider);
                    circleShown |= Player.ChildrenOfType<DrawableHitCircle>().Any(d => d.HitObject?.StartTime == circle && d.IsAlive && d.IsPresent);
                    sliderShown |= Player.ChildrenOfType<DrawableSlider>().Any(d => d.HitObject?.StartTime == slider && d.IsAlive && d.IsPresent);
                }

                press(1700, 0, !again);
                press(1850, 1, !again);
                press(circlePress, 0, !again);
                press(again ? slider : sliderPress, 2, true);
                press(missed, 1, again);

                void press(double at, int position, bool wanted)
                {
                    // One frame can go past two of them on a busy computer.
                    if (!wanted || t < at || t > at + 100 || !pressed.Add(position * 10000 + at))
                        return;

                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(positionOf(position)));
                    InputManager.PressKey(Key.Z);

                    // Sliders are held.
                    if (position != 2)
                        InputManager.ReleaseKey(Key.Z);
                    else
                        Scheduler.AddDelayed(() => InputManager.ReleaseKey(Key.Z), 350);
                }
            }, 0, true));

            AddUntilStep("rewound", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(1));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("only once", () => mod.Rewinds, () => Is.EqualTo(1));
            AddAssert("although the first click was too early", () => clickedEarly);
            AddAssert("its approach circle started from its full size", () => firstScale, () => Is.GreaterThan(3.5));
            AddAssert("and kept its pace", () => shrinking, () => Has.Count.GreaterThan(3).And.All.InRange(2.9 / preempt, 3.1 / preempt));
            AddAssert("the marker was around the slider", () => markerOff, () => Is.LessThan(2));
            AddAssert("with time before the slider", () => landedAt, () => Is.InRange(slider - 1700, slider - 600));
            AddAssert("the slider had to be started again", () => sliderDone, () => Is.False);
            AddAssert("and was there", () => sliderShown);
            AddAssert("the circle stayed done", () => circleUndone, () => Is.False);
            AddAssert("and didn't show", () => circleShown, () => Is.False);
            AddAssert("nothing is missed", () => Player.ScoreProcessor.Statistics.Where(s => s.Value > 0).Select(s => s.Key), () => Has.None.Matches<HitResult>(r => r is HitResult.Miss or HitResult.LargeTickMiss or HitResult.IgnoreMiss));
            AddAssert("full combo", () => Player.ScoreProcessor.Combo.Value, () => Is.EqualTo(Player.ScoreProcessor.MaximumCombo));
            AddAssert("each hit is kept once", () => Player.ScoreProcessor.HitEvents.Select(e => e.HitObject), () => Is.Unique);
            AddAssert("in the results", () => Player.ScoreProcessor.HitEvents.Count, () => Is.EqualTo(Player.ScoreProcessor.JudgedHits));
        }

        /// <summary>
        /// While everything stands still after a rewind, lines shouldn't lead from a circle that stays done, nor to one that isn't there yet.
        /// </summary>
        [TestCase(5)]
        [TestCase(10)]
        public void TestLinesOnlyLeadToCirclesThatAreThere(float approachRate)
        {
            const double missed = 4000;

            var toNothing = new HashSet<string>();
            int looked = 0, linesLater = 0;

            AddStep("circles far apart", () =>
            {
                jumpsFrom = 0;
                leftOut = (missed, 1);
                approach = approachRate;
            });

            double[] circles = Enumerable.Range(0, 14).Select(i => 1000 + i * 300d).ToArray();

            createPlay(new OsuModRewindOverloadOnMiss(), circles);

            AddStep("look at the lines", () => watcher = Scheduler.AddDelayed(() =>
            {
                if (mod.Rewinds == 0 || Player.GameplayClockContainer == null)
                    return;

                var lines = Player.ChildrenOfType<FollowPointConnection>().Where(c => c.Entry?.End != null && c.ChildrenOfType<FollowPoint>().Any(f => f.IsAlive && f.Alpha > 0.05)).Select(c => c.Entry!).ToList();

                if (Player.GameplayClockContainer.IsRunning)
                {
                    linesLater += lines.Count;
                    return;
                }

                double now = Player.DrawableRuleset.FrameStableClock.CurrentTime;

                // Still on the way back, unless it stays for a while.
                if (now != lastLook)
                {
                    lastLook = now;
                    stoodSince = Time.Current;
                }

                if (Time.Current - stoodSince < 200)
                    return;

                looked++;

                foreach (var line in lines)
                {
                    bool startIsDone = Player.ScoreProcessor.HitEvents.Any(e => e.HitObject == line.Start);
                    bool endIsThere = line.End!.StartTime - line.End.TimePreempt <= now;

                    if (startIsDone || !endIsThere)
                        toNothing.Add($"{line.Start.StartTime:N0} to {line.End.StartTime:N0} at {now:N0}");
                }
            }, 0, true));

            AddUntilStep("rewound", () => mod.Rewinds, () => Is.EqualTo(1));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop looking", () => watcher?.Cancel());
            AddAssert("looked while it stood still", () => looked, () => Is.GreaterThan(3));
            AddAssert("no line led to nothing", () => toNothing, () => Is.Empty);
            AddAssert("the others showed", () => linesLater, () => Is.GreaterThan(0));
        }

        /// <summary>
        /// In a map made of parts of others, what comes before a part has other music and another rhythm. Playing it again doesn't help with a miss at the start of the part.
        /// </summary>
        [TestCase(3800)]
        [TestCase(4100)]
        [TestCase(4400)]
        public void TestRewindStaysInThePart(double missed)
        {
            AddStep("a map of two parts", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                parts = new[] { new PracticePart("one", 11000, 12500, 1000, new BeatmapDifficulty()), new PracticePart("two", 53800, 55300, 3800, new BeatmapDifficulty()) };
                leftOut = (missed, 1);
            });

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            AddUntilStep("rewound", () => mod.Rewinds, () => Is.EqualTo(1));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("to the start of the part", () => (double?)readRecord().Last(l => (string?)l["t"] == "rewind")["to"], () => Is.InRange(2700, 3800));
            AddAssert("nothing else was missed", () => mod.Rewinds, () => Is.EqualTo(1));
            AddAssert("recorded where it's from", () => readRecord().Last(l => (string?)l["t"] == "play")["parts"]?.Select(p => (string?)p["map"]), () => Is.EqualTo(new[] { "one", "two" }));
        }

        /// <summary>
        /// What was reported (2026-12-24): "when a sections needs more rewinds to pass in the practice map at the end of the rewind it plays a bit of the next song before it rewinds back".
        /// A spot goes on for half a second after its last note, but at the end of a part its music is over sooner.
        /// </summary>
        [Test]
        public void TestRepeatingTheEndOfAPartDoesntPlayTheNextSong()
        {
            AddStep("a map of two parts", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                // A part's music goes on for a beat after its last note, so the second one's starts at 2800.
                beat = 300;
                parts = new[] { new PracticePart("one", 11000, 12500, 1000, new BeatmapDifficulty()), new PracticePart("two", 53800, 55300, 3800, new BeatmapDifficulty()) };
                leftOut = (2500, 2);
            });

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 }, MeasureSlowSpeed = { Value = false }, SpeedUpEasyParts = { Value = false } }, Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            AddUntilStep("got stuck", () => mod.Rewinds, () => Is.EqualTo(2));
            AddUntilStep("played it again after a clean pass", () => repeats().Length, () => Is.GreaterThan(1));
            AddAssert("only as long as its music plays", () => repeats().Max(), () => Is.InRange(2750, 2880));

            double[] repeats() => readRecord().Where(l => (string?)l["t"] == "clean" && l["to"]?.Type == JTokenType.Float).Select(l => (double)l["from"]!).ToArray();
        }

        /// <summary>
        /// "sometimes at the very end when its green on a repeted rewind section i do a mistake and it dosent count" (2026-12-25): the last note of the spot wasn't clicked, but could still have been when
        /// the pass was over, so that was a clean one.
        /// </summary>
        [Test]
        public void TestMissingTheLastNoteOfASpotCounts()
        {
            AddStep("miss one twice, then the last one of its spot", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                leftOut = (1600, 2);
                alsoLeftOut = (2000, 3);
            });

            // It ends at 2100, and a click for the one at 2000 counts until 2150.
            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 }, MeasureSlowSpeed = { Value = false }, SpeedUpEasyParts = { Value = false } }, 1000, 1200, 1400, 1600, 1800, 2000, 2400, 2800, 3200, 3600);

            AddUntilStep("played to the end", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("the third time for the last one", () => lines("rewind").Select(l => (double)l["missed"]!), () => Is.EqualTo(new[] { 1600d, 1600, 2000 }));
            AddAssert("while it was repeated", () => (double)lines("section").Single()["end"]!, () => Is.EqualTo(2100));
            AddAssert("no clean pass before that", () => (double)lines("clean").First()["real"]!, () => Is.GreaterThan((double)lines("rewind").Last()["real"]!));

            IEnumerable<JObject> lines(string type) => readRecord().Where(l => (string?)l["t"] == type);
        }

        /// <summary>
        /// The Practice map can be made again when a part is over: with its music, and once nothing in it is still to be repeated.
        /// </summary>
        [Test]
        public void TestSaysWhenAPartIsOver()
        {
            var ending = new List<(double end, double time)>();
            var over = new List<(double time, int rewinds, bool learnt)>();

            AddStep("a map of two parts", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                ending.Clear();
                over.Clear();
                beat = 300;
                parts = new[] { new PracticePart("one", 11000, 12500, 1000, new BeatmapDifficulty()), new PracticePart("two", 53800, 55300, 3800, new BeatmapDifficulty()) };
                leftOut = (2500, 2);
            });

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 }, MeasureSlowSpeed = { Value = false }, SpeedUpEasyParts = { Value = false } }, Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            AddStep("listen", () =>
            {
                mod.PartEnding = end => ending.Add((end, Player.DrawableRuleset.FrameStableClock.CurrentTime));
                mod.PartOver = () => over.Add((Player.DrawableRuleset.FrameStableClock.CurrentTime, mod.Rewinds,
                    readRecord().Any(l => (string?)l["t"] == "clean" && l["next"]?.Type == JTokenType.Null)));
            });

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddUntilStep("both parts were over", () => over.Count, () => Is.EqualTo(2));
            AddAssert("the first with its music", () => over[0].time, () => Is.InRange(2799, 2900));
            AddAssert("known since its last note", () => ending.Select(e => e.end).Distinct(), () => Is.EqualTo(new[] { 2500d, 5300 }));
            AddAssert("while the music still played", () => ending.Last(e => e.end == 2500).time, () => Is.InRange(2500, 2790));
            AddAssert("once it was learnt", () => (over[0].rewinds, over[0].learnt), () => Is.EqualTo((2, true)));
            AddAssert("what was played is told", () => mod.PlayedSoFar()!.Missed, () => Is.EqualTo(new[] { 2500d }));
            AddAssert("and where it got stuck", () => mod.PlayedSoFar()!.Parts.Select(mod.PlayedSoFar()!.ComesBack), () => Is.EqualTo(new[] { true, false }));
        }

        /// <summary>
        /// What was reported: clicking the first note of a part too early went back into the part before, which had been played already. The miss was before the start of its part.
        /// </summary>
        [Test]
        public void TestClickingTooEarlyStaysInItsPart()
        {
            bool cameBack = false;

            AddStep("a map of two parts", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                parts = new[] { new PracticePart("one", 11000, 12500, 1000, new BeatmapDifficulty()), new PracticePart("two", 53800, 55300, 3800, new BeatmapDifficulty()) };
                tooEarly = (3800, 1);
            });

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray());

            AddUntilStep("rewound", () => mod.Rewinds, () => Is.EqualTo(1));
            AddStep("look for the first part", () => Player.DrawableRuleset.NewResult += r => cameBack |= r.HitObject.StartTime < 3000);
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("was clicked too early", () => (double?)readRecord().Last(l => (string?)l["t"] == "rewind")["from"], () => Is.InRange(3500, 3700));
            AddAssert("to the start of its part", () => (double?)readRecord().Last(l => (string?)l["t"] == "rewind")["to"], () => Is.InRange(2700, 3700));
            AddAssert("recorded as that note", () => (double?)readRecord().Last(l => (string?)l["t"] == "rewind")["missed"], () => Is.EqualTo(3800));
            AddAssert("the first part didn't come back", () => cameBack, () => Is.False);
            AddAssert("nothing else was missed", () => mod.Rewinds, () => Is.EqualTo(1));
        }

        /// <summary>
        /// A note that's clicked too early is still that note. It used to count as one between it and the note before, so it went back one further than chosen.
        /// </summary>
        [Test]
        public void TestClickingTooEarlyGoesBackAsFarAsChosen()
        {
            AddStep("click one too early", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                RunUpChoice.AlwaysInTests = 3;
                tooEarly = (4900, 1);
            });

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 16).Select(i => 1000 + i * 300d).ToArray());

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("went back once", () => mod.Rewinds, () => Is.EqualTo(1));
            AddAssert("for that note", () => (double?)readRecord().Single(l => (string?)l["t"] == "rewind")["missed"], () => Is.EqualTo(4900));
            AddAssert("as far as chosen", () => (double?)readRecord().Single(l => (string?)l["t"] == "rewind")["to"], () => Is.InRange(3701, 4000));
        }

        /// <summary>
        /// How far it goes back is chosen for each place, with nothing in between that makes it longer or shorter. The record says what was chosen, as the next play shows how good it was.
        /// </summary>
        [TestCase(2)]
        [TestCase(8)]
        public void TestGoesBackAsFarAsChosen(int notes)
        {
            AddStep("miss a note", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                RunUpChoice.AlwaysInTests = notes;
                leftOut = (4900, 1);
            });

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 16).Select(i => 1000 + i * 300d).ToArray());

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("went back once", () => mod.Rewinds, () => Is.EqualTo(1));
            AddAssert("as far as chosen", () => (int?)readRecord().Single(l => (string?)l["t"] == "rewind")["run"], () => Is.EqualTo(notes));
            AddAssert("recorded what was chosen", () => (int?)readRecord().Single(l => (string?)l["t"] == "rewind")["aim"], () => Is.EqualTo(notes));
        }

        /// <summary>
        /// What was reported (2026-12-24): "in the practice map on a part if i miss on to the next it shows the mistakes on the previous part". What led up to a miss at the start of a part
        /// were the last notes of the part before, with how late they were: another song, over for good.
        /// </summary>
        /// <param name="missed">The first note of the second part, or its third.</param>
        [TestCase(3800)]
        [TestCase(4400)]
        public void TestAMissDoesntShowThePartBefore(double missed)
        {
            JObject lead = null!;

            AddStep("two parts", () =>
            {
                if (LocalStorage.Exists(PracticeLog.LEAD_FILENAME))
                    LocalStorage.Delete(PracticeLog.LEAD_FILENAME);

                parts = new[]
                {
                    new PracticePart("one", 11000, 12500, 1000, new BeatmapDifficulty()),
                    new PracticePart("two", 53800, 55300, 3800, new BeatmapDifficulty()),
                };
                leftOut = (missed, 1);
            });

            createPlay(new OsuModRewindOverloadOnMiss(), new[] { 1000, 3800 }.SelectMany(s => Enumerable.Range(0, 6).Select(i => s + i * 300d)).ToArray());

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("read what led up to it", () =>
            {
                using (var stream = LocalStorage.GetStream(PracticeLog.LEAD_FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                    lead = reader.ReadToEnd().Split('\n').Where(l => l.Length > 0).Select(JObject.Parse).First(l => Math.Abs((double)l["missed"]! - missed) < 1);
            });
            AddAssert("only the notes of its own part", () => lead["notes"]!.Select(n => (double)n[0]!), () => Is.EqualTo(new[] { 3800d, 4100 }.Where(t => t < missed)));
            AddAssert("the cursor from after the part before", () => lead["way"]!.Select(w => (double)w[0]!).ToArray(), () => Has.Length.GreaterThan(2).And.All.GreaterThanOrEqualTo(missed > 3800 ? 3799 : 2499));
        }

        /// <summary>
        /// What was reported: after a part of a very hard map, the parts of other maps were as slow as that one, although the player plays those much faster.
        /// </summary>
        [TestCase(0)]
        [TestCase(-36)]
        public void TestEachPartPlaysAtItsOwnMapsSpeed(double audioOffset)
        {
            List<JObject> lines = null!;

            AddStep("two maps played at different speeds", () =>
            {
                LocalConfig.SetValue(OsuSetting.AudioOffset, audioOffset);
                LocalStorage.Delete(PracticeLog.FILENAME);

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
                using (var writer = new StreamWriter(stream))
                {
                    for (int i = 0; i < 8; i++)
                    {
                        write("one", 11000, 0.5, i);
                        write("two", 53800, 1.4, i);
                    }

                    void write(string map, int start, double speed, int index) => writer.Write(FormattableString.Invariant(
                        $"{{\"t\":\"play\",\"v\":15,\"id\":\"{map}{index}\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{{\"acronym\":\"RO\"}}],\"map\":\"{map}\",\"start\":{start},\"end\":{start + 1500},\"speedsUp\":true,\"between\":10}}\n")
                        + FormattableString.Invariant($"{{\"t\":\"demands\",\"id\":\"{map}{index}\",\"effort\":0.2,\"rate\":1,\"of\":[1]}}\n{{\"t\":\"speed\",\"id\":\"{map}{index}\",\"at\":{start},\"speed\":{speed}}}\n")
                        + FormattableString.Invariant($"{{\"t\":\"rewind\",\"id\":\"{map}{index}\",\"missed\":{start + 300 * (index % 6)},\"speed\":{speed}}}\n")
                        + FormattableString.Invariant($"{{\"t\":\"end\",\"id\":\"{map}{index}\",\"reached\":{start + 1500},\"finished\":true,\"usualSpeed\":{speed},\"topSpeed\":{speed}}}\n"));
                }

                parts = new[]
                {
                    new PracticePart("one", 11000, 12500, 1000, new BeatmapDifficulty()),
                    new PracticePart("two", 53800, 55300, 3800, new BeatmapDifficulty(), Random: new RandomPlacement("two", "{\"seed\":5,\"angle_sharpness\":2.5}")),
                    new PracticePart("one", 11000, 12500, 6600, new BeatmapDifficulty()),
                };
                // Missing the last note of a part is still about that part.
                leftOut = (2500, 2);
            });

            createPlay(new OsuModRewindOverloadOnMiss(), new[] { 1000, 3800, 6600 }.SelectMany(s => Enumerable.Range(0, 6).Select(i => s + i * 300d)).ToArray());

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("read the record", () => lines = readRecord().SkipWhile(l => (string?)l["t"] != "play" || l["parts"] == null).ToList());
            AddAssert("remembers where Random had put the notes", () => lines[0]["parts"]!.Select(p => (int?)p["random"]?.SelectToken("settings.seed")), () => Is.EqualTo(new int?[] { null, 5, null }));
            AddAssert("slow in the first part", () => speedAt(1000), () => Is.InRange(0.3, 0.75));
            AddAssert("also after the misses", () => lines.Where(l => (string?)l["t"] == "rewind").Select(l => (double)l["speed"]!).ToList(), () => Has.Count.GreaterThanOrEqualTo(2).And.All.LessThan(0.75));
            AddAssert("fast in the second one", () => speedAt(3800), () => Is.InRange(1.05, 1.6));
            // Right after the last note of the first part, which is hit up to 20 ms before its time.
            AddAssert("from its start on", () => lines.Where(l => (string?)l["t"] == "speed" && (double)l["speed"]! > 0.75).Select(l => (double)l["at"]!).First(), () => Is.InRange(2480, 2900));
            AddAssert("slow again in the third", () => speedAt(6600), () => Is.InRange(0.3, 0.75));

            double speedAt(double time) => lines.Where(l => (string?)l["t"] == "speed" && (double)l["at"]! <= time + 1).Select(l => (double)l["speed"]!).Last();
        }

        /// <summary>
        /// The top speed is whatever the player can keep up, so the game itself has to keep up: every kind of object, hit by autoplay.
        /// </summary>
        [TestCase(1.5)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(5)]
        public void TestEveryObjectWorksFast(double rate)
        {
            CreateModTest(new ModTestData
            {
                Mod = new OsuModMuted(),
                Autoplay = true,
                CreateBeatmap = () => new Beatmap
                {
                    HitObjects = new List<HitObject>
                    {
                        new HitCircle { StartTime = 1000, Position = new Vector2(100) },
                        new HitCircle { StartTime = 1300, Position = new Vector2(400, 300) },
                        new Slider { StartTime = 2000, Position = new Vector2(100), Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(200, 0) }), RepeatCount = 1 },
                        new Spinner { StartTime = 5000, Duration = 3000, Position = OsuPlayfield.BASE_SIZE / 2 },
                        new HitCircle { StartTime = 9000, Position = new Vector2(256, 192) },
                    }
                },
                PassCondition = () => Player?.ScoreProcessor?.HasCompleted.Value == true && Player.ScoreProcessor.Accuracy.Value == 1 && Player.GameplayClockContainer.GetTrueGameplayRate() == rate,
            });

            AddStep("play it fast", () => Player.GameplayClockContainer.AdjustmentsFromMods.AddAdjustment(AdjustableProperty.Tempo, new BindableDouble(rate)));
        }

        /// <summary>
        /// The lines of the latest play, or null while they can't be read.
        /// </summary>
        private List<JObject> readRecord()
        {
            if (!LocalStorage.Exists(PracticeLog.FILENAME))
                return null!;

            try
            {
                List<JObject> lines;

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                    lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToList();

                // An earlier test's play can still be ending, into the same file.
                string? id = (string?)lines.LastOrDefault(l => (string?)l["t"] == "play")?["id"];
                lines.RemoveAll(l => (string?)l["id"] != id);
                return lines;
            }
            catch (IOException)
            {
                // Being written to right now.
                return null!;
            }
        }

        [Test]
        public void TestTheTwoKinds()
        {
            var ok = new JudgementResult(new HitCircle(), new OsuJudgement()) { Type = HitResult.Ok };

            AddAssert("a 100 isn't a miss", () => new OsuModRewindOverloadOnMiss().ShouldRewind(ok), () => Is.False);
            AddAssert("but it isn't an SS either", () => new OsuModRewindOverloadOnNotSS().ShouldRewind(ok), () => Is.True);
            AddAssert("can't be used with the others", () => new OsuModRewindOverloadOnMiss().IncompatibleMods.Any(t => t.IsAssignableFrom(typeof(OsuModRewindOnMiss))));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TestBothKindsOfModRecordTheirPractice(bool slows)
        {
            List<JObject> lines = null!;

            AddStep("forget earlier plays", () => LocalStorage.Delete(PracticeLog.FILENAME));

            createPlay(slows ? new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 } } : new OsuModRewindOnMiss(), 1500, stuck_at, 6000);

            AddUntilStep("rewound three times", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(3));
            AddStep("start hitting it", () => hitting = true);
            AddUntilStep("finished", () => Player.ScoreProcessor.HasCompleted.Value && Player.GameplayClockContainer.CurrentTime > 6000);

            // Without leaving first: on the results screen the play is still there.
            AddUntilStep("recorded to the end", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "end") == true);

            AddAssert("says which mod", () => (string?)lines[0]["mod"], () => Is.EqualTo(slows ? "RO" : "RW"));
            AddAssert("only the first miss was a first try", () => lines.Where(l => (string?)l["t"] == "rewind" && (double)l["missed"]! == stuck_at).Select(l => (bool)l["first"]!).Take(3),
                () => Is.EqualTo(new[] { true, false, false }));
            AddAssert("clean passes only with Rewind Overload", () => lines.Any(l => (string?)l["t"] == "clean"), () => Is.EqualTo(slows));
            AddAssert("the spot and its timing only with Rewind Overload", () => lines.Count(l => (string?)l["t"] == "section"), () => Is.EqualTo(slows ? 1 : 0));

            if (slows)
            {
                AddAssert("where the spot is", () => (double)lines.Single(l => (string?)l["t"] == "section")["start"]!, () => Is.LessThan(stuck_at));
                AddAssert("the speed it needs", () => (double)lines.Single(l => (string?)l["t"] == "section")["halfClean"]!, () => Is.InRange(0.5, 1.2));
            }

            AddAssert("the gap before what was missed", () => lines.Where(l => (string?)l["t"] == "rewind" && (double)l["missed"]! == stuck_at).All(l => (double)l["gap"]! == stuck_at - 1500));
            AddAssert("finished", () => (bool)lines.Last()["finished"]!);
            AddAssert("says how steady the first hits were", () => (int)lines.Last()["parts"]![0]!["timed"]! >= 2 && (double)lines.Last()["parts"]![0]!["timing"]! >= 0);
            AddAssert("says how long it took", () => (double)lines.Last()["real"]!, () => Is.GreaterThan(1));
        }
    }
}
