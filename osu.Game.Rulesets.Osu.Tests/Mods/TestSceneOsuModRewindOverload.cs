// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu.Judgements;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play;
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

        [SetUpSteps]
        public void SetUpClock() => AddStep("refuse big jumps, as release builds do", () =>
        {
            // Still pressing keys if an earlier test failed.
            player?.Cancel();
            FrameStabilityContainer.StrictClockJumpsInTests = true;
            hitting = false;
            missing = false;
            lastPress = double.NegativeInfinity;
            speeds.Clear();
        });

        [TearDownSteps]
        public void TearDownPlayer() => AddStep("stop playing", () => player?.Cancel());

        [OneTimeTearDown]
        public void TearDownStrictClock() => FrameStabilityContainer.StrictClockJumpsInTests = false;

        private ModRewind mod => Player.GameplayState.Mods.OfType<ModRewind>().Single();

        /// <summary>
        /// Circles soon after each other in the same place get moved apart.
        /// </summary>
        private static Vector2 positionOf(int index) => new Vector2(100 + index % 4 * 100, 192);

        private void createPlay(Mod mod, params double[] circles)
        {
            CreateModTest(new ModTestData
            {
                Mod = mod,
                Autoplay = false,
                CreateBeatmap = () => new Beatmap { HitObjects = circles.Select((t, i) => (HitObject)new HitCircle { StartTime = t, Position = positionOf(i) }).ToList() },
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

                for (int i = 0; i < circles.Length; i++)
                {
                    double circle = circles[i];

                    if (missing || (circle == stuck_at && !hitting))
                        continue;

                    if (t < circle - 20 || t > circle + 90 || lastPress >= circle - 20)
                        continue;

                    lastPress = t;
                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(positionOf(i)));
                    InputManager.PressKey(Key.Z);
                    InputManager.ReleaseKey(Key.Z);
                }
            }, 0, true));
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
            AddAssert("in whole percents", () => speeds.All(s => Math.Abs(s * 100 - Math.Round(s * 100)) < 0.0001));
            AddAssert("no miss is left", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);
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
            double fastest = 0;

            AddStep("never played before", () => LocalStorage.Delete(PracticeLog.FILENAME));
            AddStep("hit everything", () => hitting = true);

            createPlay(new OsuModRewindOverloadOnMiss(), circles);

            AddUntilStep("faster", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.GreaterThan(1.25));
            AddAssert("without a rewind", () => mod.Rewinds, () => Is.Zero);
            AddAssert("never much at once", () => speeds.Zip(speeds.Skip(1), (a, b) => b / a).Max(), () => Is.LessThan(1.03));
            AddAssert("the music keeps its pitch", () => Player.GameplayClockContainer.AdjustmentsFromMods.AggregateFrequency.Value, () => Is.EqualTo(1));

            AddStep("stop hitting", () =>
            {
                fastest = speeds.Max();
                missing = true;
            });
            AddUntilStep("rewound", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(1));
            AddStep("hit everything again", () => missing = false);
            AddUntilStep("slower", () => speeds[^1], () => Is.LessThan(fastest));

            // A step may only take ten seconds.
            AddUntilStep("halfway", () => Player.GameplayClockContainer.CurrentTime > 14000);
            AddUntilStep("most of the way", () => Player.GameplayClockContainer.CurrentTime > 20000);
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("no miss is left", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);

            List<JObject> lines = null!;
            AddUntilStep("recorded to the end", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "end") == true);
            AddAssert("says it sped up", () => (bool)lines[0]["speedsUp"]!);
            AddAssert("says how far apart the notes are", () => (double)lines[0]["interval"]!, () => Is.EqualTo(400));
            AddAssert("has the speeds", () => lines.Where(l => (string?)l["t"] == "speed").Max(l => (double)l["speed"]!), () => Is.GreaterThan(1.25));
            AddAssert("has each ten seconds", () => lines.Last()["parts"]!.Select(b => (double)b["at"]!), () => Is.EqualTo(new[] { 1000d, 11000, 21000 }));
            AddAssert("every circle was tried once", () => lines.Last()["parts"]!.Sum(b => (int)b["tried"]!), () => Is.EqualTo(60));
            AddAssert("with the first misses", () => lines.Last()["parts"]!.Sum(b => (int)b["missed"]!), () => Is.EqualTo((int)lines.Last()["firstMisses"]!));
            AddAssert("says how fast the player is", () => (double)lines.Last()["mapSpeed"]!, () => Is.GreaterThan(1.1));
            AddAssert("says what they kept up", () => (double)lines.Last()["topSpeed"]!, () => Is.InRange(1.05, speeds.Max()));
        }

        /// <summary>
        /// What the mod itself shows, as the song progress is in percents too.
        /// </summary>
        private string speedOnScreen => string.Join(", ", Player.ChildrenOfType<CompositeDrawable>().Where(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal))
                                                                .SelectMany(d => d.ChildrenOfType<SpriteText>()).Where(t => t.IsPresent).Select(t => t.Text.ToString()));

        private void writeEarlierPlay(double speed)
        {
            LocalStorage.Delete(PracticeLog.FILENAME);

            using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Write, FileMode.Create))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write("{\"t\":\"play\",\"v\":4,\"id\":\"earlier\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{\"acronym\":\"NF\"},{\"acronym\":\"RO\"}],\"map\":\"\",\"start\":0,\"end\":100,\"speedsUp\":true}\n"
                             + "{\"t\":\"end\",\"id\":\"earlier\",\"reached\":100,\"finished\":true,\"mapSpeed\":1.9,\"topSpeed\":" + speed.ToString(CultureInfo.InvariantCulture) + "}\n");
            }
        }

        /// <summary>
        /// For someone who keeps up 130%, a spot they're stuck at goes slower than that and back up to it, and then the map goes on at it.
        /// </summary>
        [Test]
        public void TestStuckSpotGoesBackUpToThePlayersOwnSpeed()
        {
            List<JObject> lines = null!;

            AddStep("kept up 130% last time", () => writeEarlierPlay(1.3));

            createPlay(new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 3 } }, 1500, stuck_at, 6000);

            AddUntilStep("rewound three times", () => mod.Rewinds, () => Is.GreaterThanOrEqualTo(3));
            AddUntilStep("the ring says the speed", () => speedOnScreen, () => Does.Contain("%"));
            AddUntilStep("slower than that", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.InRange(0.5, 1.18));
            AddStep("start hitting it", () => hitting = true);
            AddUntilStep("about 130% again", () => Player.GameplayClockContainer.GetTrueGameplayRate(), () => Is.InRange(1.22, 1.3));
            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value && Player.DrawableRuleset.FrameStableClock.CurrentTime > 5900);
            AddAssert("no miss is left", () => Player.ScoreProcessor.Statistics.GetValueOrDefault(HitResult.Miss), () => Is.Zero);
            AddUntilStep("recorded to the end", () => (lines = readRecord())?.Any(l => (string?)l["t"] == "end") == true);
            AddAssert("with the speed it went up to", () => (double)lines.Single(l => (string?)l["t"] == "section")["full"]!, () => Is.InRange(1.22, 1.3));
            AddAssert("learnt at that speed", () => (double)lines.Last(l => (string?)l["t"] == "clean")["speed"]!, () => Is.EqualTo((double)lines.Single(l => (string?)l["t"] == "section")["full"]!));
        }

        /// <summary>
        /// However well it goes, the map stops getting faster a little over what the player kept up the last time.
        /// </summary>
        [Test]
        public void TestStopsAtTheTopSpeed()
        {
            List<JObject> lines = null!;

            AddStep("kept up 105% last time", () => writeEarlierPlay(1.05));
            AddStep("hit everything", () => hitting = true);

            createPlay(new OsuModRewindOverloadOnMiss(), Enumerable.Range(0, 60).Select(i => 1000d + i * 300).ToArray());

            AddUntilStep("recording", () => (lines = readRecord())?.Count(l => (string?)l["t"] == "speed") > 1);
            AddAssert("started at that speed", () => lines.Where(l => (string?)l["t"] == "speed").Select(l => ((double)l["at"]!, (double)l["speed"]!)).First(), () => Is.EqualTo((1000d, 1.05)));
            AddUntilStep("as fast as it may", () => speeds.LastOrDefault(), () => Is.EqualTo(1.16).Within(0.001));
            AddAssert("no speed on the screen", () => speedOnScreen, () => Is.Empty);
            AddUntilStep("a good while later", () => Player.GameplayClockContainer.CurrentTime > 14000);
            AddAssert("without a rewind", () => mod.Rewinds, () => Is.Zero);
            AddAssert("never faster", () => speeds.Max(), () => Is.EqualTo(1.16).Within(0.001));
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
