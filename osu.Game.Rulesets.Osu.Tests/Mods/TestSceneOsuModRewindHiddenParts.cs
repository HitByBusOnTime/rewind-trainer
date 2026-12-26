// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.UI;
using osu.Game.Tests.Visual;
using osuTK;
using osuTK.Input;

namespace osu.Game.Rulesets.Osu.Tests.Mods
{
    /// <summary>
    /// Some parts of a Practice map are played with Hidden (<see cref="HiddenParts"/>, 2026-12-26: "make it so some parts in the practice maps use the hidden mod when necesary").
    /// </summary>
    public partial class TestSceneOsuModRewindHiddenParts : OsuModTestScene
    {
        /// <summary>
        /// The circle that isn't pressed the first time. In the first part, which is the one with Hidden.
        /// </summary>
        private const double missed_circle = 2500;

        private static readonly double[] circles = Enumerable.Range(0, 6).Select(i => 1000 + i * 300d).Concat(Enumerable.Range(0, 6).Select(i => 3800 + i * 300d)).ToArray();

        private ScheduledDelegate? player;

        /// <summary>
        /// Whether each circle could be seen just before it had to be clicked, by how many times it had gone back.
        /// </summary>
        private readonly Dictionary<int, SortedDictionary<double, bool>> seen = new Dictionary<int, SortedDictionary<double, bool>>();

        /// <summary>
        /// Each time something was said, and when it came up. It goes by real time, which the song runs ahead of in tests.
        /// </summary>
        private readonly List<(string says, double at)> signs = new List<(string, double)>();

        [SetUpSteps]
        public void SetUpClock() => AddStep("refuse big jumps, as release builds do", () =>
        {
            player?.Cancel();
            FrameStabilityContainer.StrictClockJumpsInTests = true;
        });

        [TearDownSteps]
        public void TearDownPlayer() => AddStep("stop playing", () => player?.Cancel());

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

        private void play(params Mod[] mods)
        {
            AddStep("nothing seen yet", () =>
            {
                LocalStorage.Delete(PracticeLog.FILENAME);
                seen.Clear();
                signs.Clear();
            });

            var easy = new BeatmapDifficulty { OverallDifficulty = 0 };

            CreateModTest(new ModTestData
            {
                Mods = mods,
                Autoplay = false,
                CreateBeatmap = () => new Beatmap
                {
                    PracticeParts = new[] { new PracticePart("one", 11000, 12500, 1000, easy, Hidden: true), new PracticePart("two", 53800, 55300, 3800, easy, Hidden: false) },
                    HitObjects = circles.Select((t, i) => (HitObject)new HitCircle { StartTime = t, Position = positionOf(i) }).ToList()
                },
                // The steps below run before this is checked.
                PassCondition = () => true,
            });

            AddStep("play, leaving one circle out the first time", () =>
            {
                var watched = Player;
                var rewind = Player.GameplayState.Mods.OfType<ModRewind>().Single();
                double lastPress = double.NegativeInfinity;
                string? saidBefore = null;

                // Test steps only run every so often, too coarse to hit a circle on time, so check every frame instead.
                player = Scheduler.AddDelayed(() =>
                {
                    if (Player != watched || Player?.GameplayClockContainer == null || !Player.IsLoaded)
                        return;

                    double t = Player.GameplayClockContainer.CurrentTime;

                    string? says = Player.ChildrenOfType<PartSign>().Select(s => s.Shown).FirstOrDefault(s => s != null);

                    if (says != null && says != saidBefore)
                        signs.Add((says, t));

                    saidBefore = says;

                    if (!Player.GameplayClockContainer.IsRunning)
                        return;

                    if (!seen.TryGetValue(rewind.Rewinds, out var here))
                        seen[rewind.Rewinds] = here = new SortedDictionary<double, bool>();

                    foreach (var circle in Player.DrawableRuleset.Playfield.HitObjectContainer.AliveObjects.OfType<DrawableHitCircle>())
                    {
                        if (!circle.Judged && t >= circle.HitObject.StartTime - 200 && t <= circle.HitObject.StartTime - 70)
                            here[circle.HitObject.StartTime] = circle.Alpha > 0.5f && circle.CirclePiece.Alpha > 0.5f;
                    }

                    if (t < lastPress - 100)
                        lastPress = double.NegativeInfinity;

                    for (int i = 0; i < circles.Length; i++)
                    {
                        if (t < circles[i] - 60 || t > circles[i] + 60 || lastPress >= circles[i] - 60 || (circles[i] == missed_circle && rewind.Rewinds == 0))
                            continue;

                        lastPress = t;
                        InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(positionOf(i)));
                        InputManager.PressKey(Key.Z);
                        InputManager.ReleaseKey(Key.Z);
                    }
                }, 0, true);
            });

            AddUntilStep("the map was finished", () => Player.ScoreProcessor.HasCompleted.Value);
            AddStep("stop watching", () => player?.Cancel());
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TestOnlyThatPartIsHidden(bool overload)
        {
            play(overload ? new OsuModRewindOverloadOnMiss { SpeedUpEasyParts = { Value = false } } : new OsuModRewindOnMiss());

            AddAssert("its first circle is shown", () => seen[0].First(), () => Is.EqualTo(new KeyValuePair<double, bool>(1000, true)));
            AddAssert("the others are hidden", () => seen[0].Where(c => c.Key is > 1000 and < 3000).Select(c => c.Value).ToList(), () => Has.Count.GreaterThanOrEqualTo(4).And.All.False);

            // Where nothing more was missed, as a busy computer can skip over a press.
            AddAssert("the first one after a rewind is shown", () => seen.Where(s => s.Key > 0).Select(s => s.Value.First().Value), () => Is.Not.Empty.And.All.True);
            AddAssert("which was hidden before", () => seen[1].First().Key, () => Is.InRange(1200, 2300));
            AddAssert("and those after it are hidden again", () => seen[1].Skip(1).Where(c => c.Key < 3000).Select(c => c.Value), () => Is.Not.Empty.And.All.False);
            AddAssert("the next part is shown", () => seen.Values.SelectMany(s => s).Where(c => c.Key > 3000).Select(c => c.Value).ToList(), () => Has.Count.GreaterThanOrEqualTo(5).And.All.True);

            AddAssert("says so once", () => signs.Select(s => s.says), () => Is.EqualTo(new[] { "Hidden" }));
            AddAssert("before that part", () => signs[0].at, () => Is.LessThan(1000));
            AddUntilStep("the record says which part it was", () => partsInRecord()?.Select(p => (bool?)p["hidden"]), () => Is.EqualTo(new bool?[] { true, false }));
        }

        /// <summary>
        /// There can't be two of it, and it doesn't go with everything.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TestNotWithModsItDoesntGoWith(bool hidden)
        {
            play(new OsuModRewindOnMiss(), hidden ? new OsuModHidden() : new OsuModTraceable());

            AddAssert("nothing is said", () => signs, () => Is.Empty);
            AddUntilStep("nor recorded", () => partsInRecord()?.Select(p => (bool?)p["hidden"]), () => Is.EqualTo(new bool?[] { null, null }));

            if (hidden)
                AddAssert("the other part is hidden as well", () => seen.Values.SelectMany(s => s).Where(c => c.Key > 3800).Select(c => c.Value), () => Is.Not.Empty.And.All.False);
        }

        private JArray? partsInRecord()
        {
            try
            {
                if (!LocalStorage.Exists(PracticeLog.FILENAME))
                    return null;

                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).LastOrDefault(l => (string?)l["t"] == "play")?["parts"] as JArray;
            }
            catch (IOException)
            {
                // Being written to right now.
                return null;
            }
        }
    }
}
