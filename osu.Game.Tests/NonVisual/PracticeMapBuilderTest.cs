// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using osu.Framework.Utils;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.ControlPoints;
using osu.Game.Beatmaps.Formats;
using osu.Game.IO;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mania.Objects;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Taiko;
using osu.Game.Rulesets.Taiko.Objects;
using osu.Game.Tests.Resources;

namespace osu.Game.Tests.NonVisual
{
    /// <summary>
    /// A part of a map should play just like it does in its own map.
    /// </summary>
    [TestFixture]
    public class PracticeMapBuilderTest
    {
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void TestPartsPlayLikeInTheirOwnMaps(int rulesetId)
        {
            var ruleset = RulesetFor(rulesetId);

            var first = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            var second = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));

            // Another map altogether: all settings and the rhythm are others.
            second.Difficulty.CircleSize = 6;
            second.Difficulty.ApproachRate = 6;
            second.Difficulty.OverallDifficulty = 3;
            second.Difficulty.SliderMultiplier = 1.1;
            second.Difficulty.SliderTickRate = 2;

            foreach (var point in second.ControlPointInfo.TimingPoints)
                point.BeatLength *= 1.2;

            var maps = new Dictionary<string, IBeatmap> { ["a"] = first, ["b"] = second };

            double[] starts = first.HitObjects.Select(o => o.StartTime).ToArray();

            var spots = new[] { spot("a", 40), spot("b", 100), spot("a", 200), spot("b", 300) };

            var different = Differences(spots, hash => maps[hash], ruleset);
            Assert.That(different, Is.Empty, string.Join('\n', different.Take(20)));

            PracticeSpots.Spot spot(string map, int note) => new PracticeSpots.Spot(map, starts[note], starts[note + 15], default);
        }

        /// <summary>
        /// One map can have parts for every mode, one after another. Each of them plays just like it does in its own map, and nothing of another mode is there at the same time.
        /// </summary>
        /// <summary>
        /// The mania Practice map has a map for each key layout and stays a mania map (2026-12-19: "i want just 1 map that switches when a section its finished
        /// to the key layout of the section").
        /// </summary>
        [Test]
        public void TestManiaPartsOfEveryKeyLayoutInOneManiaMap()
        {
            var mania = new ManiaRuleset().RulesetInfo;
            var read = saved(osu.Game.Tests.Visual.Gameplay.TestSceneManiaKeyLayoutsPlayer.LayoutsMap(mania, new[] { 7, 4, 7 }));

            Assert.That(read.BeatmapInfo.Ruleset.OnlineID, Is.EqualTo(3), "listed under mania");
            Assert.That(read.ModeBeatmaps.Select(m => m.Difficulty.CircleSize), Is.EqualTo(new[] { 4f, 7f }));
            Assert.That(AllModesRuleset.KeysOf(read), Is.EqualTo(new[] { "mania4K", "mania7K" }), "each key layout has a record of its own");
            Assert.That(DrawableAllModesRuleset.NamesOf(read), Is.EqualTo(new[] { "4K", "7K" }));
            Assert.That(read.PracticeParts.Select(p => p.Map), Is.EqualTo(new[] { "map7", "map4", "map7" }), "in the order they were given");

            var layouts = read.ModeBeatmaps.Select(m => (ManiaBeatmap)new FlatWorkingBeatmap(m).GetPlayableBeatmap(mania)).ToList();
            Assert.That(layouts.Select(l => l.TotalColumns), Is.EqualTo(new[] { 4, 7 }));
            Assert.That(layouts.Select(l => l.PracticeParts.Count), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(layouts.SelectMany(l => l.HitObjects).Select(h => h.Column).Max(), Is.EqualTo(6));

            var whole = (ManiaBeatmap)new FlatWorkingBeatmap(read).GetPlayableBeatmap(mania);
            Assert.That(whole.TotalColumns, Is.EqualTo(7), "as many keys as the most");
            Assert.That(whole.HitObjects.Select(h => h.StartTime), Is.EqualTo(layouts.SelectMany(l => l.HitObjects).Select(h => h.StartTime).Distinct().Order()), "a note wherever there's one");
        }

        /// <summary>
        /// With only one key layout of mania in the map of every mode, mania still says its keys when it takes over.
        /// </summary>
        [Test]
        public void TestManiaSaysItsKeysInTheMapOfEveryMode()
        {
            var map = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();
            var mania = new ManiaRuleset().RulesetInfo;
            var osu = new OsuRuleset();

            var sources = new[]
            {
                (new PracticeMapBuilder.Source(new PracticeSpots.Spot("a", starts[40], starts[48], default), playable(map, osu)), osu.RulesetInfo),
                (new PracticeMapBuilder.Source(new PracticeSpots.Spot("a", starts[100], starts[108], default), new FlatWorkingBeatmap(map).GetPlayableBeatmap(mania, new Mod[] { new ManiaModKey7() })), mania),
            };

            var read = saved(PracticeMapBuilder.BuildAllModes(sources, new RulesetInfo("all", "all the gamemodes", "all", -1)).beatmap);

            Assert.That(DrawableAllModesRuleset.NamesOf(read), Is.EqualTo(new[] { "osu!", "osu!mania 7K" }));
        }

        /// <summary>
        /// The map of every mode has every key layout of mania, as modes of their own.
        /// </summary>
        [Test]
        public void TestEveryModesMapHasEachKeyLayout()
        {
            var map = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();
            var mania = new ManiaRuleset().RulesetInfo;
            var osu = new OsuRuleset();

            var sources = new[]
            {
                (new PracticeMapBuilder.Source(new PracticeSpots.Spot("a", starts[40], starts[48], default), playable(map, osu)), osu.RulesetInfo),
                (new PracticeMapBuilder.Source(new PracticeSpots.Spot("a", starts[100], starts[108], default), new FlatWorkingBeatmap(map).GetPlayableBeatmap(mania, new Mod[] { new ManiaModKey7() })), mania),
                (new PracticeMapBuilder.Source(new PracticeSpots.Spot("a", starts[160], starts[168], default), new FlatWorkingBeatmap(map).GetPlayableBeatmap(mania, new Mod[] { new ManiaModKey4() })), mania),
            };

            var read = saved(PracticeMapBuilder.BuildAllModes(sources, new RulesetInfo("all", "all the gamemodes", "all", -1)).beatmap);

            Assert.That(read.BeatmapInfo.Ruleset.OnlineID, Is.Not.EqualTo(3), "not listed under mania");
            Assert.That(AllModesRuleset.KeysOf(read), Is.EqualTo(new[] { "osu", "mania4K", "mania7K" }));
            Assert.That(DrawableAllModesRuleset.NamesOf(read), Is.EqualTo(new[] { "osu!", "osu!mania 4K", "osu!mania 7K" }));
        }

        [Test]
        public void TestPartsOfAllModesInOneMap()
        {
            var map = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();

            // Taiko twice, and no two of them at the same place of the map.
            int[] modes = { 0, 1, 3, 2, 1 };
            var spots = modes.Select((mode, i) => (mode, spot: new PracticeSpots.Spot("a", starts[40 + i * 60], starts[40 + i * 60 + 15], default))).ToList();

            var sources = spots.Select(s => (new PracticeMapBuilder.Source(s.spot, playable(map, RulesetFor(s.mode))), RulesetFor(s.mode).RulesetInfo)).ToList();
            var (built, clips, length) = PracticeMapBuilder.BuildAllModes(sources, new RulesetInfo("all", "all the gamemodes", "all", -1));
            var read = saved(built);

            Assert.That(read.ModeBeatmaps.Select(m => m.BeatmapInfo.Ruleset.OnlineID), Is.EqualTo(new[] { 0, 1, 2, 3 }));
            Assert.That(read.PracticeParts.Select(p => p.Start), Is.EqualTo(spots.Select(s => s.spot.Start).ToArray()).Within(1), "in the order they were given");
            Assert.That(read.HitObjects, Has.Count.GreaterThanOrEqualTo(5 * 15));
            Assert.That(clips, Has.Count.EqualTo(5));
            Assert.That(clips.Zip(clips.Skip(1), (a, b) => b.At - (a.At + a.To - a.From)), Is.All.GreaterThanOrEqualTo(0), "no music at the same time");

            var times = new List<(double start, double end)>();
            var musicEnds = new List<double>();

            foreach (var mode in read.ModeBeatmaps)
            {
                var ruleset = RulesetFor(mode.BeatmapInfo.Ruleset.OnlineID);
                var practice = playable(mode, ruleset);

                var different = differences(practice, spots.Where(s => s.mode == ruleset.RulesetInfo.OnlineID).Select(s => s.spot).ToList(), _ => map, ruleset);
                Assert.That(different, Is.Empty, $"{ruleset.ShortName}: {string.Join('\n', different.Take(10))}");

                musicEnds.AddRange(practice.PracticeParts.Select(p => PracticeMapBuilder.EndOfMusic(practice, p)));
                times.AddRange(practice.PracticeParts.Select(p => practice.HitObjects.Where(o => p.Contains(o.StartTime)).ToList()).Select(o => (o[0].StartTime, o.Max(h => h.GetEndTime()))));
            }

            Assert.That(musicEnds.Order(), Is.EqualTo(clips.Select(c => c.At + c.To - c.From)).Within(2), "each mode knows when the music of its parts is over");

            times.Sort();
            Assert.That(times, Has.Count.EqualTo(5));
            Assert.That(times.Zip(times.Skip(1), (a, b) => b.start - a.end), Is.All.GreaterThan(500));
            Assert.That(length, Is.GreaterThan(times[^1].end));
        }

        /// <summary>
        /// With the mod Random, what the player missed is where that had put the notes.
        /// </summary>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(3)]
        public void TestRandomPartsKeepTheirPlacement(int rulesetId)
        {
            var ruleset = RulesetFor(rulesetId);
            var map = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();

            var spots = new[]
            {
                new PracticeSpots.Spot("a", starts[40], starts[70], default, Random: new RandomPlacement("a", "{\"seed\":1480379812}")),
                new PracticeSpots.Spot("a", starts[100], starts[130], default),
                new PracticeSpots.Spot("a", starts[200], starts[230], default, Random: new RandomPlacement("a", rulesetId == 0 ? "{\"seed\":5,\"angle_sharpness\":2.5}" : "{\"seed\":5}")),
            };

            var different = Differences(spots, _ => map, ruleset);
            Assert.That(different, Is.Empty, string.Join('\n', different.Take(20)));

            // Compared with the map as it was made, only the second one is the same.
            var plain = playable(map, ruleset);
            var practice = playable(saved(build(spots, map, ruleset)), ruleset);

            Assert.That(practice.PracticeParts.Select(p => p.Random), Is.EqualTo(spots.Select(s => s.Random)));
            Assert.That(practice.PracticeParts.Select(p => placesOf(practice, p.At, p.End + p.Shift).SequenceEqual(placesOf(plain, p.Start, p.End))), Is.EqualTo(new[] { false, true, false }));

            // The player may have the mod on here too.
            var random = new RandomPlacement("practice", "{\"seed\":77}").ToMod(ruleset);
            var shuffled = new FlatWorkingBeatmap(saved(build(spots, map, ruleset))).GetPlayableBeatmap(ruleset.RulesetInfo, new[] { random });

            Assert.That(practice.PracticeParts.Select(p => placesOf(practice, p.At, p.End + p.Shift).SequenceEqual(placesOf(shuffled, p.At, p.End + p.Shift))), Is.EqualTo(new[] { true, false, true }));
            Assert.That(shuffled.HitObjects.Select(o => o.StartTime), Is.EqualTo(practice.HitObjects.Select(o => o.StartTime)));
        }

        private static IBeatmap build(IEnumerable<PracticeSpots.Spot> spots, IBeatmap map, Ruleset ruleset)
            => PracticeMapBuilder.Build(spots.Select(s => new PracticeMapBuilder.Source(s, playable(map, ruleset, s.Random))).ToList(), ruleset.RulesetInfo).beatmap;

        /// <summary>
        /// Where the notes of a part are: their position, column or colour.
        /// </summary>
        private static IEnumerable<string> placesOf(IBeatmap beatmap, double start, double end)
            => beatmap.HitObjects.Where(o => o.StartTime >= start - 1 && o.StartTime <= end + 1).OrderBy(o => o.StartTime).ThenBy(o => (o as ManiaHitObject)?.Column).Select(o => o switch
            {
                OsuHitObject p => $"{p.X:N0} {p.Y:N0} {p.EndPosition.X:N0} {p.EndPosition.Y:N0}",
                ManiaHitObject m => $"{m.Column}",
                Hit h => $"{h.Type}",
                _ => string.Empty,
            });

        [Test]
        public void TestMusicAndNotesAreTogether()
        {
            var map = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();
            var ruleset = new OsuRuleset();

            var sources = new[] { 40, 200 }.Select(n => new PracticeMapBuilder.Source(new PracticeSpots.Spot("a", starts[n], starts[n + 10], default), playable(map, ruleset), 20)).ToList();
            var (beatmap, clips, length) = PracticeMapBuilder.Build(sources, ruleset.RulesetInfo);

            double at = 0;

            foreach (var (clip, part) in clips.Zip(beatmap.PracticeParts))
            {
                // What the player set for a map moves its notes to another time of the song.
                Assert.That(clip.At - clip.From, Is.EqualTo(part.Shift + 20).Within(0.001));

                Assert.That(clip.At, Is.GreaterThanOrEqualTo(at));
                Assert.That(part.At - clip.At, Is.GreaterThan(((OsuHitObject)beatmap.HitObjects.First(o => o.StartTime == part.At)).TimePreempt));
                at = clip.At + clip.To - clip.From;
                Assert.That(at, Is.GreaterThan(part.End + part.Shift));
                Assert.That(PracticeMapBuilder.EndOfMusic(beatmap, part), Is.EqualTo(at).Within(1));
            }

            Assert.That(length, Is.EqualTo(at).Within(1));
        }

        /// <summary>
        /// With a count-in of two beats a part's music starts two beats before its first note, or as long before as that note takes to come into sight; the parts are closer
        /// together, and each knows its count-in, also after being saved.
        /// </summary>
        [Test]
        public void TestShortCountIn()
        {
            var map = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();
            var ruleset = new OsuRuleset();

            (Beatmap beatmap, IReadOnlyList<PracticeMapBuilder.Clip> clips, double length) build(int? countIn)
                => PracticeMapBuilder.Build(new[] { 40, 200, 400 }.Select(n => new PracticeMapBuilder.Source(new PracticeSpots.Spot("a", starts[n], starts[n + 10], default), playable(map, ruleset), 0, countIn)).ToList(),
                    ruleset.RulesetInfo);

            var (measure, measureClips, measureLength) = build(null);
            var (shorter, shorterClips, shorterLength) = build(PracticeSpots.SHORT_COUNT_IN);

            Assert.That(measure.PracticeParts.Select(p => p.CountIn), Has.All.Null);
            Assert.That(shorterLength, Is.LessThan(measureLength - 1000));

            foreach (var (clip, part) in shorterClips.Zip(shorter.PracticeParts))
            {
                var first = (OsuHitObject)shorter.HitObjects.First(o => o.StartTime == part.At);
                double beat = shorter.ControlPointInfo.TimingPointAt(part.At).BeatLength;
                double lead = part.At - clip.At;

                Assert.That(lead, Is.GreaterThanOrEqualTo(first.TimePreempt));
                Assert.That(lead, Is.LessThan(Math.Max(first.TimePreempt, 2 * beat) + 2 * beat));
                Assert.That(part.CountIn, Is.EqualTo((int)Math.Round(lead / beat)));
                Assert.That(clip.FadeIn, Is.LessThanOrEqualTo(beat + 0.001));

                var saved = PracticePart.Decode(part.Encode());
                Assert.That(saved.CountIn, Is.EqualTo(part.CountIn));
            }

            Assert.That(shorter.PracticeParts.Select(p => p.CountIn), Has.All.LessThan(4));
        }

        /// <summary>
        /// Parts saved before the count-in was kept still open, with or without the placement of the mod Random, and new ones keep both.
        /// </summary>
        [Test]
        public void TestPartsSavedBeforeTheCountIn()
        {
            const string settings = "{\"seed\":8,\"angle_sharpness\":2.5}";
            var random = new RandomPlacement("0123456789abcdef0123456789abcdef", settings);

            var old = PracticePart.Decode("a,100,900,5000,5,4,8,9,1.4,1,1234," + random.Map + "," + settings);
            Assert.That(old.Chosen, Is.EqualTo("1234"));
            Assert.That(old.Random, Is.EqualTo(random));
            Assert.That(old.CountIn, Is.Null);

            var oldPlain = PracticePart.Decode("a,100,900,5000,5,4,8,9,1.4,1,");
            Assert.That(oldPlain.Chosen, Is.Null);
            Assert.That(oldPlain.Random, Is.Null);
            Assert.That(oldPlain.CountIn, Is.Null);

            foreach (var part in new[]
                     {
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), "1234", random, 2),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), null, random),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), null, null, 3),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty()),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), "1234", random, 2, 0.734, true),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), null, random, null, 0.5),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), null, null, null, null, true),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), "1234", random, 2, 0.734, true, 0.183),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), null, null, null, null, true, 0.25),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), "1234", random, 2, 0.734, Accuracy: 0.35),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), "1234", random, 2, 0.734, Accuracy: 0.35, AccurateAfterMiss: true),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), "1234", random, 2, 0.734, AccurateAfterMiss: false),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Timing: true, Accuracy: 0.05),
                         new PracticePart("a", 100, 900, 5000, new BeatmapDifficulty(), Foundation: true),
                     })
            {
                var saved = PracticePart.Decode(part.Encode());
                Assert.That((saved.Chosen, saved.Random, saved.CountIn, saved.Predicted, saved.Timing, saved.UsualNotBest, saved.Foundation, (saved.Accuracy, saved.AccurateAfterMiss)),
                    Is.EqualTo((part.Chosen, part.Random, part.CountIn, part.Predicted, part.Timing, part.UsualNotBest, part.Foundation, (part.Accuracy, part.AccurateAfterMiss))));
            }
        }

        [Test]
        public void TestNeighboursAreFromOtherMaps()
        {
            var spots = new[] { "a", "a", "a", "b", "b", "c" }.Select((m, i) => new PracticeSpots.Spot(m, i * 1000, i * 1000 + 500, default)).ToList();

            var arranged = PracticeMapBuilder.Arrange(spots);

            Assert.That(arranged, Is.EquivalentTo(spots));
            Assert.That(arranged.Zip(arranged.Skip(1), (a, b) => a.Map == b.Map), Has.None.True);
        }

        [Test]
        public void TestLongestAgoComesFirst()
        {
            var day = new DateTime(2026, 1, 1);
            var spots = new[] { 3, 1, 2 }.Select(d => new PracticeSpots.Spot(d.ToString(), 0, 500, day.AddDays(d))).ToList();

            Assert.That(PracticeMapBuilder.Arrange(spots).Select(s => s.Map), Is.EqualTo(new[] { "1", "2", "3" }));
        }

        [Test]
        public void TestDifficultyModsChangeEveryPart()
        {
            var map = decode(TestResources.OpenResource("Soleily - Renatus (Gamu) [Insane].osu"));
            double[] starts = map.HitObjects.Select(o => o.StartTime).ToArray();
            var ruleset = new OsuRuleset();

            var (built, _, _) = PracticeMapBuilder.Build(new[] { new PracticeMapBuilder.Source(new PracticeSpots.Spot("a", starts[40], starts[50], default), playable(map, ruleset)) }, ruleset.RulesetInfo);
            var working = new FlatWorkingBeatmap(saved(built));

            var usual = (OsuHitObject)working.GetPlayableBeatmap(ruleset.RulesetInfo).HitObjects[0];
            var easy = (OsuHitObject)working.GetPlayableBeatmap(ruleset.RulesetInfo, new[] { ruleset.CreateModFromAcronym("EZ")! }).HitObjects[0];
            var again = (OsuHitObject)working.GetPlayableBeatmap(ruleset.RulesetInfo).HitObjects[0];

            Assert.That(easy.TimePreempt, Is.GreaterThan(usual.TimePreempt));
            Assert.That(easy.Scale, Is.GreaterThan(usual.Scale));
            Assert.That(again.TimePreempt, Is.EqualTo(usual.TimePreempt));
        }

        internal static Ruleset RulesetFor(int id) => id switch { 1 => new TaikoRuleset(), 2 => new CatchRuleset(), 3 => new ManiaRuleset(), _ => new OsuRuleset() };

        private static Beatmap decode(Stream stream)
        {
            using var reader = new LineBufferedReader(stream);
            return osu.Game.Beatmaps.Formats.Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
        }

        private static Beatmap saved(IBeatmap beatmap)
        {
            var stream = new MemoryStream();

            using (var writer = new StreamWriter(stream, Encoding.UTF8, 1024, true))
                new LegacyBeatmapEncoder(beatmap, null, null).Encode(writer);

            stream.Seek(0, SeekOrigin.Begin);
            return decode(stream);
        }

        private static IBeatmap playable(IBeatmap beatmap, Ruleset ruleset, RandomPlacement? random = null)
            => new FlatWorkingBeatmap(beatmap).GetPlayableBeatmap(ruleset.RulesetInfo, random == null ? Array.Empty<Mod>() : new[] { random.ToMod(ruleset) });

        /// <summary>
        /// Puts parts together, saves them as a file, and compares every note with the map it's from.
        /// </summary>
        internal static List<string> Differences(IReadOnlyList<PracticeSpots.Spot> spots, Func<string, IBeatmap> open, Ruleset ruleset)
        {
            var sources = spots.Select(s => new PracticeMapBuilder.Source(s, playable(open(s.Map), ruleset, s.Random))).ToList();
            var (built, _, _) = PracticeMapBuilder.Build(sources, ruleset.RulesetInfo);
            return differences(playable(saved(built), ruleset), spots, open, ruleset);
        }

        private static List<string> differences(IBeatmap practice, IReadOnlyList<PracticeSpots.Spot> spots, Func<string, IBeatmap> open, Ruleset ruleset)
        {
            var result = new List<string>();
            double usualBeat = practice.GetMostCommonBeatLength();

            if (practice.PracticeParts.Count != spots.Count)
                result.Add($"{practice.PracticeParts.Count} parts of {spots.Count}");

            foreach (var part in practice.PracticeParts)
            {
                var original = playable(open(part.Map), ruleset, part.Random);
                var there = original.HitObjects.Where(o => o.StartTime >= part.Start - 1 && o.StartTime <= part.End + 1).OrderBy(o => o.StartTime).ThenBy(sortOf).ToList();
                var here = practice.HitObjects.Where(o => part.Contains(o.StartTime)).OrderBy(o => o.StartTime).ThenBy(sortOf).ToList();

                if (there.Count != here.Count)
                {
                    result.Add($"{part.Map} {part.Start}: {here.Count} notes, not {there.Count}");
                    continue;
                }

                foreach (var (a, b) in there.Zip(here))
                {
                    compare("type", a.GetType().Name, b.GetType().Name);
                    near("start", a.StartTime + part.Shift, b.StartTime, 1);
                    near("end", a.GetEndTime() + part.Shift, b.GetEndTime(), 2);
                    near("hit window", a.HitWindows.WindowFor(HitResult.Great), b.HitWindows.WindowFor(HitResult.Great), 0.01);
                    compare("parts", a.NestedHitObjects.Count, b.NestedHitObjects.Count);
                    compare("sounds", string.Join(' ', a.Samples.Select(s => s.Name).Order()), string.Join(' ', b.Samples.Select(s => s.Name).Order()));

                    if (a is IHasTimePreempt x && b is IHasTimePreempt y)
                        near("preempt", x.TimePreempt, y.TimePreempt, 0.1);

                    switch (a, b)
                    {
                        case (OsuHitObject o, OsuHitObject p):
                            near("x", o.X, p.X, 1);
                            near("y", o.Y, p.Y, 1);
                            near("end x", o.EndPosition.X, p.EndPosition.X, 1);
                            near("end y", o.EndPosition.Y, p.EndPosition.Y, 1);
                            near("scale", o.Scale, p.Scale, 0.001);
                            break;

                        case (CatchHitObject o, CatchHitObject p):
                            near("x", o.OriginalX, p.OriginalX, 1);
                            break;

                        case (ManiaHitObject o, ManiaHitObject p):
                            compare("column", o.Column, p.Column);
                            break;
                    }

                    if (ruleset.RulesetInfo.OnlineID is 1 or 3)
                        near("scrolling", scrolling(original, a.StartTime, original.GetMostCommonBeatLength()), scrolling(practice, b.StartTime, usualBeat), 0.02);

                    void compare<T>(string what, T before, T after)
                    {
                        if (!EqualityComparer<T>.Default.Equals(before, after))
                            result.Add($"{part.Map} {a.StartTime:N0} {a.GetType().Name} {what}: {after}, not {before}");
                    }

                    void near(string what, double before, double after, double within)
                    {
                        if (what == "scrolling" ? Math.Abs(after / before - 1) > within : !Precision.AlmostEquals(before, after, within))
                            result.Add($"{part.Map} {a.StartTime:N0} {a.GetType().Name} {what}: {after:N3}, not {before:N3}");
                    }
                }
            }

            return result;

            static double sortOf(HitObject o) => o is ManiaHitObject m ? m.Column : o is IHasXPosition x ? x.X : 0;

            double scrolling(IBeatmap map, double time, double usual)
            {
                double scroll = map.ControlPointInfo.EffectPointAt(time).ScrollSpeed / map.ControlPointInfo.TimingPointAt(time).BeatLength;

                // As in the drawable rulesets: mania goes by the map's most common rhythm, and doesn't use the speeds of maps made for others.
                if (ruleset.RulesetInfo.OnlineID == 3)
                    return (map.BeatmapInfo.Ruleset.OnlineID == 3 ? scroll : 1 / map.ControlPointInfo.TimingPointAt(time).BeatLength) * usual;

                return scroll * map.Difficulty.SliderMultiplier;
            }
        }
    }
}
