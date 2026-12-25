// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Input.Bindings;
using osu.Framework.Logging;
using osu.Framework.Testing;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Input.Bindings;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Catch.Mods;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Catch.UI;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mania.UI;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Taiko;
using osu.Game.Rulesets.Taiko.Mods;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Rulesets.Taiko.UI;
using osuTK;
using osuTK.Input;

namespace osu.Game.Tests.Visual.Gameplay
{
    /// <summary>
    /// Rewind Random in play: "make a mod that its just for thouse 2 that it rewinds but its like random so it shift its positions after every rewind" (2026-12-24).
    /// </summary>
    public partial class TestSceneRewindRandom : PlayerTestScene
    {
        private const int count = 12;

        /// <summary>
        /// The note the test's player gets wrong.
        /// </summary>
        private const int missed = 7;

        private Ruleset playing = new OsuRuleset();
        private IBeatmap? map;
        private ScheduledDelegate? presses;

        private readonly HashSet<HitObject> done = new HashSet<HitObject>();
        private readonly List<object[]> layouts = new List<object[]>();

        /// <summary>
        /// The rewinds that showed a mark on their way back.
        /// </summary>
        private readonly HashSet<int> marked = new HashSet<int>();

        /// <summary>
        /// The mark of each rewind, before the notes moved, while it waits after that and once it's played again: how far the dot is from the ring along the way to the missed note and to the
        /// side of it, how far the ring is from that note, and what it says.
        /// </summary>
        private readonly Dictionary<(int rewind, string when), (float along, float side, float off, string? says)> marks = new Dictionary<(int rewind, string when), (float along, float side, float off, string? says)>();

        /// <summary>
        /// What was seen on the way back, before the notes moved.
        /// </summary>
        private readonly HashSet<string> seenGoingBack = new HashSet<string>();

        /// <summary>
        /// How much the notes still showed when they moved, for each rewind, and how far the ring around the first one ever was from any note.
        /// </summary>
        private readonly List<float> notesShownWhenMoved = new List<float>();

        private float? notesShownGoingBack;
        private float ringOff;
        private readonly HashSet<int> ringShown = new HashSet<int>();

        /// <summary>
        /// Where it really was missed, as in <see cref="marks"/>.
        /// </summary>
        private readonly Dictionary<int, (float along, float side)> missedAt = new Dictionary<int, (float along, float side)>();

        private double last, furthest;
        private bool back;

        /// <summary>
        /// Whether notes scroll twice as fast from the one before the missed one on.
        /// </summary>
        private bool getsFaster;

        /// <summary>
        /// The signs and marks that showed after a rewind, and those with no note where they were.
        /// </summary>
        private readonly HashSet<string> signsSeen = new HashSet<string>();

        private int marksSeen;
        private readonly List<string> onNothing = new List<string>();

        protected override Ruleset CreatePlayerRuleset() => playing;

        protected override bool HasCustomSteps => true;

        protected override IBeatmap CreateBeatmap(RulesetInfo ruleset) => map ?? base.CreateBeatmap(ruleset);

        [TearDownSteps]
        public void StopPressing() => AddStep("stop pressing", () =>
        {
            presses?.Cancel();
            early = 0;
            getsFaster = false;
        });

        [TestCase("osu", 0)]
        [TestCase("mania", 0)]
        [TestCase("mania", 40)]
        [TestCase("taiko", 0)]
        [TestCase("catch", 0)]
        public void TestNotesMoveAfterEveryRewind(string mode, double pressedEarly)
        {
            AddStep("press on time or early", () => early = pressedEarly);

            play(mode, new[] { rewindFor(mode), randomFor(mode) }, 3);

            AddUntilStep("played to the end, hitting everything where it is", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("rewound three times", () => layouts.Count, () => Is.EqualTo(4));

            // "just colect data so we can find out what its going on" (2026-12-25).
            AddUntilStep("tries after a rewind are in the record", () => lastLine(PracticeLog.NOTES_FILENAME, "notes")?["again"]?.Count() ?? 0, () => Is.GreaterThan(3));

            if (mode != "catch")
            {
                AddUntilStep("and the presses, going back three times", () => pressTimes().Zip(pressTimes().Skip(1)).Count(p => p.Second < p.First - 100), () => Is.EqualTo(3));
                // The test's player lets go 30 ms after a note, or as much later as a frame takes, and before the next one.
                AddAssert("held for a while", () => lastLine(PracticeLog.PRESSES_FILENAME, "presses")!["presses"]!.Max(p => (double?)p[2]), () => Is.InRange(20d, 500d));
            }

            AddAssert("somewhere else each time", () => Enumerable.Range(1, layouts.Count - 1).Select(i => layouts[i].Zip(layouts[i - 1]).Count(p => !same(p.First, p.Second))), () => Is.All.GreaterThanOrEqualTo(2));
            AddAssert("the missed one too", () => layouts.Select(l => l[missed]).Distinct().Count(), () => Is.GreaterThanOrEqualTo(2));
            AddAssert("notes not reached yet stay", () => layouts.SelectMany(l => l.Skip(missed + 1).Zip(layouts[0].Skip(missed + 1))).All(p => same(p.First, p.Second)));
            AddAssert("and those before the rewind", () => layouts.SelectMany(l => l.Take(2).Zip(layouts[0].Take(2))).All(p => same(p.First, p.Second)));

            // "it shows for a second the old starting position after a rewind and the old position of the mistakes markers" (2026-12-25).
            AddAssert("nothing shows where it was", () => seenGoingBack, () => Is.Empty);
            AddAssert("nor do the notes", () => notesShownWhenMoved, () => Has.Count.EqualTo(3).And.All.LessThan(0.01f));
            AddUntilStep("they show again", () => Player.DrawableRuleset.Playfield.HitObjectContainer.Alpha, () => Is.EqualTo(1));

            if (mode == "osu")
            {
                AddAssert("the first one has its ring", () => ringShown.Count, () => Is.EqualTo(3));
                AddAssert("where it is now", () => ringOff, () => Is.LessThan(1));
            }

            AddAssert("every mistake is shown", () => marked.Count, () => Is.EqualTo(3));

            // "make the mistake visual indicators still visible as normal but to change position and visuals so it makes sense with the new orientation of the circles of random rewind",
            // "cause its still the same patern but place elswere" (2026-12-25).
            foreach (string when in new[] { "waiting", "playing" })
            {
                AddAssert($"shown when {when}", () => marks.Keys.Where(k => k.when == when).Select(k => k.rewind).Order(), () => Is.EqualTo(new[] { 1, 2, 3 }));
                AddAssert("on its note", () => marks.Where(m => m.Key.when == when).Select(m => m.Value.off), () => Is.All.LessThan(1));
            }

            // In mania it's the column that has now what was in the one pressed.
            if (mode == "mania")
                AddAssert("not in the same column", () => marks.Values.Select(m => Math.Abs(m.side)), () => Is.All.GreaterThan(10));
            else
            {
                AddAssert("as far along the way to it as it was", () => marks.Select(m => Math.Abs(m.Value.along - missedAt.GetValueOrDefault(m.Key.rewind, (marks[(1, "waiting")].along, 0)).along)), () => Is.All.LessThan(1));
                AddAssert("and to the side", () => marks.Select(m => Math.Abs(Math.Abs(m.Value.side) - Math.Abs(missedAt.GetValueOrDefault(m.Key.rewind, (0, marks[(1, "waiting")].side)).side))), () => Is.All.LessThan(1));
            }

            // "still have 3x mistake there or whathever for random rewind because i did the same mistake on the same patern" (2026-12-25).
            string mistake = mode switch
            {
                "osu" => "stopped short",
                "mania" => "wrong key",
                "taiko" => "wrong colour",
                _ => "too short",
            };

            AddAssert("says how many times where they are now", () => Enumerable.Range(1, 3).Select(i => marks[(i, "waiting")].says ?? marks[(i, "playing")].says),
                () => Is.EqualTo(new[] { mistake, $"{mistake} ×2", $"{mistake} ×3" }));

            // "make it so it gets data from random rewind mod" (2026-12-24).
            AddUntilStep("the record says where notes moved", () => movedLines().Length, () => Is.EqualTo(3));
            // "if its partialy then make it fully" (2026-12-25).
            AddAssert("and from where on it's the same pattern", () => movedLines().Select(l => (double?)l["sameFrom"]), () => Is.All.EqualTo(1000 + 500 * (missed - 1)));
            AddAssert("the missed one was among them", () => movedLines().All(l => (double)l["from"]! <= 1000 + 500 * missed && (double)l["to"]! >= 1000 + 500 * missed && (int)l["notes"]! > 1));
        }

        /// <summary>
        /// "on taiko sometimes the late to soon wrong color apears and there its no circle there on a random rewind" (2026-12-25). Three ways that happened: a sign on a note from before where the rewind
        /// went back to, one that moved at another scroll speed than its note, and the mark of a note that was hit already.
        /// </summary>
        [TestCase("taiko", false)]
        [TestCase("taiko", true)]
        [TestCase("mania", false)]
        [TestCase("mania", true)]
        public void TestSignsAreOnNotesThatAreThere(string mode, bool overload)
        {
            AddStep("press early, where the notes get faster", () =>
            {
                early = mode == "taiko" ? 65 : 45;
                getsFaster = true;
                looksAtNothing = 0;
                lastMarkAlpha = 0;
            });

            play(mode, new[] { !overload ? rewindFor(mode) : mode == "taiko" ? new TaikoModRewindOverloadOnMiss() : new ManiaModRewindOverloadOnMiss(), randomFor(mode) }, 3);

            AddUntilStep("played past it", () => layouts.Count > 3 && Player.DrawableRuleset.FrameStableClock.CurrentTime > notes[missed].StartTime + 600);
            AddStep("what was seen", () => Logger.Log($"[signs] {mode} {overload}: {signsSeen.Count} signs, {marksSeen} marks"));
            AddAssert("saw signs", () => signsSeen.Count, () => Is.GreaterThan(1));
            AddAssert("saw marks", () => marksSeen, () => Is.GreaterThan(3));
            AddAssert("each on a note that's there", () => onNothing.Distinct().Take(5), () => Is.Empty);
        }

        /// <summary>
        /// "what if we change it for specific things as well like circles for the random rewind based on something to help improvement", for all game modes (2026-12-25). The second time in a row, the way
        /// into the missed note is another one than the map's, and once that's done it goes back for the map's own.
        /// </summary>
        [TestCase("osu")]
        [TestCase("mania")]
        [TestCase("taiko")]
        [TestCase("catch")]
        public void TestOtherWayIntoTheMissedNote(string mode)
        {
            play(mode, new[] { rewindFor(mode), randomFor(mode) }, 2, true);
            AddUntilStep("played to the end", () => Player.ScoreProcessor.HasCompleted.Value);
            AddAssert("went back twice for a miss", () => Player.GameplayState.Mods.OfType<ModRewind>().Single().Rewinds, () => Is.EqualTo(2));
            AddAssert("and once more for the map's own", () => layouts.Count, () => Is.EqualTo(4));
            AddUntilStep("all in the record", () => movedLines().Length, () => Is.EqualTo(3));
            AddAssert("other than the map's the second time only", () => movedLines().Select(l => l["other"]?.Type == JTokenType.String), () => Is.EqualTo(new[] { false, true, false }));
            AddAssert("known to be one of those places", () => movedLines().Select(l => (bool?)l["others"]), () => Is.EqualTo(new bool?[] { null, true, true }));
            AddAssert("both mistakes are shown on their note", () => marks.Where(m => m.Key.when == "waiting").OrderBy(m => m.Key.rewind).Select(m => (m.Key.rewind, m.Value.off < 1)),
                () => Is.EqualTo(new[] { (1, true), (2, true) }));
            AddAssert("nothing shows where it was", () => seenGoingBack, () => Is.Empty);
            AddStep("what it was", () => Logger.Log($"[other] {mode}: {string.Join(", ", movedLines().Select(l => (string?)l["other"] ?? "-"))}; ways {string.Join(", ", layouts.Select(l => wayInto(l)))}"));
            AddAssert("so it was", () => new[] { 1, 3 }.All(i => Math.Abs(wayInto(layouts[i]) - wayInto(layouts[0])) < 1) && Math.Abs(wayInto(layouts[2]) - wayInto(layouts[0])) >= 1);

            // From the note before to the missed one: how far, or whether it's the same column or colour.
            static float wayInto(object[] layout) => (layout[missed - 1], layout[missed]) switch
            {
                (Vector2 a, Vector2 b) => (b - a).Length,
                (ValueTuple<Vector2, Vector2> slider, Vector2 b) => (b - slider.Item2).Length,
                (float a, float b) => Math.Abs(b - a),
                var (a, b) => same(a, b) ? 0 : 1,
            };
        }

        [Test]
        public void TestOtherWaysAreNeverTheLastPass()
        {
            play("osu", new Mod[] { new OsuModRewindOverloadOnMiss(), new OsuModRewindRandom() }, 6, true);
            AddUntilStep("missed a few times", () => layouts.Count, () => Is.GreaterThanOrEqualTo(4));
            AddUntilStep("and then not", () => layouts.Count, () => Is.GreaterThanOrEqualTo(8));
            AddUntilStep("played to the end", () => Player.ScoreProcessor.HasCompleted.Value);
            AddUntilStep("all in the record", () => movedLines().Length, () => Is.EqualTo(layouts.Count - 1));
            AddAssert("some were other ways", () => movedLines().Count(l => l["other"]?.Type == JTokenType.String), () => Is.GreaterThanOrEqualTo(3));
            AddAssert("never two in a row", () => movedLines().Zip(movedLines().Skip(1)).Any(p => p.First["other"]?.Type == JTokenType.String && p.Second["other"]?.Type == JTokenType.String), () => Is.False);
            AddAssert("the last was the map's", () => movedLines()[^1]["other"]?.Type == JTokenType.String, () => Is.False);
        }

        [Test]
        public void TestNotesMoveAfterACleanPass()
        {
            play("osu", new[] { new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 } }, randomFor("osu") }, 2);

            AddUntilStep("repeated after clean passes", () => layouts.Count, () => Is.GreaterThanOrEqualTo(5));
            AddAssert("somewhere else each time", () => Enumerable.Range(1, layouts.Count - 1).Select(i => layouts[i].Zip(layouts[i - 1]).Count(p => !same(p.First, p.Second))), () => Is.All.GreaterThanOrEqualTo(2));
            AddAssert("notes not reached yet stay", () => layouts.SelectMany(l => l.Skip(missed + 1).Zip(layouts[0].Skip(missed + 1))).All(p => same(p.First, p.Second)));
        }

        /// <summary>
        /// "sometimes after a rewind it shows visual indicators of a rewind before the rewind" (2026-12-24): going back after a clean pass showed the mistake from before it.
        /// </summary>
        [Test]
        public void TestNoOldMistakeAfterACleanPass()
        {
            play("osu", new Mod[] { new OsuModRewindOverloadOnMiss { RewindsBeforeSlowing = { Value = 2 } } }, 2);

            AddUntilStep("repeated after clean passes", () => layouts.Count, () => Is.GreaterThanOrEqualTo(5));
            AddAssert("only the mistakes were shown", () => marked.Order(), () => Is.EqualTo(new[] { 1, 2 }));
        }

        /// <summary>
        /// Without it nothing moves.
        /// </summary>
        [Test]
        public void TestNothingMovesWithoutIt()
        {
            play("osu", new Mod[] { new OsuModRewindOnMiss() }, 2);

            AddUntilStep("rewound twice", () => layouts.Count, () => Is.EqualTo(3));
            AddAssert("all the same", () => layouts.All(l => l.SequenceEqual(layouts[0])));
            AddAssert("so the way back shows it all", () => seenGoingBack, () => Is.SupersetOf(new[] { "the mark" }));
            AddAssert("and the notes", () => notesShownWhenMoved, () => Has.Count.EqualTo(2).And.All.EqualTo(1));
        }

        private static Mod rewindFor(string mode) => mode switch
        {
            "osu" => new OsuModRewindOnMiss(),
            "mania" => new ManiaModRewindOnMiss(),
            "taiko" => new TaikoModRewindOnMiss(),
            _ => new CatchModRewindOnMiss(),
        };

        private static Mod randomFor(string mode) => mode switch
        {
            "osu" => new OsuModRewindRandom(),
            "mania" => new ManiaModRewindRandom(),
            "taiko" => new TaikoModRewindRandom(),
            _ => new CatchModRewindRandom(),
        };

        private static object placeOf(HitObject note) => note switch
        {
            Slider slider => (slider.Position, slider.EndPosition),
            OsuHitObject circle => circle.Position,
            ManiaHitObject inColumn => inColumn.Column,
            Hit hit => hit.Type,
            CatchHitObject fruit => fruit.EffectiveX,
            _ => throw new ArgumentOutOfRangeException(nameof(note)),
        };

        private HitObject[] notes => Player.GameplayState.Beatmap.HitObjects.OrderBy(o => o.StartTime).ToArray();

        /// <summary>
        /// Plays a map, hitting every note where it is, but one of them wrong the first few times.
        /// </summary>
        private void play(string mode, Mod[] mods, int misses, bool otherWays = false)
        {
            AddStep($"play {mode}", () =>
            {
                done.Clear();
                layouts.Clear();
                marked.Clear();
                marks.Clear();
                seenGoingBack.Clear();
                notesShownWhenMoved.Clear();
                notesShownGoingBack = null;
                ringOff = 0;
                ringShown.Clear();
                missedAt.Clear();
                last = furthest = double.NegativeInfinity;
                back = false;
                signsSeen.Clear();
                marksSeen = 0;
                onNothing.Clear();

                playing = mode switch
                {
                    "osu" => new OsuRuleset(),
                    "mania" => new ManiaRuleset(),
                    "taiko" => new TaikoRuleset(),
                    _ => new CatchRuleset(),
                };

                var objects = Enumerable.Range(0, count).Select(i => noteFor(mode, i, 1000 + 500 * i)).ToList();

                // The same finger is only needed again as soon as somewhere else in the map.
                if (mode == "mania" && otherWays)
                {
                    objects[1] = new HoldNote { StartTime = objects[1].StartTime, Duration = 250, Column = 3 };
                    objects[2] = new Note { StartTime = objects[2].StartTime, Column = 3 };
                }

                map = mode == "mania"
                    ? new ManiaBeatmap(new StageDefinition(7)) { HitObjects = objects.Cast<ManiaHitObject>().ToList() }
                    : new Beatmap { HitObjects = objects };

                map.Difficulty = new BeatmapDifficulty { OverallDifficulty = 0, CircleSize = mode == "mania" ? 7 : 4, ApproachRate = 5, SliderMultiplier = 1 };
                map.BeatmapInfo.Ruleset = playing.RulesetInfo;

                if (getsFaster)
                    map.ControlPointInfo.Add(1000 + 500 * (missed - 1), new EffectControlPoint { ScrollSpeed = 2 });

                // Half of the places get other ways into the missed note, by what map they're in.
                map.BeatmapInfo.MD5Hash = Enumerable.Range(0, 100).Select(i => $"map {i}").First(m => ModRewindRandom.GetsOtherWays(m, 1000 + 500 * missed) == otherWays);

                LoadPlayer(mods);
            });

            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);

            AddStep("press as scripted", () =>
            {
                presses?.Cancel();
                var player = Player;
                layouts.Add(notes.Select(placeOf).ToArray());

                presses = Scheduler.AddDelayed(() =>
                {
                    if (Player != player)
                        return;

                    double now = Player.DrawableRuleset.FrameStableClock.CurrentTime;
                    look();

                    if (Player.GameplayClockContainer?.IsRunning == true)
                        frame(mode, now, misses);
                    // It goes back without the song running.
                    else if (now < last - 100 && markShown())
                    {
                        marked.Add(layouts.Count);
                        rememberMark(layouts.Count, notes.Select(placeOf).SequenceEqual(layouts[^1]) ? "going back" : "waiting");
                    }
                }, 0, true);
            });
        }

        private void look()
        {
            var ring = (Vector2?)ofOverlay("StartRingShown");

            if ((bool)ofOverlay("GoingBack")!)
            {
                notesShownGoingBack = Player.DrawableRuleset.Playfield.HitObjectContainer.Alpha;

                if (markShown())
                    seenGoingBack.Add("the mark");
                if (ring != null)
                    seenGoingBack.Add("the ring");

                return;
            }

            if (notesShownGoingBack is float shown)
                notesShownWhenMoved.Add(shown);

            notesShownGoingBack = null;

            // Not in the last test's player, which can still be there.
            if (getsFaster && layouts.Count > 0 && Player.DrawableRuleset.Playfield is ManiaPlayfield or TaikoPlayfield && Player.DrawableRuleset.Playfield.HitObjectContainer.Alpha == 1)
                lookForNotes();

            if (ring is not Vector2 at)
                return;

            ringShown.Add(notesShownWhenMoved.Count);
            ringOff = Math.Max(ringOff, notes.OfType<OsuHitObject>().Min(n => (Player.DrawableRuleset.Playfield.ToScreenSpace(n.StackedPosition) - at).Length));
        }

        /// <summary>
        /// Whether there's a note that can be seen, and wasn't played yet, at everything that's said about one.
        /// </summary>
        private void lookForNotes()
        {
            double now = Player.DrawableRuleset.FrameStableClock.CurrentTime;
            // It takes a frame to go once its note was hit.
            var there = Player.DrawableRuleset.Playfield.AllHitObjects.Where(d => d.HitObject is not IBarLine && (d.Judged ? now - d.Result.TimeAbsolute < 50 : d.Alpha > 0.5f && d.IsPresent)).ToArray();
            var lanes = Player.DrawableRuleset.Playfield is ManiaPlayfield mania
                ? mania.Stages[0].ScreenSpaceDrawQuad.AABBFloat
                : ((TaikoPlayfield)Player.DrawableRuleset.Playfield).HitObjectContainer.ScreenSpaceDrawQuad.AABBFloat;

            if (ofOverlay("LeadUpShown") is ValueTuple<Vector2[], (Vector2 dot, string text)[], string> lead)
            {
                foreach (var (dot, text) in lead.Item2)
                {
                    if (lanes.Contains(dot))
                    {
                        signsSeen.Add($"{layouts.Count} {text}");
                        check(dot, $"\"{text}\"");
                    }
                }
            }

            if (ofOverlay("MissMarkShown") is (Vector2 _, Vector2 ring, float _) && lanes.Contains(ring) && markFullyShown())
            {
                marksSeen++;

                // It fades out then. It's only wrong if it stays.
                float alpha = markAlpha();
                looksAtNothing = nearestTo(ring) > 120 && alpha >= lastMarkAlpha ? looksAtNothing + 1 : 0;
                lastMarkAlpha = alpha;

                if (looksAtNothing >= 3)
                    check(ring, "the mark");
            }

            float nearestTo(Vector2 place) => there.Select(d => distance(d, place)).DefaultIfEmpty(float.PositiveInfinity).Min();

            void check(Vector2 place, string what)
            {
                float off = nearestTo(place);

                // As far as it can be from its note when that's hit late, at this speed.
                if (off > 120)
                    onNothing.Add($"{what} at {now:0}, {(Player.GameplayClockContainer.IsRunning ? "playing" : "waiting")}, {off:0} from a note, {place}, notes {string.Join(" ", there.Select(d => $"{d.HitObject.StartTime:0}{(d.Judged ? "j" : "")}@{d.ScreenSpaceDrawQuad.AABBFloat.Centre.X:0},{d.ScreenSpaceDrawQuad.AABBFloat.Bottom:0}"))}");
            }

            float distance(DrawableHitObject d, Vector2 place)
            {
                var quad = d.ScreenSpaceDrawQuad.AABBFloat;
                // A long one has a sign where it's let go of, too.
                float along = Math.Min(Math.Abs(quad.Bottom - place.Y), d.HitObject is HoldNote ? Math.Abs(quad.Top - place.Y) : float.PositiveInfinity);
                return d.HitObject is ManiaHitObject ? along + Math.Max(0, Math.Abs(quad.Centre.X - place.X) - quad.Width / 2) : Math.Abs(quad.Centre.X - place.X);
            }
        }

        private int looksAtNothing;
        private float lastMarkAlpha;

        private float markAlpha() => Player.ChildrenOfType<Container>().FirstOrDefault(d => d.GetType().Name == "MissMarkDisplay")?.Alpha ?? 0;

        private bool markFullyShown() => markAlpha() > 0.95f;

        private static HitObject noteFor(string mode, int index, double time)
        {
            switch (mode)
            {
                case "osu":
                    Vector2 at = new Vector2(index % 2 == 0 ? 120 : 300, 60 + 70 * (index / 2 % 4));

                    return index == 6
                        ? new Slider { StartTime = time, Position = at, Path = new SliderPath(PathType.LINEAR, new[] { Vector2.Zero, new Vector2(20, 0) }) }
                        : new HitCircle { StartTime = time, Position = at };

                case "mania":
                    return index == 6 ? new HoldNote { StartTime = time, Duration = 200, Column = 3 } : new Note { StartTime = time, Column = index * 3 % 7 };

                case "taiko":
                    return new Hit { StartTime = time, Type = index % 3 == 0 ? HitType.Rim : HitType.Centre };

                default:
                    return new Fruit { StartTime = time, X = 100 + 80 * (index * 2 % 5) };
            }
        }

        private void frame(string mode, double t, int misses)
        {
            // It goes back in many small steps, and by more than any single frame could.
            if (t < last - 0.001)
            {
                if (!back && furthest - t > 100)
                {
                    back = true;
                    release();
                }
            }
            else if (t > last && back)
            {
                // On its way again, with everything where it's going to be.
                back = false;
                furthest = t;
                done.RemoveWhere(o => o.StartTime > t);
                layouts.Add(notes.Select(placeOf).ToArray());
            }

            // Until its note is there.
            if (!back && layouts.Count > 1 && t < notes[missed].StartTime - 20 && markShown())
                rememberMark(layouts.Count - 1, "playing");

            last = t;
            furthest = Math.Max(furthest, t);

            if (back)
                return;

            int tried = layouts.Count - 1;
            var next = notes.FirstOrDefault(o => o.GetEndTime() >= t - 150 && !(done.Contains(o) && o.GetEndTime() <= t));

            if (next == null)
            {
                if (t >= heldUntil)
                    release();

                return;
            }

            bool wrong = Array.IndexOf(notes, next) == missed && tried < misses;

            switch (next)
            {
                case OsuHitObject note:
                    Vector2 at = note.StackedPosition + (note is Slider slider && t > slider.StartTime ? slider.CurvePositionAt(Math.Min(1, (t - slider.StartTime) / slider.Duration)) : Vector2.Zero);

                    // Short of it, and a bit to the side.
                    if (wrong)
                    {
                        Vector2 way = Vector2.Normalize(note.StackedPosition - ((OsuHitObject)notes[missed - 1]).StackedEndPosition);
                        at += (way * -1.3f + way.PerpendicularLeft * 0.9f) * (float)note.Radius;

                        Vector2 off = Player.DrawableRuleset.Playfield.ToScreenSpace(at) - Player.DrawableRuleset.Playfield.ToScreenSpace(note.StackedPosition);
                        missedAt[layouts.Count] = (Vector2.Dot(off, way), Vector2.Dot(off, way.PerpendicularLeft));
                    }

                    InputManager.MoveMouseTo(Player.DrawableRuleset.Playfield.ToScreenSpace(at));
                    press(next, t, Key.Z);
                    break;

                case ManiaHitObject note:
                    int column = wrong ? (note.Column + 1) % 7 : note.Column;
                    press(next, t, keyOf(new ManiaRuleset().GetDefaultKeyBindings(((ManiaPlayfield)Player.DrawableRuleset.Playfield).TotalColumns), ManiaAction.Key1 + column));
                    break;

                case Hit note:
                    press(next, t, keyOf(new TaikoRuleset().GetDefaultKeyBindings(), note.Type == HitType.Rim != wrong ? TaikoAction.LeftRim : TaikoAction.LeftCentre));
                    break;

                case CatchHitObject note:
                    Player.ChildrenOfType<CatcherArea>().Single().SetCatcherPosition(note.EffectiveX - (wrong ? 100 * Math.Sign(note.EffectiveX - ((CatchHitObject)notes[missed - 1]).EffectiveX) : 0));

                    if (t >= note.StartTime + 20)
                        done.Add(note);

                    break;
            }
        }

        private Key? held;
        private double heldUntil;

        /// <summary>
        /// How much before their time notes are pressed.
        /// </summary>
        private double early;

        private void press(HitObject note, double t, Key key)
        {
            if (t >= heldUntil)
                release();

            if (t < note.StartTime - early || !done.Add(note))
                return;

            release();
            InputManager.PressKey(key);
            held = key;
            heldUntil = note.GetEndTime() + 30;
        }

        private void release()
        {
            if (held is Key down)
                InputManager.ReleaseKey(down);

            held = null;
        }

        private static Key keyOf<T>(IEnumerable<KeyBinding> bindings, T action) where T : struct
            => (Key)bindings.First(b => EqualityComparer<T>.Default.Equals(b.GetAction<T>(), action)).KeyCombination.Keys.First();

        private static bool same(object a, object b) => EqualityComparer<object>.Default.Equals(a, b);

        private double[] pressTimes() => lastLine(PracticeLog.PRESSES_FILENAME, "presses")?["presses"]!.Select(p => (double)p[0]!).ToArray() ?? Array.Empty<double>();

        /// <summary>
        /// The line of one of the other files about the play that was started last.
        /// </summary>
        private JObject? lastLine(string file, string type)
        {
            try
            {
                string? id = readLines(PracticeLog.FILENAME).LastOrDefault(l => (string?)l["t"] == "play")?["id"]?.ToString();
                return readLines(file).LastOrDefault(l => (string?)l["t"] == type && (string?)l["id"] == id);
            }
            catch (IOException)
            {
                return null;
            }
        }

        private List<JObject> readLines(string file)
        {
            if (!LocalStorage.Exists(file))
                return new List<JObject>();

            using (var stream = LocalStorage.GetStream(file, FileAccess.Read, FileMode.Open))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToList();
        }

        private JObject[] movedLines()
        {
            try
            {
                using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                using (var reader = new StreamReader(stream))
                {
                    var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToList();
                    string? id = (string?)lines.LastOrDefault(l => (string?)l["t"] == "play")?["id"];
                    return lines.Where(l => (string?)l["id"] == id && (string?)l["t"] == "moved").ToArray();
                }
            }
            catch (IOException)
            {
                // Being written to right now.
                return Array.Empty<JObject>();
            }
        }

        private object? ofOverlay(string property)
        {
            var overlay = Player.ChildrenOfType<CompositeDrawable>().First(d => d.GetType().Name.StartsWith("RewindOverlay", StringComparison.Ordinal));
            return overlay.GetType().GetProperty(property)!.GetValue(overlay);
        }

        private bool markShown() => ofOverlay("MissMarksShown") is (double noteTime, Vector2 dot, Vector2 ring)[] { Length: > 0 };

        private void rememberMark(int rewind, string when)
        {
            if (ofOverlay("MissMarkShown") is not (Vector2 dot, Vector2 ring, float _))
                return;

            var note = notes[missed];
            var (place, before) = (onScreen(note), onScreen(notes[missed - 1]));

            // In lanes all of it is level with the note.
            bool lanes = note is ManiaHitObject or CatchHitObject;
            Vector2 way = note is ManiaHitObject ? -Vector2.UnitY : place == before ? Vector2.UnitX : Vector2.Normalize(place - before);
            float off = lanes ? Math.Abs(ring.X - place.X) : note is Hit ? 0 : (ring - place).Length;

            string? says = (((RectangleF at, string words)?)ofOverlay("MissWordsShown"))?.words ?? (marks.TryGetValue((rewind, when), out var known) ? known.says : null);
            marks[(rewind, when)] = (Vector2.Dot(dot - ring, way), Vector2.Dot(dot - ring, way.PerpendicularLeft), off, says);

            Vector2 onScreen(HitObject of) => of switch
            {
                OsuHitObject circle => Player.DrawableRuleset.Playfield.ToScreenSpace(circle.StackedEndPosition),
                ManiaHitObject inColumn => ((ManiaPlayfield)Player.DrawableRuleset.Playfield).Stages[0].Columns[inColumn.Column].ScreenSpaceDrawQuad.Centre,
                CatchHitObject fruit => new Vector2(Player.ChildrenOfType<CatcherArea>().Single().ToScreenSpace(new Vector2(fruit.EffectiveX, 0)).X, 0),
                _ => Vector2.Zero,
            };
        }
    }
}
