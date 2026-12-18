// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Humanizer;
using Newtonsoft.Json.Linq;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Development;
using osu.Framework.Extensions;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Formats;
using osu.Game.Extensions;
using osu.Game.Models;
using osu.Game.Rulesets;
using osu.Game.Rulesets.AllModes;
using osu.Game.Rulesets.Mods;
using osu.Game.Screens.Play;

namespace osu.Game.Database
{
    /// <summary>
    /// Keeps the Practice map: a map for each ruleset, made of the parts of other maps that the player fails at, with their music. It's there from the first start on, empty.
    /// Parts get in once the player got stuck there or kept missing there, and leave once they're learnt, in the Practice map or where they're from (see <see cref="PracticeSpots"/>).
    /// </summary>
    public partial class PracticeMapUpdater : Component
    {
        public const string TITLE = "Practice";
        private const string author = "Rewind Trainer";

        /// <summary>
        /// Always the same one, to find it again.
        /// </summary>
        public static readonly Guid SET_ID = new Guid("7a6f7065-6e65-4d61-8000-5072616374ff");

        /// <summary>
        /// The least parts to add from a map the player may never have played, for a pattern they often miss.
        /// </summary>
        private const int least_for_pattern = 2;

        /// <summary>
        /// How many maps to look through for each part like that.
        /// </summary>
        private const int maps_to_look_through = 20;

        private const int usual_columns = 4;

        [Resolved]
        private RulesetStore rulesets { get; set; } = null!;

        [Resolved]
        private BeatmapManager beatmaps { get; set; } = null!;

        [Resolved]
        private IBeatmapUpdater beatmapUpdater { get; set; } = null!;

        [Resolved]
        private RealmAccess realm { get; set; } = null!;

        [Resolved]
        private Storage storage { get; set; } = null!;

        [Resolved]
        private ILocalUserPlayInfo? localUserPlayInfo { get; set; }

        [Resolved]
        private Bindable<WorkingBeatmap>? selected { get; set; }

        private readonly CancellationTokenSource disposed = new CancellationTokenSource();

        protected virtual bool RunsByItself => !DebugUtils.IsNUnitRunning;

        protected override void LoadComplete()
        {
            base.LoadComplete();

            if (!RunsByItself)
                return;

            Task.Factory.StartNew(() =>
            {
                // Whatever else the computer does is more important.
                Thread.CurrentThread.Priority = ThreadPriority.Lowest;

                long? seen = null;

                while (!disposed.IsCancellationRequested)
                {
                    try
                    {
                        waitWhilePlaying();

                        long length = recordLength();

                        if (length != seen)
                        {
                            seen = length;
                            Update();
                        }

                        Schedule(selectLatest);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (Exception e)
                    {
                        Logger.Log($"[practice] Couldn't update the Practice map: {e}");
                    }

                    disposed.Token.WaitHandle.WaitOne(2000);
                }
            }, TaskCreationOptions.LongRunning);
        }

        private long recordLength()
        {
            if (!storage.Exists(PracticeLog.FILENAME))
                return 0;

            using (var stream = storage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                return stream.Length;
        }

        /// <summary>
        /// Nothing may make the game stutter while it's being played.
        /// </summary>
        private void waitWhilePlaying()
        {
            disposed.Token.ThrowIfCancellationRequested();

            while (localUserPlayInfo != null && localUserPlayInfo.PlayingState.Value != LocalUserPlayingState.NotPlaying)
            {
                disposed.Token.WaitHandle.WaitOne(1000);
                disposed.Token.ThrowIfCancellationRequested();
            }
        }

        /// <summary>
        /// Makes the Practice map if there's none, and changes it if there's something new to learn, or something learnt.
        /// </summary>
        public void Update()
        {
            var set = currentSet();

            if (set == null)
            {
                create();
                set = currentSet();
            }

            removeReplaced();

            // Deleted by the player. It comes back with the next start, as there's no other way to get it.
            if (set == null || set.DeletePending)
                return;

            // They can't be opened without a file. Also checked later, in case the game was closed while making them.
            foreach (var difficulty in set.Beatmaps.Where(b => b.Hash.Length == 0))
                save(difficulty, new Beatmap { Difficulty = difficulty.Difficulty.Clone() });

            var record = PracticeHistory.AllLines(storage);

            var everyMode = new List<(RulesetInfo ruleset, List<PracticeSpots.Spot> hardest, double? length, Sources sources)>();

            foreach (var ruleset in rulesets.AvailableRulesets.Where(r => r.OnlineID is >= 0 and <= 3).OrderBy(r => r.OnlineID))
            {
                if (record.Any(l => l.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal) && l.Contains($"\"ruleset\":\"{ruleset.ShortName}\"", StringComparison.Ordinal)))
                    everyMode.Add(update(ruleset, record));
            }

            if (rulesets.GetRuleset(AllModesRuleset.SHORT_NAME) is RulesetInfo allModes && everyMode.Any(m => m.hardest.Count > 0))
                updateAllModes(allModes, everyMode);

            Schedule(selectLatest);
        }

        /// <summary>
        /// If it's selected while it changes, it would still be played as it was before.
        /// </summary>
        private void selectLatest()
        {
            // Can't be changed while it's being played or about to be. This is called again later.
            if (selected == null || selected.Disabled || selected.Value?.BeatmapSetInfo?.ID != SET_ID)
                return;

            var latest = realm.Run(r =>
            {
                // It was written by another thread just before this.
                r.Refresh();
                return r.Find<BeatmapInfo>(selected.Value.BeatmapInfo.ID)?.Detach();
            });

            if (latest != null && latest.MD5Hash != selected.Value.BeatmapInfo.MD5Hash)
                selected.Value = beatmaps.GetWorkingBeatmap(latest, true);
        }

        private BeatmapSetInfo? currentSet() => realm.Run(r =>
        {
            r.Refresh();
            return r.Find<BeatmapSetInfo>(SET_ID)?.Detach();
        });

        private static Guid idOf(RulesetInfo ruleset, int columns)
        {
            byte[] id = SET_ID.ToByteArray();
            id[^2] = (byte)ruleset.OnlineID;
            id[^1] = (byte)columns;
            return new Guid(id);
        }

        private static string nameOf(RulesetInfo ruleset, int columns, int parts, int maps)
        {
            string name = ruleset.OnlineID == 3 ? $"{columns}K" : ruleset.Name.TrimStart('o', 's', 'u', '!').Trim();

            if (name.Length == 0)
                name = ruleset.Name;

            return parts == 0
                ? $"{name}: nothing to learn yet"
                : $"{name}: {"part".ToQuantity(parts)} of {"map".ToQuantity(maps)}";
        }

        private static BeatmapInfo newDifficulty(RulesetInfo ruleset, int columns) => new BeatmapInfo(ruleset, new BeatmapDifficulty { CircleSize = ruleset.OnlineID == 3 ? columns : 5 }, new BeatmapMetadata
        {
            Title = TITLE,
            Artist = author,
            Author = new RealmUser { Username = author },
            Tags = "practice rewind trainer",
        })
        {
            ID = idOf(ruleset, columns),
            DifficultyName = nameOf(ruleset, columns, 0, 0),
        };

        private void create()
        {
            var set = new BeatmapSetInfo { ID = SET_ID, DateAdded = DateTimeOffset.UtcNow };

            foreach (var ruleset in rulesets.AvailableRulesets.Where(r => r.OnlineID is >= 0 and <= 3).OrderBy(r => r.OnlineID))
            {
                var difficulty = newDifficulty(ruleset.Clone(), usual_columns);
                difficulty.BeatmapSet = set;
                set.Beatmaps.Add(difficulty);
            }

            // From a set that was deleted without them.
            realm.Write(r =>
            {
                foreach (var left in set.Beatmaps.Select(b => r.Find<BeatmapInfo>(b.ID)).OfType<BeatmapInfo>().ToArray())
                    r.Remove(left);

                // The map of every mode is only added once there's something in it.
                if (rulesets.GetRuleset(AllModesRuleset.SHORT_NAME) is RulesetInfo allModes && r.Find<BeatmapInfo>(idOf(allModes, 0)) is BeatmapInfo leftOfEveryMode)
                    r.Remove(leftOfEveryMode);
            });

            beatmaps.Import(set);
            Logger.Log("[practice] Made the Practice map");
        }

        /// <summary>
        /// Files that have been replaced. Whatever was opened before may still use them, so they go with the next change. Those left when the game closes are cleaned up when it starts.
        /// </summary>
        private readonly Queue<string> replaced = new Queue<string>();

        /// <summary>
        /// Like <see cref="BeatmapManager.Save"/>, but away from the thread that draws the game, with the song.
        /// </summary>
        private void save(BeatmapInfo difficulty, Beatmap beatmap, Stream? audio = null)
        {
            var files = new RealmFileStore(realm, storage);
            string name = difficulty.Ruleset.ShortName + (difficulty.Ruleset.OnlineID == 3 ? difficulty.Difficulty.CircleSize : string.Empty);

            if (audio != null)
                difficulty.Metadata.AudioFile = $"{name}.wav";

            beatmap.Difficulty.CopyTo(difficulty.Difficulty);
            beatmap.BeatmapInfo = difficulty;

            using var text = new MemoryStream();

            using (var writer = new StreamWriter(text, Encoding.UTF8, 1024, true))
                new LegacyBeatmapEncoder(beatmap, null, null).Encode(writer);

            text.Seek(0, SeekOrigin.Begin);

            // Copied before anything else has to wait for it.
            var textFile = realm.Run(r => files.Add(text, r, false).Detach());
            var audioFile = audio == null ? null : realm.Run(r => files.Add(audio, r, false).Detach());

            realm.Write(r =>
            {
                r.Refresh();

                if (r.Find<BeatmapSetInfo>(SET_ID) is not BeatmapSetInfo set)
                    return;

                var live = set.Beatmaps.FirstOrDefault(b => b.ID == difficulty.ID);

                if (live == null)
                {
                    set.Beatmaps.Add(new BeatmapInfo(r.Find<RulesetInfo>(difficulty.Ruleset.ShortName)!, difficulty.Difficulty.Clone(), difficulty.Metadata.DeepClone()) { ID = difficulty.ID, BeatmapSet = set });
                    live = set.Beatmaps.Single(b => b.ID == difficulty.ID);
                }

                string before = live.MD5Hash;

                use(textFile, $"{name}.osu");

                if (audioFile != null)
                    use(audioFile, $"{name}.wav");

                difficulty.Difficulty.CopyTo(live.Difficulty);
                live.DifficultyName = difficulty.DifficultyName;
                live.Metadata.AudioFile = difficulty.Metadata.AudioFile;
                live.MD5Hash = text.ComputeMD5Hash();
                live.Hash = text.ComputeSHA2Hash();
                live.Status = set.Status = BeatmapOnlineStatus.LocallyModified;
                live.LastLocalUpdate = DateTimeOffset.Now;
                set.Hash = string.Concat(set.Beatmaps.Select(b => b.Hash)).ComputeSHA2Hash();

                if (before.Length > 0)
                    live.TransferCollectionReferences(r, before);

                live.UpdateLocalScores(r);
                beatmapUpdater.Process(set, MetadataLookupScope.None);

                void use(RealmFile file, string filename)
                {
                    var managed = r.Find<RealmFile>(file.Hash) ?? r.Add(file);

                    if (set.GetFile(filename) is not RealmNamedFileUsage existing)
                        set.Files.Add(new RealmNamedFileUsage(managed, filename));
                    else if (existing.File.Hash != file.Hash)
                    {
                        replaced.Enqueue(existing.File.Hash);
                        existing.File = managed;
                    }
                }
            });
        }

        private void removeReplaced()
        {
            var files = new RealmFileStore(realm, storage);

            while (replaced.TryDequeue(out string? hash))
            {
                realm.Write(r =>
                {
                    if (r.Find<RealmFile>(hash) is not RealmFile file || file.BacklinksCount > 0)
                        return;

                    try
                    {
                        files.Storage.Delete(file.GetStoragePath());
                        r.Remove(file);
                    }
                    catch (Exception e)
                    {
                        // Still playing.
                        Logger.Log($"[practice] Couldn't delete an old file: {e.Message}");
                    }
                });
            }
        }

        private (RulesetInfo ruleset, List<PracticeSpots.Spot> hardest, double? length, Sources sources) update(RulesetInfo ruleset, IReadOnlyList<string> record)
        {
            var instance = ruleset.CreateInstance();
            var sources = new Sources(this, instance, record);
            var effort = instance.CreateModFromAcronym("RO") as ModRewind;

            var spots = new PracticeSpots(record, ruleset.ShortName, ruleset.OnlineID, hash =>
            {
                waitWhilePlaying();
                return sources.Open(hash);
            }, effort == null ? null : effort.MeasureEffort);

            var found = spots.Find();
            double? length = spots.LengthToFinish;

            var toLearn = found.ToLookup(columnsOf);
            var hardest = toLearn.ToDictionary(g => g.Key, g => thatFit(PracticeSpots.Hardest(g.ToList()).Select(sources.OpenToChange).OfType<PracticeMapBuilder.Source>()));
            var patterns = forPattern(ruleset, spots, found, hardest.Sum(h => h.Value.Count)).ToLookup(columnsOf);

            var kept = currentSet()!.Beatmaps.Where(b => b.Ruleset.OnlineID == ruleset.OnlineID).Select(b => ruleset.OnlineID == 3 ? (int)b.Difficulty.CircleSize : usual_columns);

            foreach (int columns in toLearn.Select(g => g.Key).Concat(patterns.Select(g => g.Key)).Concat(kept).ToHashSet())
            {
                var parts = thatFit(patterns[columns].Select(sources.OpenToChange).OfType<PracticeMapBuilder.Source>().Concat(hardest.GetValueOrDefault(columns) ?? new List<PracticeMapBuilder.Source>()));
                update(ruleset, columns, parts, toLearn[columns].ToList(), sources);
            }

            // For the map of every mode: one key count, the one with the most to learn.
            // Only the spots: building this mode's own map moved the notes of what it opened.
            var mostColumns = hardest.OrderByDescending(h => h.Value.Count).Select(h => h.Value.Select(s => s.Spot).ToList()).FirstOrDefault() ?? new List<PracticeSpots.Spot>();
            return (ruleset, mostColumns, length, sources);

            int columnsOf(PracticeSpots.Spot spot) => PracticeMapUpdater.columnsOf(sources.Open(spot.Map)!.Playable);

            // As much as the player gets through. The rest waits until there's room.
            List<PracticeMapBuilder.Source> thatFit(IEnumerable<PracticeMapBuilder.Source> all)
            {
                var result = new List<PracticeMapBuilder.Source>();
                double taken = 0;

                foreach (var source in all)
                {
                    waitWhilePlaying();

                    double takes = PracticeMapBuilder.LengthOf(source);

                    if (result.Count > 0 && taken + takes > length)
                        break;

                    taken += takes;
                    result.Add(source);
                }

                return result;
            }
        }

        /// <summary>
        /// The map of every mode: the hardest parts of each, taking turns, as long as the player usually plays.
        /// What's in it is chosen only by what's hard for the player in that mode, never by a kind of mistake.
        /// </summary>
        private void updateAllModes(RulesetInfo allModes, IReadOnlyList<(RulesetInfo ruleset, List<PracticeSpots.Spot> hardest, double? length, Sources sources)> modes)
        {
            double? length = modes.Select(m => m.length).Where(l => l != null).DefaultIfEmpty(null).Max();
            var parts = new List<(PracticeMapBuilder.Source source, RulesetInfo ruleset)>();
            double taken = 0;

            // One of each mode in turn, the hardest first, until there's no more room.
            for (int i = 0; modes.Any(m => i < m.hardest.Count); i++)
            {
                foreach (var mode in modes.Where(m => i < m.hardest.Count))
                {
                    waitWhilePlaying();

                    if (mode.sources.OpenToChange(mode.hardest[i]) is not PracticeMapBuilder.Source source)
                        continue;

                    double takes = PracticeMapBuilder.LengthOf(source);

                    if (parts.Count > 0 && taken + takes > length)
                        goto full;

                    taken += takes;
                    parts.Add((source, mode.ruleset));
                }
            }

            full:
            if (parts.Count == 0)
                return;

            var difficulty = currentSet()!.Beatmaps.FirstOrDefault(b => b.ID == idOf(allModes, 0));
            var before = partsOf(difficulty);

            if (difficulty != null && before.Select(p => (p.Map, p.Start)).ToHashSet().SetEquals(parts.Select(p => (p.source.Spot.Map, p.source.Spot.Start))))
                return;

            var (beatmap, clips, total) = PracticeMapBuilder.BuildAllModes(parts, allModes);
            difficulty ??= newDifficulty(allModes.Clone(), 0);

            string file = Path.GetTempFileName();

            try
            {
                using (var audio = new FileStream(file, FileMode.Create, FileAccess.ReadWrite))
                {
                    if (clips.Count > 0)
                        PracticeAudio.Write(clips, modes[0].sources.OpenSong, total, audio, waitWhilePlaying);

                    waitWhilePlaying();

                    audio.Seek(0, SeekOrigin.Begin);
                    difficulty.DifficultyName = nameOf(allModes, 0, parts.Count, parts.Select(p => p.source.Spot.Map).Distinct().Count());
                    save(difficulty, beatmap, clips.Count > 0 ? audio : null);
                }
            }
            finally
            {
                File.Delete(file);
            }

            Logger.Log($"[practice] {difficulty.DifficultyName}, {total / 1000:N0} s: " + string.Join(", ", modes.Select(m => $"{m.ruleset.ShortName} {parts.Count(p => p.ruleset.Equals(m.ruleset))}")));
        }

        private static int columnsOf(IBeatmap playable) => (playable as IBeatmapWithColumns)?.TotalColumns ?? usual_columns;

        /// <param name="ruleset">The ruleset it's for.</param>
        /// <param name="columns">How many columns it has.</param>
        /// <param name="parts">What to put in.</param>
        /// <param name="all">Everything the player still has to learn.</param>
        /// <param name="sources">Opens the maps they're from.</param>
        private void update(RulesetInfo ruleset, int columns, List<PracticeMapBuilder.Source> parts, List<PracticeSpots.Spot> all, Sources sources)
        {
            var difficulty = currentSet()!.Beatmaps.FirstOrDefault(b => b.ID == idOf(ruleset, columns));
            var before = partsOf(difficulty);

            if (difficulty != null && before.Select(p => (p.Map, p.Pattern, p.Start, p.Random)).ToHashSet().SetEquals(parts.Select(p => (p.Spot.Map, p.Spot.Pattern, p.Spot.Start, p.Spot.Random))))
                return;

            var arranged = PracticeMapBuilder.Arrange(parts.Select(p => p.Spot)).Select(s => parts.Single(p => p.Spot == s)).ToList();
            var (beatmap, clips, total) = PracticeMapBuilder.Build(arranged, ruleset);

            if (difficulty == null)
                difficulty = newDifficulty(ruleset.Clone(), columns);

            if (beatmap.HitObjects.Count == 0)
                beatmap.Difficulty.CircleSize = difficulty.Difficulty.CircleSize;

            string file = Path.GetTempFileName();

            try
            {
                using (var audio = new FileStream(file, FileMode.Create, FileAccess.ReadWrite))
                {
                    if (clips.Count > 0)
                        PracticeAudio.Write(clips, sources.OpenSong, total, audio, waitWhilePlaying);

                    waitWhilePlaying();

                    audio.Seek(0, SeekOrigin.Begin);
                    difficulty.DifficultyName = nameOf(ruleset, columns, parts.Count, parts.Select(p => p.Spot.Map).Distinct().Count());
                    save(difficulty, beatmap, clips.Count > 0 ? audio : null);
                }
            }
            finally
            {
                File.Delete(file);
            }

            Logger.Log($"[practice] {difficulty.DifficultyName}, {total / 1000:N0} s, {all.Count} to learn in all, {all.Sum(s => s.Passed)} of {all.Sum(s => s.Tries)} tries passed there, "
                       + $"{parts.Sum(p => p.Spot.Passed)} of {parts.Sum(p => p.Spot.Tries)} at those in the map"
                       + string.Concat(parts.Where(p => !before.Any(b => b.Map == p.Spot.Map && b.Start == p.Spot.Start && b.Random == p.Spot.Random)).Select(p => $"\n  new: {p.Playable.Metadata.Title} {p.Spot.Start:N0}-{p.Spot.End:N0} {p.Spot.Pattern}{(p.Spot.Random == null ? string.Empty : $" random {p.Spot.Random.Settings}")}"))
                       + string.Concat(before.Where(b => !all.Any(s => s.Map == b.Map && s.Start == b.Start)).Select(b => $"\n  gone: {b.Map} {b.Start:N0}-{b.End:N0} {b.Pattern}")));
        }

        private IReadOnlyList<PracticePart> partsOf(BeatmapInfo? difficulty)
            => difficulty == null ? Array.Empty<PracticePart>() : beatmaps.GetWorkingBeatmap(difficulty, true).Beatmap.PracticeParts;

        /// <summary>
        /// Parts of other maps with a lot of what the player misses most, as many as it causes of their misses.
        /// </summary>
        /// <param name="ruleset">The ruleset.</param>
        /// <param name="spots">What the player still has to learn.</param>
        /// <param name="found">All of that.</param>
        /// <param name="inMap">How many of those there's room for.</param>
        private IEnumerable<PracticeSpots.Spot> forPattern(RulesetInfo ruleset, PracticeSpots spots, IReadOnlyList<PracticeSpots.Spot> found, int inMap)
        {
            if (spots.FindWeakPattern() is not PracticeSpots.WeakPattern weak)
                return Array.Empty<PracticeSpots.Spot>();

            Logger.Log($"[practice] {ruleset.Name}: {weak.Pattern} missed {weak.TimesAsOften:N1} times as often as other notes, {weak.Share:P0} of all misses");

            int wanted = Math.Max(least_for_pattern, (int)Math.Round(inMap * weak.Share));

            // What's there already stays until it's been played without a miss.
            var result = currentSet()!.Beatmaps.Where(b => b.Ruleset.OnlineID == ruleset.OnlineID).SelectMany(partsOf)
                                      .Where(p => p.Pattern == weak.Pattern && beatmaps.QueryBeatmap(b => b.MD5Hash == p.Map) != null
                                                                            && !found.Any(s => s.Map == p.Map && s.Start <= p.End && s.End >= p.Start)
                                                                            && !spots.WasPassed(p.Map, p.Start, p.End))
                                      .Select(p => new PracticeSpots.Spot(p.Map, p.Start, p.End, default, Pattern: p.Pattern))
                                      .Take(wanted).ToList();

            if (result.Count == wanted || spots.StarsPlayed is not var (easiest, hardest))
                return result;

            // As many notes as what they get stuck at has.
            int notes = Math.Clamp(spots.UsualNotes(found), 5, 30);

            string[] maps = realm.Run(r => r.All<BeatmapInfo>().Where(b => b.StarRating >= easiest && b.StarRating <= hardest && !b.Hidden)
                                            .AsEnumerable()
                                            .Where(b => b.Ruleset.OnlineID == ruleset.OnlineID && b.BeatmapSet is BeatmapSetInfo set && !set.DeletePending && set.ID != SET_ID)
                                            .Select(b => b.MD5Hash).ToArray());

            Random.Shared.Shuffle(maps);

            var best = maps.Where(m => !result.Any(p => p.Map == m)).Take(maps_to_look_through * (wanted - result.Count))
                           .Select(m => spots.MostOf(m, weak.Pattern, notes))
                           .OfType<(PracticeSpots.Spot spot, double share)>()
                           .Where(p => !found.Any(s => s.Map == p.spot.Map && s.Start <= p.spot.End && s.End >= p.spot.Start))
                           .OrderByDescending(p => p.share).Take(wanted - result.Count);

            return result.Concat(best.Select(p => p.spot)).ToList();
        }

        /// <summary>
        /// Opens the maps that parts come from.
        /// </summary>
        private class Sources
        {
            private readonly PracticeMapUpdater updater;
            private readonly Ruleset ruleset;

            /// <summary>
            /// The mods each map was last played with that make a converted map another one, like the number of keys.
            /// </summary>
            private readonly Dictionary<string, Mod[]> mods = new Dictionary<string, Mod[]>();

            private readonly Dictionary<string, PracticeSpots.Map?> opened = new Dictionary<string, PracticeSpots.Map?>();

            public Sources(PracticeMapUpdater updater, Ruleset ruleset, IEnumerable<string> record)
            {
                this.updater = updater;
                this.ruleset = ruleset;

                foreach (string line in record.Where(l => l.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal)))
                {
                    if (PracticeHistory.Parse(line) is JObject play && (string?)play["ruleset"] == ruleset.ShortName && (string?)play["map"] is string map && play["mods"] is JArray played)
                        mods[map] = played.Select(m => (string?)m["acronym"]).OfType<string>().Select(ruleset.CreateModFromAcronym).OfType<Mod>().Where(m => m is IApplicableToBeatmapConverter).ToArray();
                }
            }

            private BeatmapInfo? find(string hash) => updater.beatmaps.QueryBeatmap(b => b.MD5Hash == hash);

            public PracticeSpots.Map? Open(string hash)
            {
                if (opened.TryGetValue(hash, out var map))
                    return map;

                try
                {
                    map = find(hash) is BeatmapInfo info ? open(info, hash) : null;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Logger.Log($"[practice] Couldn't open a map: {e.Message}");
                }

                return opened[hash] = map;
            }

            private PracticeSpots.Map open(BeatmapInfo info, string hash, RandomPlacement? random = null)
            {
                var working = updater.beatmaps.GetWorkingBeatmap(info);
                var with = mods.GetValueOrDefault(hash, Array.Empty<Mod>());

                return new PracticeSpots.Map(working.Beatmap, working.GetPlayableBeatmap(ruleset.RulesetInfo, random == null ? with : with.Append(random.ToMod(ruleset)).ToArray()));
            }

            /// <summary>
            /// A part of a map, whose objects are nobody else's.
            /// </summary>
            public PracticeMapBuilder.Source? OpenToChange(PracticeSpots.Spot spot)
            {
                if (find(spot.Map) is not BeatmapInfo info)
                    return null;

                // As it was made, if it can't be put back to where it was missed any more.
                var playable = openRandom(spot);

                return playable == null
                    ? new PracticeMapBuilder.Source(spot with { Random = null }, open(info, spot.Map).Playable, info.UserSettings.Offset)
                    : new PracticeMapBuilder.Source(spot, playable, info.UserSettings.Offset);
            }

            /// <summary>
            /// The map a spot was missed in, with the notes where the mod Random had put them. Null if it wasn't played with that, or if that map isn't there any more.
            /// </summary>
            private IBeatmap? openRandom(PracticeSpots.Spot spot)
            {
                if (spot.Random == null)
                    return null;

                try
                {
                    if (find(spot.Random.Map) is not BeatmapInfo info || Open(spot.Map) is not PracticeSpots.Map original)
                        return null;

                    var map = open(info, spot.Random.Map, spot.Random);

                    // A copy with only a section of the map may not have all of the spot.
                    return notesIn(map).SequenceEqual(notesIn(original)) && columnsOf(map.Playable) == columnsOf(original.Playable) ? map.Playable : null;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Logger.Log($"[practice] Couldn't put the notes back to where they were: {e.Message}");
                    return null;
                }

                IEnumerable<int> notesIn(PracticeSpots.Map map) => map.Starts.Where(t => t >= spot.Start - 1 && t <= spot.End + 1).Select(t => (int)Math.Round(t));
            }

            public Stream? OpenSong(string hash)
            {
                if (find(hash) is not BeatmapInfo info)
                    return null;

                // What comes from a query doesn't know the files.
                var working = updater.beatmaps.GetWorkingBeatmap(info);

                return working.BeatmapSetInfo.GetPathForFile(info.Metadata.AudioFile) is string path ? working.GetStream(path) : null;
            }
        }

        protected override void Dispose(bool isDisposing)
        {
            disposed.Cancel();
            base.Dispose(isDisposing);
        }
    }
}
