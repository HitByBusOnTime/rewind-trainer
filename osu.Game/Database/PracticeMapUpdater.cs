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

        private const string nothing_yet = "nothing to learn yet";
        private const string author = "Rewind Trainer";

        /// <summary>
        /// Always the same one, to find it again.
        /// </summary>
        public static readonly Guid SET_ID = new Guid("7a6f7065-6e65-4d61-8000-5072616374ff");

        /// <summary>
        /// The least parts chosen by the shapes of their notes, from maps the player may never have played, when the shapes tell their misses at all.
        /// </summary>
        private const int least_chosen = 2;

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

        /// <summary>
        /// Rounds of a Practice map a player waits for: which difficulty, from the record up to this length, and who waits.
        /// </summary>
        private readonly List<(long length, Guid difficulty, object? player, TaskCompletionSource<BeatmapInfo?> done)> rounds = new List<(long, Guid, object?, TaskCompletionSource<BeatmapInfo?>)>();

        private readonly AutoResetEvent wake = new AutoResetEvent(false);

        /// <summary>
        /// The players loading, playing, or showing their results, each with its map: nothing is made then but a round one of them waits for. Weak, so one that's never let go of doesn't stop it for good.
        /// </summary>
        private readonly List<(WeakReference<object> player, Guid? map)> players = new List<(WeakReference<object>, Guid?)>();

        /// <summary>
        /// A player starts loading. What's half made is let go of before its song starts (2026-12-19: "its lag in osu on any map actualy": maps were made after every play,
        /// and when the next song started the making only paused, holding every map it had opened, 2-3.5 GB).
        /// </summary>
        /// <param name="player">What stands for the player, and says when it's gone.</param>
        /// <param name="map">The difficulty it plays. If that's the one being made, it goes on: this player will wait for it.</param>
        public void PlayerComing(object player, Guid? map = null)
        {
            lock (players)
                players.Add((new WeakReference<object>(player), map));
        }

        /// <summary>
        /// A player is gone: what's left is made now.
        /// </summary>
        public void PlayerGone(object player)
        {
            lock (players)
                players.RemoveAll(p => !p.player.TryGetTarget(out var o) || o == player);

            PlayerLeft(player);
            wake.Set();
        }

        /// <summary>
        /// A player leaves. If it waited for a round, nobody does any more, so that's let go of when another map is started. It went on as if they still waited, at normal priority and holding
        /// every map it had opened, through the map they left it for (2026-12-29: "the map was updating and i left it and entered another map and i have lag", 45 s of it at 4.6 GB).
        /// While nothing is played it goes on, so it's there sooner if they come back to it.
        /// </summary>
        public void PlayerLeft(object player)
        {
            List<TaskCompletionSource<BeatmapInfo?>> left;

            lock (rounds)
                left = rounds.Where(r => r.player == player).Select(r => r.done).ToList();

            if (left.Count == 0)
                return;

            // First, or the round would be let go of for the player that's leaving.
            lock (players)
                players.RemoveAll(p => !p.player.TryGetTarget(out var o) || o == player);

            lock (rounds)
                rounds.RemoveAll(r => r.player == player);

            foreach (var done in left)
                done.TrySetCanceled();

            Logger.Log("[practice] the player left the round they waited for");
        }

        private bool playerAhead()
        {
            // Tests make rounds by themselves while their player waits.
            if (!RunsByItself)
                return false;

            lock (players)
            {
                players.RemoveAll(p => !p.player.TryGetTarget(out _));
                return players.Any(p => making == null || p.map != making);
            }
        }

        /// <summary>
        /// Whether maps are being made now, not waiting for a player.
        /// </summary>
        public bool Working { get; private set; }

        /// <summary>
        /// Whether what's being made now is let go of when a player comes: not a round a player waits for.
        /// </summary>
        private volatile bool letGoForPlayer;

        private class PlayerCame : OperationCanceledException
        {
        }

        /// <summary>
        /// The difficulty of the round being made now. Only for the thread that makes it.
        /// </summary>
        private Guid? making;

        /// <summary>
        /// The memory of what was let go of, given back while the song is still loading, so the game doesn't stop for it while it's played.
        /// </summary>
        /// <param name="what">What's said in the log.</param>
        /// <param name="waited">Whether the player waits for what was made, so nothing plays now.</param>
        private void cleanUp(string what, bool waited = false)
        {
            bool loading = waited || localUserPlayInfo?.PlayingState.Value is null or LocalUserPlayingState.NotPlaying;
            long before = GC.GetTotalMemory(false);

            if (loading)
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
            }

            Logger.Log($"[practice] {what}; memory {before / 1048576:N0} MB{(loading ? $" -> {GC.GetTotalMemory(false) / 1048576:N0} MB" : ", given back while it plays")}");
        }

        /// <summary>
        /// The length of the record that all Practice maps were last made from, and that each one made alone was.
        /// </summary>
        private long builtAll = -1;

        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> builtFrom = new System.Collections.Concurrent.ConcurrentDictionary<Guid, long>();

        /// <summary>
        /// Whether a Practice difficulty was made from an older record than there is now, or not yet since the game started, so it may have other parts by now.
        /// The player makes it again before it starts (2026-12-18: a map made before the shape catalog was played while the new one was being made, with nothing
        /// to tell; the user: "how should i have known it was still building").
        /// </summary>
        public bool IsBehind(Guid difficulty) => BehindInTests || RunsByItself && Math.Max(builtAll, builtFrom.GetValueOrDefault(difficulty, -1)) != recordLength();

        /// <summary>
        /// The next round of a Practice map, made from the record as it is now, the round just played included.
        /// </summary>
        /// <param name="difficulty">The difficulty played: every mode's own, or the one of every mode.</param>
        /// <param name="played">The parts just played, in order, so the last ones aren't the first again (<see cref="MissedPartsReturn.Arrange"/>).</param>
        /// <param name="playedUntil">Made again after a part, in the middle of it: how far it was played, in milliseconds of its song. It's only as long as what's left then, or it would never be over
        /// (2026-12-28: "when the practice map updates mid map can i actualy finish it or it just keeps adding to it").</param>
        /// <param name="player">Who waits for it, as given to <see cref="PlayerComing"/>. It's cancelled when they leave (<see cref="PlayerLeft"/>).</param>
        /// <returns>Its next round, or null if there's none (everything in it learnt).</returns>
        public Task<BeatmapInfo?> NextRound(Guid difficulty, IReadOnlyList<PracticePart>? played = null, double? playedUntil = null, object? player = null)
        {
            justPlayed = played ?? Array.Empty<PracticePart>();
            Volatile.Write(ref playedThisTime, playedUntil is double until ? Volatile.Read(ref playedThisTime) + Math.Max(0, until) : 0);

            var done = new TaskCompletionSource<BeatmapInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);

            lock (rounds)
                rounds.Add((recordLength(), difficulty, player, done));

            if (!RunsByItself)
            {
                return Task.Run(async () =>
                {
                    await RoundsWaitFor.ConfigureAwait(false);

                    // A player waits for it, as for a round asked for when it runs by itself.
                    roundInTests = true;

                    try
                    {
                        Update();
                    }
                    finally
                    {
                        roundInTests = false;

                        lock (rounds)
                            rounds.RemoveAll(r => r.done == done);
                    }

                    return difficultyOf(difficulty);
                });
            }

            wake.Set();
            return done.Task;
        }

        /// <summary>
        /// What was played right before the round that's asked for.
        /// </summary>
        private volatile IReadOnlyList<PracticePart> justPlayed = Array.Empty<PracticePart>();

        /// <summary>
        /// How much of the map was played this time before it was made again after a part, each time it was, in milliseconds of its song.
        /// </summary>
        private double playedThisTime;

        /// <summary>
        /// Whether the player has played as much of it this time as they get through. Then it isn't made again after a part any more: it's over after what's in it.
        /// </summary>
        private volatile bool nothingLeft;

        /// <summary>
        /// How long a player waits for one difficulty to be made on this computer, in seconds: as long as the last one took. Null before any was made, or when the last one couldn't be.
        /// </summary>
        public double? SecondsToMake
        {
            get => Volatile.Read(ref secondsToMake) is var seconds && seconds > 0 ? seconds : null;
            private set => Volatile.Write(ref secondsToMake, value ?? 0);
        }

        private double secondsToMake;

        /// <summary>
        /// Whether the map a player is in the middle of should be made again now, as they gain more practice by it than they lose waiting (<see cref="PracticeMapUpdate"/>).
        /// Takes longer than a frame, and can be asked from any thread.
        /// </summary>
        /// <param name="modes">What was played of it so far, in each ruleset.</param>
        /// <param name="time">How far it got: the end of a part.</param>
        public bool IsWorthMakingAgain(IReadOnlyList<PracticeMapUpdate.Played> modes, double time)
        {
            if (nothingLeft)
                return false;

            if (WorthMakingAgainInTests != null)
                return WorthMakingAgainInTests(modes, time);

            // While the prediction doesn't choose the parts, it can't tell which ones are worth more either.
            if (modes.Count == 0 || SecondsToMake is not double wait || PartPrediction.Latest is not { Chooses: true } prediction)
                return false;

            double gained = PracticeMapUpdate.SecondsGained(modes, time, prediction, DateTime.UtcNow, (ruleset, part) => !sameDay.ComesAgain(ruleset, part.Map, part.Start, part.End));
            Logger.Log($"[practice] {time:N0}: a part is over, making the map again would gain {gained:N0} s of practice and take {wait:N0} s");
            return gained > wait;
        }

        /// <summary>
        /// Tests: what <see cref="IsWorthMakingAgain"/> says.
        /// </summary>
        internal Func<IReadOnlyList<PracticeMapUpdate.Played>, double, bool>? WorthMakingAgainInTests { get; set; }

        /// <summary>
        /// Tests: every difficulty is made from an older record, so a player waits for it to be made again.
        /// </summary>
        internal bool BehindInTests { get; set; }

        /// <summary>
        /// Tests: rounds are made once this is done.
        /// </summary>
        internal Task RoundsWaitFor { get; set; } = Task.CompletedTask;

        private volatile bool roundInTests;

        /// <summary>
        /// Tests: whether a round is being made right now.
        /// </summary>
        internal bool MakesARoundInTests => roundInTests;

        /// <summary>
        /// Tests: whether a player waits for a round.
        /// </summary>
        internal bool WaitedForInTests
        {
            get
            {
                lock (rounds)
                    return rounds.Any(r => r.player != null);
            }
        }

        /// <summary>
        /// The difficulty of the round asked for first, if any.
        /// </summary>
        private Guid? waitingFor()
        {
            lock (rounds)
                return rounds.Count == 0 ? null : rounds[0].difficulty;
        }

        /// <summary>
        /// Whether a player still waits for the round being made.
        /// </summary>
        private bool makingIsWaitedFor()
        {
            lock (rounds)
                return rounds.Any(r => r.difficulty == making);
        }

        /// <summary>
        /// The rounds of one difficulty, once it's made from the record up to this length.
        /// </summary>
        private void finishRounds(long seen, Guid difficulty)
        {
            List<(long length, Guid difficulty, object? player, TaskCompletionSource<BeatmapInfo?> done)> done;

            lock (rounds)
            {
                done = rounds.Where(r => r.difficulty == difficulty && r.length <= seen).ToList();
                rounds.RemoveAll(r => r.difficulty == difficulty && r.length <= seen);
            }

            foreach (var round in done)
                round.done.TrySetResult(difficultyOf(round.difficulty));
        }

        private void finishRounds(long? seen)
        {
            List<(long length, Guid difficulty, object? player, TaskCompletionSource<BeatmapInfo?> done)> done;

            lock (rounds)
            {
                done = rounds.Where(r => seen == null || r.length <= seen).ToList();
                rounds.RemoveAll(r => seen == null || r.length <= seen);
            }

            foreach (var round in done)
                round.done.TrySetResult(seen == null ? null : difficultyOf(round.difficulty));
        }

        private BeatmapInfo? difficultyOf(Guid id) => realm.Run(r =>
        {
            r.Refresh();
            var found = r.Find<BeatmapInfo>(id);
            return found == null || found.BeatmapSet?.DeletePending != false ? null : found.Detach();
        });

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
                Working = true;

                long? seen = null;

                while (!disposed.IsCancellationRequested)
                {
                    try
                    {
                        Thread.CurrentThread.Priority = ThreadPriority.Lowest;
                        waitWhilePlaying();

                        long length = recordLength();

                        // A round waited for: only the map played next is made, so it goes on at once (2026-12-18: 22 s of only "Endless" while all were made).
                        // The rest is made once the player stops. The player waits for it, so it may take more of the computer.
                        if (length != seen && waitingFor() is Guid difficulty)
                        {
                            Thread.CurrentThread.Priority = ThreadPriority.Normal;
                            var took = System.Diagnostics.Stopwatch.StartNew();
                            bool waited;

                            making = difficulty;

                            try
                            {
                                Update(difficulty);
                                builtFrom[difficulty] = length;
                            }
                            finally
                            {
                                waited = makingIsWaitedFor();
                                making = null;
                                Thread.CurrentThread.Priority = ThreadPriority.Lowest;
                            }

                            // The player waits for it, so nothing is played yet (2026-12-19: 1.7 s of 3 s stopped for memory clean-ups while one was made).
                            cleanUp("round made", waited);

                            // It takes longer once nobody waits for it.
                            if (waited)
                                SecondsToMake = took.Elapsed.TotalSeconds;

                            // What the player waits for, measured: the time to make it, and the most memory the game took so far.
                            using (var game = System.Diagnostics.Process.GetCurrentProcess())
                                Logger.Log($"[practice] round made in {took.Elapsed.TotalSeconds:N1} s; game memory at most {game.PeakWorkingSet64 / 1048576:N0} MB, now {game.WorkingSet64 / 1048576:N0} MB");

                            finishRounds(length, difficulty);
                            continue;
                        }

                        if (length != seen)
                        {
                            seen = length;
                            updatingAll = true;
                            letGoForPlayer = true;
                            var took = System.Diagnostics.Stopwatch.StartNew();

                            try
                            {
                                Update();
                                builtAll = length;

                                // Longer than one of them takes, so until one was made alone the player only waits when it's surely worth it.
                                SecondsToMake ??= took.Elapsed.TotalSeconds;

                                // A player waiting for one of them starts first.
                                finishRounds(seen);

                                // Once the maps are made: counting the shapes of every map takes a while. The maps are made, so a round or a player only stops this.
                                try
                                {
                                    writeCatalogs();
                                }
                                catch (RoundAskedFor)
                                {
                                }
                                catch (PlayerCame)
                                {
                                    cleanUp("a song starts: the shapes of notes are counted once the player stops");
                                }
                            }
                            finally
                            {
                                updatingAll = false;
                                letGoForPlayer = false;
                            }
                        }

                        finishRounds(seen);

                        Schedule(selectLatest);
                    }
                    catch (PlayerCame)
                    {
                        seen = null;
                        cleanUp("a song starts: what was half made is let go of, and made once the player stops");
                        continue;
                    }
                    catch (RoundAskedFor)
                    {
                        // What wasn't made yet is made once the player stops.
                        Logger.Log("[practice] a round is waited for: it's made first, the rest once the player stops");
                        seen = null;
                        continue;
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

                        // Not again after every part: only once one could be made.
                        SecondsToMake = null;
                        finishRounds(null);
                    }

                    Working = false;
                    WaitHandle.WaitAny(new[] { disposed.Token.WaitHandle, wake }, 2000);
                    Working = true;
                }
            }, TaskCreationOptions.LongRunning);
        }

        /// <summary>
        /// How much there is in the record, and what day it is: on another one the maps start with other parts (<see cref="PracticeSpots.StuckYesterday"/>), also if the game was left open.
        /// Grows with both.
        /// </summary>
        private long recordLength()
        {
            if (!storage.Exists(PracticeLog.FILENAME))
                return 0;

            using (var stream = storage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
                return stream.Length + (PracticeHistory.DayOf(DateTime.UtcNow) - DateTime.UnixEpoch).Days * (1L << 40);
        }

        /// <summary>
        /// Nothing may make the game stutter while it's being played.
        /// </summary>
        private void waitWhilePlaying()
        {
            disposed.Token.ThrowIfCancellationRequested();
            giveWayToRound();

            if (roundInTests)
                return;

            bool lookedTwice = false;

            while (playerAhead() || (localUserPlayInfo != null && localUserPlayInfo.PlayingState.Value != LocalUserPlayingState.NotPlaying))
            {
                // The player waits for a map, so nothing is played.
                if (waitingFor() != null)
                {
                    giveWayToRound();
                    Thread.CurrentThread.Priority = ThreadPriority.Normal;
                    return;
                }

                if (letGoForPlayer)
                    throw new PlayerCame();

                // A round whoever waited for it has left, and now another map is played. A player only just there may still ask for it, and one only just gone may still count as playing.
                if (making != null)
                {
                    if (lookedTwice)
                        throw new PlayerCame();

                    lookedTwice = true;
                    disposed.Token.WaitHandle.WaitOne(250);
                    continue;
                }

                Working = false;
                disposed.Token.WaitHandle.WaitOne(1000);
                disposed.Token.ThrowIfCancellationRequested();
                Working = true;
            }

            if (making != null)
                Thread.CurrentThread.Priority = makingIsWaitedFor() ? ThreadPriority.Normal : ThreadPriority.Lowest;
        }

        /// <summary>
        /// Whether every difficulty is being made, at the lowest priority.
        /// </summary>
        private volatile bool updatingAll;

        /// <summary>
        /// Stops making every difficulty when a player waits for a round: it went on first, at the lowest priority, so the round waited 76 s (2026-12-18).
        /// The same for a round nobody waits for any more, when one of another difficulty is waited for.
        /// </summary>
        private void giveWayToRound()
        {
            if (waitingFor() != null && (updatingAll || making != null && !makingIsWaitedFor()))
                throw new RoundAskedFor();
        }

        private class RoundAskedFor : OperationCanceledException
        {
        }

        /// <summary>
        /// Makes the Practice map if there's none, and changes it if there's something new to learn, or something learnt.
        /// </summary>
        /// <param name="only">The one difficulty to make, if not all of them.</param>
        public void Update(Guid? only = null)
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

            var everyMode = new List<(RulesetInfo ruleset, List<PracticeSpots.Spot> hardest, IEnumerable<PracticeSpots.Spot> filling, double? length, Sources sources)>();
            var onlyThis = only == null ? null : set.Beatmaps.FirstOrDefault(b => b.ID == only);
            bool ofEveryMode = onlyThis?.Ruleset.ShortName == AllModesRuleset.SHORT_NAME;

            inRound = only != null;

            // Only what a player waits for in the middle of a map is shorter. Made without anyone waiting, they're whole, and none of them was played yet.
            if (!inRound && !roundInTests)
                Volatile.Write(ref playedThisTime, 0);

            alreadyPlayed = Volatile.Read(ref playedThisTime);
            nothingLeft = alreadyPlayed > 0;
            comesAgainAfter = MissedPartsReturn.After(record);

            foreach (var ruleset in rulesets.AvailableRulesets.Where(r => r.OnlineID is >= 0 and <= 3).OrderBy(r => r.OnlineID))
            {
                if (onlyThis != null && !ofEveryMode && onlyThis.Ruleset.OnlineID != ruleset.OnlineID)
                    continue;

                if (record.Any(l => l.StartsWith("{\"t\":\"play\"", StringComparison.Ordinal) && l.Contains($"\"ruleset\":\"{ruleset.ShortName}\"", StringComparison.Ordinal)))
                {
                    everyMode.Add(update(ruleset, record, onlyThis == null ? null : ofEveryMode ? -1 : ruleset.OnlineID == 3 ? (int)onlyThis.Difficulty.CircleSize : usual_columns));
                }
            }

            if ((onlyThis == null || ofEveryMode) && rulesets.GetRuleset(AllModesRuleset.SHORT_NAME) is RulesetInfo allModes && everyMode.Any(m => m.hardest.Count > 0))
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

        /// <summary>
        /// Whether a map is one of the Practice maps.
        /// </summary>
        public static bool IsPracticeMap(BeatmapInfo beatmap) => beatmap.BeatmapSet?.ID == SET_ID;

        /// <summary>
        /// Whether a Practice map has nothing in it yet.
        /// </summary>
        public static bool IsEmpty(BeatmapInfo practice) => practice.DifficultyName.EndsWith(nothing_yet, StringComparison.Ordinal);

        private static string nameOf(RulesetInfo ruleset, int columns, int parts, int maps)
        {
            string name = ruleset.OnlineID == 3 && columns > 0 ? $"{columns}K" : ruleset.Name.TrimStart('o', 's', 'u', '!').Trim();

            if (name.Length == 0)
                name = ruleset.Name;

            return parts == 0
                ? $"{name}: {nothing_yet}"
                : $"{name}: {"part".ToQuantity(parts)} of {"map".ToQuantity(maps)}";
        }

        private static BeatmapInfo newDifficulty(RulesetInfo ruleset, int columns) => new BeatmapInfo(ruleset, new BeatmapDifficulty { CircleSize = ruleset.OnlineID == 3 && columns > 0 ? columns : ruleset.OnlineID == 3 ? usual_columns : 5 }, new BeatmapMetadata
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
                var difficulty = newDifficulty(ruleset.Clone(), columnsOfMap(ruleset));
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
            string name = fileNameOf(difficulty);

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

        /// <summary>
        /// What a difficulty's files are named: a mania map of one key count has it in its name.
        /// </summary>
        private static string fileNameOf(BeatmapInfo difficulty)
            => difficulty.Ruleset.ShortName + (difficulty.Ruleset.OnlineID == 3 && difficulty.ID != idOf(difficulty.Ruleset, 0) ? difficulty.Difficulty.CircleSize : string.Empty);

        /// <summary>
        /// The key count in the ID of a mode's Practice map: 0 for mania, whose one map has every key layout.
        /// </summary>
        private static int columnsOfMap(RulesetInfo ruleset) => ruleset.OnlineID == 3 ? 0 : usual_columns;

        /// <summary>
        /// Takes away the mania Practice maps of one key count each, from before the one of every key layout (2026-12-19: "bro i have like 5 practice maps for mania", "i sayed 1").
        /// </summary>
        private void removeOneLayoutMaps(RulesetInfo ruleset)
        {
            var old = currentSet()?.Beatmaps.Where(b => b.Ruleset.OnlineID == ruleset.OnlineID && b.ID != idOf(ruleset, columnsOfMap(ruleset))).ToList();

            if (old == null || old.Count == 0)
                return;

            waitWhilePlaying();

            realm.Write(r =>
            {
                if (r.Find<BeatmapSetInfo>(SET_ID) is not BeatmapSetInfo set)
                    return;

                foreach (var info in old)
                {
                    if (r.Find<BeatmapInfo>(info.ID) is not BeatmapInfo live)
                        continue;

                    string name = fileNameOf(live);

                    foreach (var usage in set.Files.Where(f => f.Filename == $"{name}.osu" || f.Filename == $"{name}.wav").ToList())
                    {
                        replaced.Enqueue(usage.File.Hash);
                        set.Files.Remove(usage);
                    }

                    set.Beatmaps.Remove(live);
                    r.Remove(live);
                }

                set.Hash = string.Concat(set.Beatmaps.Select(b => b.Hash)).ComputeSHA2Hash();
            });

            Logger.Log($"[practice] {ruleset.Name}: one map of every key layout now, instead of {string.Join(", ", old.Select(b => b.DifficultyName))}");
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

        /// <summary>
        /// Whether only the map played next is made, while the player waits for it: then a shape catalog learnt from an older record will do.
        /// </summary>
        private volatile bool inRound;

        /// <summary>
        /// How many parts later one the player misses comes again, by their own record.
        /// </summary>
        private volatile int comesAgainAfter = MissedPartsReturn.USUAL;

        /// <summary>
        /// How much of the map that's being made was played already, in milliseconds of its song (<see cref="NextRound"/>).
        /// </summary>
        private double alreadyPlayed;

        private YesterdayRecord? yesterdays;

        private SameDayTrial? sameDayTrial;

        private WornRecord? worn;

        // Asked by the player's thread as well.
        private SameDayTrial sameDay => LazyInitializer.EnsureInitialized(ref sameDayTrial, () => new SameDayTrial(storage));

        /// <param name="onlyColumns">The key count of the only map of the ruleset to make (-1 for none), or null for all of them.</param>
        private (RulesetInfo ruleset, List<PracticeSpots.Spot> hardest, IEnumerable<PracticeSpots.Spot> filling, double? length, Sources sources) update(RulesetInfo ruleset, IReadOnlyList<string> record, int? onlyColumns = null)
        {
            var instance = ruleset.CreateInstance();
            var sources = new Sources(this, instance, record);
            var effort = instance.CreateModFromAcronym("RO") as ModRewind;

            sources.LateJumps = LateJumpSpeed(record, ruleset.ShortName, instance, hash =>
            {
                waitWhilePlaying();
                return sources.Open(hash);
            });

            if (sources.LateJumps is double late)
                Logger.Log($"[practice] {ruleset.Name}: new layouts get jumps of {late:N1} radii a second at least, where the hand is late");

            var spots = new PracticeSpots(record, ruleset.ShortName, ruleset.OnlineID, hash =>
            {
                waitWhilePlaying();
                return sources.Open(hash);
            }, effort == null ? null : effort.MeasureEffort)
            {
                CatalogStorage = storage,
            };

            sources.Spots = spots;

            var today = PracticeHistory.DayOf(DateTime.UtcNow);

            sources.CountIn = spots.CountIn();
            Logger.Log($"[practice] {ruleset.Name}: parts start {(sources.CountIn is int beats ? $"{beats} beats" : "a measure")} before their first note; {spots.CountInSays}");

            // How likely each part is missed at its first try (2026-12-20, "the objective its perfect prediction"): learnt once for each record, from every ruleset.
            var chances = PartPrediction.For(record).In(ruleset.ShortName);
            Logger.Log($"[practice] {ruleset.Name}: predicting parts: {chances.Says}");

            // Those practised so often that others teach more, of which half rest: before anything else could bring them back.
            var all = spots.Find();

            if (chances.Chooses)
            {
                all = PracticeSpots.WithRests(all.Select(chances.With).ToList(), today, lengthOf, spots.LengthToFinish);

                if (all.Any(s => s.Rests != null))
                {
                    Logger.Log($"[practice] {ruleset.Name}: {all.Count(s => s.Rests != null)} spots were practised so often that others teach more now, {all.Count(s => s.Rests == true)} of them rest today");
                    (worn ??= new WornRecord(storage)).Write(ruleset.ShortName, today, all);
                }
            }

            var found = sameDay.Draw(ruleset.ShortName, today, spots.StuckYesterday(all.Where(s => s.Rests != true).ToList(), today)).Concat(all.Where(s => s.Rests == true)).ToList();
            double? length = spots.LengthToFinish;

            // Some of it was played already: what's left. Without a length to go by, one part more.
            if (alreadyPlayed > 0)
            {
                length = Math.Max(0, (length ?? 0) - alreadyPlayed);

                if (length > 0)
                    nothingLeft = false;
            }

            if (found.Any(s => s.Yesterday != null))
            {
                Logger.Log($"[practice] {ruleset.Name}: {found.Count(s => s.Yesterday != null)} spots stuck at the last day, {found.Count(s => s.Yesterday == true)} of them come first");
                (yesterdays ??= new YesterdayRecord(storage)).Write(ruleset.ShortName, today, found);
            }

            var catalog = spots.Catalog(mayBeOlder: inRound);

            if (written.GetValueOrDefault(ruleset.ShortName) != catalog)
                toWrite[ruleset.ShortName] = (ruleset, catalog);

            // With nothing else to learn, like on a player's first day, they come back all the same: an empty map teaches nothing.
            if (PracticeSpots.Hardest(found, today, chances).Count == 0)
                found = found.Select(s => s.Waits(today) ? s with { SameDay = null, Rests = null } : s).ToList();

            // They're in no map today, and nothing else may bring them back either.
            sources.Waiting = found.Where(s => s.Waits(today)).ToList();

            if (found.Any(s => s.WasMissedOn(today)))
                Logger.Log($"[practice] {ruleset.Name}: {found.Count(s => s.WasMissedOn(today))} spots missed at the first try today, {sources.Waiting.Count(s => s.Rests != true)} of them wait for tomorrow, {found.Count(s => s.Due)} come back first");

            var toLearn = found.ToLookup(columnsOf);
            var hardest = toLearn.ToDictionary(g => g.Key, g => thatFit(PracticeSpots.Hardest(g.ToList(), chances: chances).Select(sources.OpenToChange).OfType<PracticeMapBuilder.Source>()));
            int spotsInMap = hardest.Sum(h => h.Value.Count);
            var shaped = forShapes(ruleset, spots, found, spotsInMap, sources).ToList();
            var patterns = shaped.Concat(forHabits(ruleset, spots, found.Concat(shaped).ToList(), spotsInMap + shaped.Count, sources)).ToLookup(columnsOf);

            var kept = currentSet()!.Beatmaps.Where(b => b.Ruleset.OnlineID == ruleset.OnlineID).Select(b => ruleset.OnlineID == 3 ? (int)b.Difficulty.CircleSize : usual_columns);
            var layouts = toLearn.Select(g => g.Key).Concat(patterns.Select(g => g.Key)).ToHashSet().Order().ToList();

            // Then the places where the player's timing is off, where a hit that isn't the best counts as missing: after the parts for misses, in what's left of the length
            // (2026-12-20, "do all of them" to "Accuracy, not only misses"). Never where one of those is. A layout with only these has its turn too.
            var forMisses = hardest.Values.SelectMany(h => h.Select(s => s.Spot)).Concat(patterns.SelectMany(p => p)).Concat(sources.Waiting).ToList();
            var timing = spots.TimingSpots(PracticeSpots.NotesOf(storage, ruleset.ShortName), forMisses).ToLookup(columnsOf);
            layouts = layouts.Union(timing.Select(g => g.Key)).Order().ToList();

            // Mania: one map of every key layout, which switches to each part's own (2026-12-19: "i want just 1 map that switches when a section its finished to the key layout
            // of the section"). The key layouts take turns, so none waits for the others.
            if (ruleset.OnlineID == 3 && onlyColumns != -1)
            {
                removeOneLayoutMaps(ruleset);

                var parts = thatFit(backFirst(TakeTurns(layouts.Select(c => likeliestFirst(patterns[c].Select(withChance).Select(sources.OpenToChange).OfType<PracticeMapBuilder.Source>()
                                                                                            .Concat(hardest.GetValueOrDefault(c) ?? new List<PracticeMapBuilder.Source>())))), p => p.Spot));
                parts = withTiming(parts, TakeTurns(layouts.Select(c => timing[c])));
                var stuckHere = parts.Select(p => p.Spot).Where(s => s.Chosen == null).ToList();
                stuckHere.AddRange(timingLeft(parts.Select(p => p.Spot), layouts.SelectMany(c => timing[c])));
                double taken = parts.Sum(PracticeMapBuilder.LengthOf);

                update(ruleset, 0, foundationsFor(ruleset, parts, sources), parts.Concat(!FillsUp ? Enumerable.Empty<PracticeMapBuilder.Source>()
                                                    : filling(TakeTurns(layouts.Select(c => fillingSpots(ruleset, spots, toLearn[c].ToList(), stuckHere.Where(s => columnsOf(s) == c).ToList(),
                                                        s => columnsOf(s) == c, chances))), sources, taken, length)).ToList(),
                    found.ToList(), sources, chances.Chooses);
            }

            foreach (int columns in ruleset.OnlineID == 3 ? Enumerable.Empty<int>() : toLearn.Select(g => g.Key).Concat(patterns.Select(g => g.Key)).Concat(kept).ToHashSet())
            {
                if (onlyColumns != null && columns != onlyColumns)
                    continue;

                var parts = thatFit(likeliestFirst(patterns[columns].Select(withChance).Select(sources.OpenToChange).OfType<PracticeMapBuilder.Source>()
                                                                    .Concat(hardest.GetValueOrDefault(columns) ?? new List<PracticeMapBuilder.Source>())));
                parts = withTiming(parts, timing[columns]);
                var stuckHere = parts.Select(p => p.Spot).Where(s => s.Chosen == null).ToList();
                stuckHere.AddRange(timingLeft(parts.Select(p => p.Spot), timing[columns]));
                double taken = parts.Sum(PracticeMapBuilder.LengthOf);

                update(ruleset, columns, foundationsFor(ruleset, parts, sources), parts.Concat(!FillsUp ? Enumerable.Empty<PracticeMapBuilder.Source>()
                                                          : filling(fillingSpots(ruleset, spots, toLearn[columns].ToList(), stuckHere, s => ruleset.OnlineID != 3 || columnsOf(s) == columns, chances),
                                                              sources, taken, length)).ToList(),
                    toLearn[columns].ToList(), sources, chances.Chooses);
            }

            // For the map of every mode: every key layout, taking turns (it switches between them as between modes).
            // Only the spots: building this mode's own map moved the notes of what it opened.
            // Its rounds go on without end, so each one builds on the one before: first parts of other maps with what the player misses most, then what wasn't passed at the
            // first try the last time. A mode with nothing stuck still has those parts, so no round is of one mode only.
            var stuckOf = layouts.ToDictionary(c => c, c => (hardest.GetValueOrDefault(c) ?? new List<PracticeMapBuilder.Source>()).Select(s => s.Spot).ToList());
            var forEveryMode = new List<PracticeSpots.Spot>();
            var fillingOfEveryMode = Enumerable.Empty<PracticeSpots.Spot>();

            // The parts chosen by their note shapes first, as in each mode's own map: they're missed most (2026-12-20, "the objective its perfect prediction": in the record
            // they were passed at the first try 14% of the time in osu!, the spots stuck at 33%). A spot passed at the first try the last time isn't there (see PracticeSpots.Hardest).
            // Once the prediction chooses, both together, the likeliest to be missed first.
            if (chances.Chooses)
                forEveryMode.AddRange(TakeTurns(layouts.Select(c => patterns[c].Select(withChance).Concat(stuckOf[c]).OrderByDescending(s => s.Order ?? double.PositiveInfinity))));
            else
            {
                forEveryMode.AddRange(TakeTurns(layouts.Select(c => patterns[c].Select(withChance))));
                forEveryMode.AddRange(TakeTurns(layouts.Select(c => stuckOf[c])));
            }

            forEveryMode = backFirst(forEveryMode, s => s).ToList();

            // Then the places for timing, as in each mode's own map, and they come back in what fills it up as the spots do.
            var timingOfEveryMode = layouts.ToDictionary(c => c, c => timingLeft(forEveryMode, timing[c]).ToList());
            forEveryMode.AddRange(TakeTurns(layouts.Select(c => timingOfEveryMode[c])));

            foreach (int c in layouts)
                stuckOf[c].AddRange(timingOfEveryMode[c]);

            if (FillsUp)
                fillingOfEveryMode = TakeTurns(layouts.Select(c => fillingSpots(ruleset, spots, toLearn[c].ToList(), stuckOf[c], s => ruleset.OnlineID != 3 || columnsOf(s) == c, chances)));

            return (ruleset, forEveryMode, fillingOfEveryMode, length, sources);

            int columnsOf(PracticeSpots.Spot spot) => PracticeMapUpdater.columnsOf(sources.Open(spot.Map)!.Playable);

            double lengthOf(PracticeSpots.Spot spot)
            {
                waitWhilePlaying();
                return sources.Open(spot.Map) is PracticeSpots.Map map ? PracticeMapBuilder.LengthOf(new PracticeMapBuilder.Source(spot, map.Playable, 0, sources.CountIn)) : 0;
            }

            // The prediction knows nothing about habits, so it would put the parts for those last, where they're never played.
            PracticeSpots.Spot withChance(PracticeSpots.Spot spot) => spot.Sliders || spot.Leaving ? spot : chances.With(spot);

            // Once the prediction chooses, the likeliest to be missed first, so what fits in the map is what's likeliest missed. One without a chance was put in by another rule: first.
            IEnumerable<PracticeMapBuilder.Source> likeliestFirst(IEnumerable<PracticeMapBuilder.Source> all)
                => backFirst(chances.Chooses ? all.OrderByDescending(s => s.Spot.Order ?? double.PositiveInfinity) : all, s => s.Spot);

            // What the player got stuck at the day before, or earlier today, comes before everything else, so it always fits and it's what they get to (half of the plays end within three parts).
            static IEnumerable<T> backFirst<T>(IEnumerable<T> all, Func<T, PracticeSpots.Spot> spotOf) => all.OrderBy(t => spotOf(t).Turn);

            // After the parts for misses, the places for timing that fit in what's left of the map's length, never where one of those is.
            List<PracticeMapBuilder.Source> withTiming(List<PracticeMapBuilder.Source> before, IEnumerable<PracticeSpots.Spot> timingSpots)
                => thatFit(before.Concat(timingLeft(before.Select(p => p.Spot), timingSpots).Select(sources.OpenToChange).OfType<PracticeMapBuilder.Source>()));

            // The places for timing that aren't in a map, nor where one of its parts is: they come in what fills it up.
            static IEnumerable<PracticeSpots.Spot> timingLeft(IEnumerable<PracticeSpots.Spot> inMap, IEnumerable<PracticeSpots.Spot> timingSpots)
            {
                var there = inMap.ToList();
                return timingSpots.Where(t => !overlaps(there, t)).ToList();
            }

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
        /// Whether a Practice map with less to learn than the player gets through is filled up (<see cref="filling"/>). Off only in tests that look at the parts alone.
        /// </summary>
        public bool FillsUp { get; init; } = true;

        /// <summary>
        /// What comes after the parts when they're less than the player gets through, up to that length (2026-12-28: "just remove endless from the end of the practice map", it went on for 15 minutes).
        /// Chosen as it was for that (2026-12-18: "use the data we have to generate paterns that are made to maximum learning",
        /// and then "the part just repeats", "it should not chose based on labels but actual patern"): new parts of the player's own maps, never the same twice,
        /// made of the shapes of notes they miss most beyond what the speed explains (<see cref="ShapeCatalog"/>). Between them, the parts they're stuck at come back,
        /// as many times as they miss them for each pass. Every one with the notes put somewhere else by the mod Random, so it's the skill and never notes to remember.
        /// </summary>
        /// <param name="upTo">How long the map gets, in milliseconds of its song. Nothing comes after the parts without it.</param>
        private IEnumerable<PracticeMapBuilder.Source> filling(IEnumerable<PracticeSpots.Spot> spots, Sources sources, double taken, double? upTo)
        {
            foreach (var spot in spots)
            {
                waitWhilePlaying();

                if (sources.OpenToChange(spot) is not PracticeMapBuilder.Source source)
                    continue;

                taken += PracticeMapBuilder.LengthOf(source);

                if (upTo == null || taken > upTo)
                    yield break;

                yield return source;
            }
        }

        /// <inheritdoc cref="filling"/>
        /// <param name="ruleset">The ruleset.</param>
        /// <param name="spots">What the player has to learn.</param>
        /// <param name="found">All of that.</param>
        /// <param name="stuck">The spots in the map.</param>
        /// <param name="fits">Whether a part of another map fits in it, like by its number of keys.</param>
        /// <param name="chances">How likely each part is missed at its first try (<see cref="PartPrediction"/>).</param>
        private IEnumerable<PracticeSpots.Spot> fillingSpots(RulesetInfo ruleset, PracticeSpots spots, IReadOnlyList<PracticeSpots.Spot> found, IReadOnlyList<PracticeSpots.Spot> stuck,
                                                             Func<PracticeSpots.Spot, bool> fits, PartPrediction.Chances? chances = null)
        {
            var used = new List<PracticeSpots.Spot>();
            int turn = 0;

            // Catch has no Random.
            bool placed = ruleset.OnlineID != 2;

            // Those that wait for tomorrow when they're missed are in the map only once: it's made before that's known.
            return Mix(newParts(ruleset, spots, found, stuck, used, fits, placed, chances).Select(part => placed ? withRandom(part, ++turn) : part), Again(ruleset, stuck.Where(s => s.SameDay != false).ToList(), chances?.Chooses == true));
        }

        /// <summary>
        /// How many jumps missed short of their circle it takes to say how fast the hand is late, and how many of the latest count.
        /// </summary>
        private const int least_late_jumps = 10, most_late_jumps = 100;

        /// <summary>
        /// How fast the jumps are that the player's hand doesn't get to in time, in radii per second: the middle one of the latest jumps missed short of their circle,
        /// with the click on time and the cursor still on the way (2026-12-21, the player's replays: 41% of aim misses, most of them on jumps of 6 radii or more).
        /// In real time, at the speed each was played at. Null if there are too few of them, or the ruleset has no jumps.
        /// </summary>
        /// <remarks>
        /// New layouts in the practice map get jumps at least this fast (<see cref="Ruleset.PlaceJumps"/>): where the hand falls behind is what it has to practise,
        /// and the easy jumps of a part taught it nothing new.
        /// </remarks>
        internal static double? LateJumpSpeed(IReadOnlyList<string> record, string ruleset, Ruleset instance, Func<string, PracticeSpots.Map?> open)
        {
            var maps = new Dictionary<string, string>();
            var speeds = new List<double>();

            foreach (string line in record)
            {
                try
                {
                    if (line.Contains("\"t\":\"play\"", StringComparison.Ordinal))
                    {
                        var play = JObject.Parse(line);

                        if ((string?)play["ruleset"] == ruleset && (string?)play["id"] is string id && (string?)play["map"] is string map)
                            maps[id] = map;

                        continue;
                    }

                    // A slider left is measured in follow circles, and not by the jump to it.
                    if (!line.Contains("\"aimKind\":\"short\"", StringComparison.Ordinal) || line.Contains("\"aimSlider\":true", StringComparison.Ordinal))
                        continue;

                    var rewind = JObject.Parse(line);

                    if ((string?)rewind["t"] != "rewind" || (string?)rewind["id"] is not string playId || !maps.TryGetValue(playId, out string? hash) || (double?)rewind["missed"] is not double missed)
                        continue;

                    if (open(hash) is not PracticeSpots.Map opened || instance.JumpTo(opened.Playable, missed) is not var (distance, gap) || distance < 2 || gap <= 0)
                        continue;

                    speeds.Add(distance / gap * 1000 * ((double?)rewind["speed"] ?? 1));
                }
                catch (Newtonsoft.Json.JsonException)
                {
                }
            }

            if (speeds.Count < least_late_jumps)
                return null;

            var latest = speeds.TakeLast(most_late_jumps).Order().ToList();
            return Math.Round(latest[latest.Count / 2]);
        }

        /// <summary>
        /// One of each in turn, until all of them are used up.
        /// </summary>
        internal static IEnumerable<T> TakeTurns<T>(IEnumerable<IEnumerable<T>> all)
        {
            var turns = all.Select(a => a.GetEnumerator()).ToList();

            try
            {
                while (turns.Count > 0)
                {
                    foreach (var turn in turns.ToList())
                    {
                        if (turn.MoveNext())
                            yield return turn.Current;
                        else
                        {
                            turn.Dispose();
                            turns.Remove(turn);
                        }
                    }
                }
            }
            finally
            {
                foreach (var turn in turns)
                    turn.Dispose();
            }
        }

        /// <summary>
        /// One new part, then a spot the player is stuck at, and so on, until there's neither. The new one first: it was chosen to prepare those (2026-12-23).
        /// </summary>
        /// <param name="fresh">The new parts.</param>
        /// <param name="stuckAgain">The spots, as often as they come back.</param>
        internal static IEnumerable<PracticeSpots.Spot> Mix(IEnumerable<PracticeSpots.Spot> fresh, IEnumerable<PracticeSpots.Spot> stuckAgain)
        {
            using var parts = fresh.GetEnumerator();
            using var stuck = stuckAgain.GetEnumerator();

            while (true)
            {
                bool any = false;

                if (parts.MoveNext())
                {
                    any = true;
                    yield return parts.Current;
                }

                if (stuck.MoveNext())
                {
                    any = true;
                    yield return stuck.Current;
                }

                if (!any)
                    yield break;
            }
        }

        /// <summary>
        /// Parts of the player's maps they'd miss most at on the first try (<see cref="PracticeSpots.ShapedParts"/>), about as hard as what they play, from maps not used yet:
        /// the most missed out of each few maps looked through, so it goes on for long without looking through all of them first.
        /// </summary>
        /// <param name="stuck">The spots in the map: of the better half, what prepares those best comes first (<see cref="PatternChain"/>).</param>
        /// <param name="placed">Whether Random will put the notes elsewhere.</param>
        /// <param name="chances">How likely each is missed at its first try: each gets its chance, and once that chooses, the likeliest of those that prepare as much come first.</param>
        private IEnumerable<PracticeSpots.Spot> newParts(RulesetInfo ruleset, PracticeSpots spots, IReadOnlyList<PracticeSpots.Spot> found, IReadOnlyList<PracticeSpots.Spot> stuck,
                                                         List<PracticeSpots.Spot> used,
                                                         Func<PracticeSpots.Spot, bool> fits, bool placed, PartPrediction.Chances? chances = null)
        {
            if (spots.StarsPlayed is not var (easiest, hardest))
                yield break;

            int notes = Math.Clamp(spots.UsualNotes(found), 5, 30);
            string[] maps = mapsToLookThrough(ruleset, easiest, hardest);
            var goals = stuck.Where(s => !s.Timing).Select(s => spots.PieceOf(s)).ToList();

            foreach (string[] some in maps.Chunk(maps_to_look_through))
            {
                var parts = new List<(PracticeSpots.Spot spot, double misses)>();

                foreach (string map in some)
                {
                    waitWhilePlaying();

                    // A few of each map: far fewer maps to open, and to read the songs of.
                    parts.AddRange(spots.ShapedParts(map, notes, placed).Where(p => !overlaps(found, p.spot) && fits(p.spot)).Take(parts_of_a_map));
                }

                // The better half. Never what's there already.
                var better = parts.OrderByDescending(p => p.misses).Take((parts.Count + 1) / 2).Select(p => chances?.With(p.spot) ?? p.spot);

                if (chances?.Chooses == true)
                    better = better.OrderByDescending(s => s.Predicted ?? 0);

                foreach (var part in PatternChain.MostHelpfulFirst(better, goals, s => spots.PieceOf(s)))
                {
                    if (overlaps(used, part))
                        continue;

                    used.Add(part);
                    yield return part;
                }
            }
        }

        private const int parts_of_a_map = 3;

        private static bool overlaps(IEnumerable<PracticeSpots.Spot> spots, PracticeSpots.Spot spot) => spots.Any(s => s.Map == spot.Map && s.Start <= spot.End && s.End >= spot.Start);

        private string[] mapsToLookThrough(RulesetInfo ruleset, double easiest, double hardest)
        {
            string[] maps = realm.Run(r => r.All<BeatmapInfo>().Where(b => b.StarRating >= easiest && b.StarRating <= hardest && !b.Hidden)
                                            .AsEnumerable()
                                            .Where(b => b.Ruleset.OnlineID == ruleset.OnlineID && b.BeatmapSet is BeatmapSetInfo set && !set.DeletePending && set.ID != SET_ID)
                                            .Select(b => b.MD5Hash).ToArray());

            Random.Shared.Shuffle(maps);
            return maps;
        }

        private static PracticeSpots.Spot withRandom(PracticeSpots.Spot spot, int turn)
            => spot with { Random = new RandomPlacement(spot.Map, $"{{\"seed\":{(uint)HashCode.Combine(spot.Map, spot.Start, spot.Tries, turn) % 1_000_000}}}"), NewLayout = true };

        /// <summary>
        /// How many times a spot comes back in one map: as often as it's missed for each pass.
        /// </summary>
        /// <param name="missed">How likely it's missed at its first try.</param>
        internal static int TimesAgain(double missed) => (int)Math.Ceiling(missed / Math.Max(1 - missed, 1e-6) - 1e-9);

        /// <summary>
        /// The spots again, as many times as they're missed for each pass. Not one passed at the first try the last time it came: that's passed again half the time.
        /// </summary>
        /// <param name="ruleset">The ruleset: catch has no Random.</param>
        /// <param name="spots">The spots in the map.</param>
        /// <param name="byChance">Whether the predicted chance of a miss chooses (<see cref="PartPrediction"/>): then each comes as many times as it's predicted to be missed for each
        /// pass, and one passed the last time is only here because that let it back in (see <see cref="PracticeSpots.LikeliestMissed"/>).</param>
        /// <remarks>
        /// The places for timing come after all the spots for misses, however likely they're missed: they're as likely as the share of hits that aren't the best says, which isn't a miss
        /// (2026-12-20: Endless had them first, each again up to 45 times, and "the circles required SS presses nearly to count as hit").
        /// </remarks>
        internal static IEnumerable<PracticeSpots.Spot> Again(RulesetInfo ruleset, IReadOnlyList<PracticeSpots.Spot> spots, bool byChance = false)
            => again(ruleset, spots.Where(s => !s.Timing).ToList(), byChance).Concat(again(ruleset, spots.Where(s => s.Timing).ToList(), byChance));

        private static IEnumerable<PracticeSpots.Spot> again(RulesetInfo ruleset, IReadOnlyList<PracticeSpots.Spot> spots, bool byChance)
        {
            int[] times = spots.Select(s =>
            {
                if (byChance && s.Predicted is double missed)
                    return TimesAgain(missed);

                if (s.PassedOnLastDay)
                    return 0;

                double chance = (s.Passed + 1d) / (s.Tries + 2);
                return (int)Math.Ceiling((1 - chance) / chance);
            }).ToArray();

            for (int turn = 1; turn <= times.DefaultIfEmpty(0).Max(); turn++)
            {
                for (int i = 0; i < spots.Count; i++)
                {
                    if (times[i] >= turn)
                    {
                        // Only the first time at it comes first.
                        yield return (ruleset.OnlineID == 2 ? spots[i] : withRandom(spots[i], turn)) with { Yesterday = null, Due = false };
                    }
                }
            }
        }

        /// <summary>
        /// The map of every mode: the hardest parts of each, taking turns, as long as the player usually plays.
        /// What's in it is chosen only by what's hard for the player in that mode, never by a kind of mistake.
        /// </summary>
        private void updateAllModes(RulesetInfo allModes, IReadOnlyList<(RulesetInfo ruleset, List<PracticeSpots.Spot> hardest, IEnumerable<PracticeSpots.Spot> filling, double? length, Sources sources)> modes)
        {
            double? length = modes.Select(m => m.length).Where(l => l != null).DefaultIfEmpty(null).Max();
            var parts = new List<(PracticeMapBuilder.Source source, RulesetInfo ruleset)>();
            var foundations = new List<(PracticeMapBuilder.Source source, PracticeSpots.Spot before, RulesetInfo ruleset)>();
            double taken = 0;

            // One of each mode in turn, the hardest first, until there's no more room. Then what fills it up, also taking turns.
            var queues = modes.Select(m => (mode: m, spots: m.hardest.AsEnumerable().GetEnumerator())).ToList();
            var fillingTurns = modes.Select(m => (mode: m, spots: m.filling.GetEnumerator())).ToList();

            try
            {
                foreach (var turns in new[] { queues, fillingTurns })
                {
                    // What's in it is known then: each mode's parts, where that mode's turns are, so that each comes after what prepares it.
                    if (turns == fillingTurns)
                    {
                        inChains();
                        findFoundations();
                    }

                    // Only filled up with something to end at.
                    if (turns == fillingTurns && length == null)
                        break;

                    while (turns.Count > 0)
                    {
                        foreach (var queue in turns.ToList())
                        {
                            if (!queue.spots.MoveNext())
                            {
                                turns.Remove(queue);
                                continue;
                            }

                            waitWhilePlaying();

                            if (queue.mode.sources.OpenToChange(queue.spots.Current) is not PracticeMapBuilder.Source source)
                                continue;

                            double takes = PracticeMapBuilder.LengthOf(source);

                            if (parts.Count > 0 && taken + takes > length)
                            {
                                if (turns == fillingTurns)
                                    goto full;

                                // On to what fills it up.
                                turns.Clear();
                                break;
                            }

                            taken += takes;
                            parts.Add((source, queue.mode.ruleset));
                        }
                    }
                }
            }
            finally
            {
                foreach (var queue in queues.Concat(fillingTurns))
                    queue.spots.Dispose();
            }

            full:
            if (parts.Count == 0)
                return;

            // Each mode keeps its turns, so a part of it comes again after its share of the parts in between.
            inEveryMode((_, here) => MissedPartsReturn.Arrange(here, (int)Math.Ceiling((double)comesAgainAfter * here.Count / parts.Count), s => s.Spot,
                playedBefore.Where(p => here.Any(s => PartPrediction.IsMostlySame(p, s.Spot.Map, s.Spot.Start, s.Spot.End))).ToList()));

            foreach (var (source, comesBefore, ruleset) in foundations)
                parts.Insert(Math.Max(0, parts.FindIndex(p => p.ruleset.Equals(ruleset) && p.source.Spot == comesBefore)), (source, ruleset));

            foreach (var mode in modes)
            {
                var asked = askedIn(mode.ruleset, parts.Where(p => p.ruleset.Equals(mode.ruleset)).Select(p => p.source).ToList(), mode.sources);

                for (int i = 0; i < parts.Count; i++)
                {
                    if (asked.TryGetValue(parts[i].source, out var spot))
                        parts[i] = (parts[i].source with { Spot = spot }, parts[i].ruleset);
                }
            }

            // The places for timing stay after the ones for misses.
            void inChains() => inEveryMode((sources, here) => new[] { false, true }.SelectMany(timing => PatternChain.Order(here.Select(s => s.Spot).Where(s => s.Timing == timing), sources.PiecesOf(here)))
                                                                                   .Select(spot => here.First(s => s.Spot == spot)).ToList());

            void inEveryMode(Func<Sources, IReadOnlyList<PracticeMapBuilder.Source>, IReadOnlyList<PracticeMapBuilder.Source>> order)
            {
                foreach (var mode in modes)
                {
                    int[] turns = Enumerable.Range(0, parts.Count).Where(i => parts[i].ruleset.Equals(mode.ruleset)).ToArray();
                    var ordered = order(mode.sources, turns.Select(i => parts[i].source).ToList());

                    for (int i = 0; i < turns.Length; i++)
                        parts[turns[i]] = (ordered[i], mode.ruleset);
                }
            }

            void findFoundations()
            {
                foreach (var mode in modes)
                {
                    foreach (var (source, before) in foundationsFor(mode.ruleset, parts.Where(p => p.ruleset.Equals(mode.ruleset)).Select(p => p.source).ToList(), mode.sources))
                    {
                        foundations.Add((source, before, mode.ruleset));
                        taken += PracticeMapBuilder.LengthOf(source);
                    }
                }
            }

            var difficulty = currentSet()!.Beatmaps.FirstOrDefault(b => b.ID == idOf(allModes, 0));
            var before = partsOf(difficulty);

            if (difficulty != null && before.Select(p => (p.Map, p.Start, p.Foundation, shown(p.Accuracy), p.Hidden, p.Yesterday, p.Due, p.AccurateAfterMiss)).ToHashSet()
                                            .SetEquals(parts.Select(p => p.source.Spot).Select(s => (s.Map, s.Start, s.Foundation, shown(s.Accuracy), s.Hidden, s.Yesterday, s.Due, s.AccurateAfterMiss))))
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

        /// <summary>
        /// The easy parts that parts of a map are built on, which have to be done perfectly (<see cref="PracticeSpots.Foundations"/>), each with the part it comes before.
        /// </summary>
        private IReadOnlyList<(PracticeMapBuilder.Source source, PracticeSpots.Spot before)> foundationsFor(RulesetInfo ruleset, IReadOnlyCollection<PracticeMapBuilder.Source> parts, Sources sources)
        {
            var result = new List<(PracticeMapBuilder.Source source, PracticeSpots.Spot before)>();

            if (sources.Spots is not PracticeSpots spots)
                return result;

            waitWhilePlaying();

            // Only in the key layouts there are.
            var layouts = parts.Select(p => columnsOf(p.Playable)).ToHashSet();

            foreach (var (foundation, before) in spots.Foundations(parts.Select(p => p.Spot).ToList(), PracticeSpots.NotesOf(storage, ruleset.ShortName),
                         s => sources.Open(s.Map) is PracticeSpots.Map map && layouts.Contains(columnsOf(map.Playable)) && !overlaps(sources.Waiting, s)))
            {
                if (sources.OpenToChange(foundation) is PracticeMapBuilder.Source source)
                    result.Add((source, before));
            }

            return result;
        }

        /// <summary>
        /// Which parts are played with the mod Hidden (<see cref="HiddenSigns"/>).
        /// </summary>
        private IReadOnlyDictionary<PracticeMapBuilder.Source, bool?> hiddenIn(RulesetInfo ruleset, IReadOnlyList<PracticeMapBuilder.Source> parts, Sources sources)
        {
            var result = new Dictionary<PracticeMapBuilder.Source, bool?>(ReferenceEqualityComparer.Instance);

            if (parts.Count == 0 || sources.Spots is not PracticeSpots spots)
                return result;

            var signs = spots.HiddenSignsOf(PracticeSpots.NotesOf(storage, ruleset.ShortName));

            foreach (var part in parts)
            {
                waitWhilePlaying();
                result[part] = spots.HiddenIn(signs, part.Spot);
            }

            Logger.Log($"[practice] {ruleset.Name}: {result.Count(p => p.Value != null)} of {parts.Count} parts have a sign for Hidden, {result.Count(p => p.Value == true)} are played with it");
            return result;
        }

        /// <summary>
        /// What's asked for in each part: with the mod Hidden or not (<see cref="hiddenIn"/>), and how accurate they have to be. Also in the map of every mode
        /// (2026-12-30: "its the hidden and accuracy for all the gamemodes as well", "then make it part of it").
        /// </summary>
        private IReadOnlyDictionary<PracticeMapBuilder.Source, PracticeSpots.Spot> askedIn(RulesetInfo ruleset, IReadOnlyList<PracticeMapBuilder.Source> parts, Sources sources)
        {
            var hidden = hiddenIn(ruleset, parts, sources);
            var accuracy = parts.Count == 0 ? null : sources.Spots?.Accuracy(PracticeSpots.NotesOf(storage, ruleset.ShortName));
            var result = new Dictionary<PracticeMapBuilder.Source, PracticeSpots.Spot>(ReferenceEqualityComparer.Instance);

            foreach (var part in parts)
            {
                waitWhilePlaying();

                var spot = part.Spot with { Hidden = hidden.GetValueOrDefault(part) };
                var (level, afterMiss) = accuracy == null ? (null, null) : sources.Spots!.AccuracyIn(accuracy, spot, part.Playable);
                result[part] = spot with { Accuracy = level, AccurateAfterMiss = afterMiss };
            }

            return result;
        }

        /// <summary>
        /// Every play changes the levels a tiny bit, which nobody could tell.
        /// </summary>
        private static int? shown(double? level) => level is double l ? PracticeAccuracy.Shown(l) : null;

        /// <summary>
        /// What the player just played, in a round they go straight on to.
        /// </summary>
        private IReadOnlyList<PracticePart> playedBefore => inRound || roundInTests ? justPlayed : Array.Empty<PracticePart>();

        private static int columnsOf(IBeatmap playable) => (playable as IBeatmapWithColumns)?.TotalColumns ?? usual_columns;

        /// <param name="ruleset">The ruleset it's for.</param>
        /// <param name="columns">How many columns it has.</param>
        /// <param name="foundations">What has to be done perfectly, each with the part it comes before (<see cref="foundationsFor"/>).</param>
        /// <param name="parts">What to put in.</param>
        /// <param name="all">Everything the player still has to learn.</param>
        /// <param name="sources">Opens the maps they're from.</param>
        /// <param name="likeliestMissedFirst">Whether the likeliest to be missed come first (<see cref="PartPrediction"/>), not what was played the longest time ago.</param>
        private void update(RulesetInfo ruleset, int columns, IReadOnlyList<(PracticeMapBuilder.Source source, PracticeSpots.Spot before)> foundations, List<PracticeMapBuilder.Source> parts, List<PracticeSpots.Spot> all, Sources sources, bool likeliestMissedFirst = false)
        {
            var difficulty = currentSet()!.Beatmaps.FirstOrDefault(b => b.ID == idOf(ruleset, columns));
            var before = partsOf(difficulty);

            var asked = askedIn(ruleset, parts.Concat(foundations.Select(f => f.source)).ToList(), sources);

            if (difficulty != null && before.Select(p => (p.Map, p.Chosen, p.Start, p.Random, p.Timing, p.Jumps, p.Foundation, shown(p.Accuracy), p.Sliders, p.Hidden, p.Leaving, p.Yesterday, p.Due, p.AccurateAfterMiss)).ToHashSet()
                                            .SetEquals(parts.Concat(foundations.Select(f => f.source)).Select(p => asked[p]).Select(s => (s.Map, s.Chosen, s.Start, s.Random, s.Timing, s.Jumps, s.Foundation, shown(s.Accuracy), s.Sliders, s.Hidden, s.Leaving, s.Yesterday, s.Due, s.AccurateAfterMiss))))
                return;

            // Catch has no Random, so a part that comes again there is the same as before.
            var left = parts.ToList();
            var inChain = PracticeMapBuilder.Arrange(parts.Select(p => p.Spot), likeliestMissedFirst, sources.PiecesOf(parts)).Select(s =>
            {
                var next = left.First(p => p.Spot == s);
                left.Remove(next);
                return next;
            }).ToList();

            var arranged = MissedPartsReturn.Arrange(inChain, comesAgainAfter, p => p.Spot, playedBefore).ToList();

            foreach (var (source, comesBefore) in foundations)
                arranged.Insert(Math.Max(0, arranged.FindIndex(p => p.Spot == comesBefore)), source);

            arranged = arranged.Select(p => p with { Spot = asked[p] }).ToList();

            // Parts with different numbers of keys: a map for each, which it switches between.
            var (beatmap, clips, total) = arranged.Select(p => PracticeMapBuilder.KeysOf(p.Playable, ruleset)).Distinct().Count() > 1
                ? PracticeMapBuilder.BuildAllModes(arranged.Select(p => (p, ruleset)).ToList(), ruleset)
                : PracticeMapBuilder.Build(arranged, ruleset);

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
                    difficulty.DifficultyName = nameOf(ruleset, columns, arranged.Count, arranged.Select(p => p.Spot.Map).Distinct().Count());
                    save(difficulty, beatmap, clips.Count > 0 ? audio : null);
                }
            }
            finally
            {
                File.Delete(file);
            }

            Logger.Log($"[practice] {difficulty.DifficultyName}, {total / 1000:N0} s, {all.Count} to learn in all, {all.Sum(s => s.Passed)} of {all.Sum(s => s.Tries)} tries passed there, "
                       + $"{parts.Sum(p => p.Spot.Passed)} of {parts.Sum(p => p.Spot.Tries)} at those in the map"
                       + string.Concat(foundations.Select(f => $"\n  SS: {f.source.Playable.Metadata.Title} {f.source.Spot.Start:N0}-{f.source.Spot.End:N0}"))
                       + string.Concat(parts.Where(p => !before.Any(b => b.Map == p.Spot.Map && b.Start == p.Spot.Start && b.Random == p.Spot.Random)).Select(p => $"\n  new: {p.Playable.Metadata.Title} {p.Spot.Start:N0}-{p.Spot.End:N0} {ShapeCatalog.DescribeCode(ruleset.OnlineID, p.Spot.Chosen)}{(p.Spot.Random == null ? string.Empty : $" random {p.Spot.Random.Settings}")}{(p.Spot.Jumps is double jumps ? $" jumps {jumps:N1} radii/s" : string.Empty)}{(p.Spot.Predicted is double chance ? $" missed {chance:P0}" : string.Empty)}"))
                       + string.Concat(before.Where(b => !all.Any(s => s.Map == b.Map && s.Start == b.Start)).Select(b => $"\n  gone: {b.Map} {b.Start:N0}-{b.End:N0}")));
        }

        private IReadOnlyList<PracticePart> partsOf(BeatmapInfo? difficulty)
            => difficulty == null ? Array.Empty<PracticePart>() : beatmaps.GetWorkingBeatmap(difficulty, true).Beatmap.PracticeParts;

        /// <summary>
        /// Parts of other maps made of the shapes of notes the player misses most beyond what the speed explains (<see cref="ShapeCatalog"/>), as many as the share of their misses
        /// those shapes account for. None when the shapes tell nothing about their misses yet.
        /// </summary>
        /// <param name="ruleset">The ruleset.</param>
        /// <param name="spots">What the player still has to learn.</param>
        /// <param name="found">All of that.</param>
        /// <param name="inMap">How many of those there's room for.</param>
        /// <param name="sources">The maps opened, of which the ones only looked through are let go.</param>
        private IEnumerable<PracticeSpots.Spot> forShapes(RulesetInfo ruleset, PracticeSpots spots, IReadOnlyList<PracticeSpots.Spot> found, int inMap, Sources sources)
        {
            if (spots.Catalog().Gain <= 0)
                return Array.Empty<PracticeSpots.Spot>();

            double share = spots.ShapesShare();
            int wanted = Math.Max(least_chosen, (int)Math.Round(inMap * share));

            Logger.Log($"[practice] {ruleset.Name}: the shapes of notes account for {share:P0} of the misses, {wanted} parts for them");

            // What's there already stays until it's been played without a miss. Parts chosen for a pattern's name before 2026-12-18 don't.
            var result = currentSet()!.Beatmaps.Where(b => b.Ruleset.OnlineID == ruleset.OnlineID).SelectMany(partsOf)
                                      .Where(p => !p.Sliders && !p.Leaving && long.TryParse(p.Chosen, out _) && beatmaps.QueryBeatmap(b => b.MD5Hash == p.Map) != null
                                                                                  && !found.Any(s => s.Map == p.Map && s.Start <= p.End && s.End >= p.Start)
                                                                                  && !spots.WasPassed(p.Map, p.Start, p.End))
                                      .Select(p => new PracticeSpots.Spot(p.Map, p.Start, p.End, default, Chosen: p.Chosen))
                                      .Take(wanted).ToList();

            if (result.Count == wanted || spots.StarsPlayed is not var (easiest, hardest))
                return result;

            // As many notes as what they get stuck at has.
            int notes = Math.Clamp(spots.UsualNotes(found), 5, 30);

            string[] maps = mapsToLookThrough(ruleset, easiest, hardest);

            var looked = maps.Where(m => !result.Any(p => p.Map == m)).Take(maps_to_look_through * (wanted - result.Count)).ToList();

            // What the player misses for (2026-12-20, "the objective its perfect prediction"): the parts go to the causes of their misses, each the most missed of its cause.
            var causes = spots.Catalog().CauseShares;
            var ofCauses = new Dictionary<string, IReadOnlyList<(PracticeSpots.Spot spot, double misses)>[]>();
            string[] named = causes.Keys.ToArray();

            var best = ByCause(causes, wanted - result.Count, cause =>
                looked.Select(m => (cause == null ? spots.ShapedParts(m, notes, false) : (ofCauses.TryGetValue(m, out var all) ? all : ofCauses[m] = spots.ShapedPartsFor(m, notes, false, named))[Array.IndexOf(named, cause)]).FirstOrDefault())
                      .Where(p => p.spot != null && !found.Any(s => s.Map == p.spot.Map && s.Start <= p.spot.End && s.End >= p.spot.Start)));

            if (causes.Count > 0)
                Logger.Log($"[practice] {ruleset.Name}: misses by cause {string.Join(", ", causes.Select(c => $"{c.Key} {c.Value:P0}"))}, new parts for them: {string.Join(", ", best.GroupBy(p => p.cause).Select(g => $"{g.Key} {g.Count()}"))}");

            // Each one stayed open until every map was made: the game reached 5.7 GB and a round failed for want of memory (2026-12-18).
            foreach (string map in looked.Where(m => !best.Any(p => p.spot.Map == m) && !found.Any(s => s.Map == m)))
                sources.Forget(map);

            Logger.Log($"[practice] {ruleset.Name}: looked through {looked.Count} maps for {wanted - result.Count} parts");

            return result.Concat(best.Select(p => p.spot)).ToList();
        }

        /// <summary>
        /// Something the player does wrong in many places, not only at one. The map has parts for it from different maps, for someone who does it and nobody else: as many as the share of their misses that
        /// is. They go once it has stopped, and each one once it went right at the first try when the player came back to it on a later day.
        /// </summary>
        /// <param name="Name">What it's called in the log.</param>
        /// <param name="IsFor">Whether a part that's in the map is for it.</param>
        /// <param name="Needed">Whether the player should practise it, by whether there are parts for it already.</param>
        /// <param name="ShareOfMisses">The share of what they miss that's because of it.</param>
        /// <param name="Maps">The maps they did it on, the most often first.</param>
        /// <param name="IsOver">Whether the part of a map from one time to another went right on a later day.</param>
        /// <param name="PartIn">The best part for it in a map with so many notes, and how often it's expected there.</param>
        /// <param name="Says">What's known about it, for the log.</param>
        private record Habit(string Name, Func<PracticePart, bool> IsFor, Func<bool, bool> Needed, double ShareOfMisses, IEnumerable<string> Maps, Func<string, double, double, bool> IsOver,
                             Func<string, int, Func<PracticeSpots.Spot, bool>, (PracticeSpots.Spot spot, double expected)?> PartIn, string Says);

        /// <summary>
        /// Parts for the player's habits: letting go of sliders with the next note right after them (<see cref="HurriedSliders"/>), and leaving a circle too late for the next one
        /// (<see cref="LateLeaving"/>).
        /// </summary>
        /// <param name="ruleset">The ruleset: only osu! has them.</param>
        /// <param name="spots">What the player still has to learn.</param>
        /// <param name="there">What's in the map already.</param>
        /// <param name="inMap">How many parts there are.</param>
        /// <param name="sources">The maps opened, of which the ones only looked through are let go.</param>
        private IReadOnlyList<PracticeSpots.Spot> forHabits(RulesetInfo ruleset, PracticeSpots spots, IReadOnlyList<PracticeSpots.Spot> there, int inMap, Sources sources)
        {
            var result = new List<PracticeSpots.Spot>();

            if (ruleset.OnlineID != 0 || spots.StarsPlayed is not var (easiest, hardest))
                return result;

            string[] played = PracticeSpots.NotesOf(storage, ruleset.ShortName).ToArray();
            var sliders = spots.Sliders(played);
            var leaving = spots.Leaving(played);

            foreach (var habit in new[]
                     {
                         new Habit("sliders", p => p.Sliders, sliders.Needed, sliders.ShareOfMisses, sliders.MapsLetGoOn, sliders.HeldOnReturn, (map, notes, fits) => spots.SliderPart(map, notes, sliders, fits), sliders.Says),
                         new Habit("leaving too late", p => p.Leaving, leaving.Needed, leaving.ShareOfMisses, leaving.MapsLeftLateOn, leaving.HitOnReturn, (map, notes, fits) => spots.LeavingPart(map, notes, leaving, fits),
                             leaving.Says),
                     })
                result.AddRange(forHabit(habit, ruleset, spots, there.Concat(result).ToList(), inMap, sources, easiest, hardest));

            return result;
        }

        private IReadOnlyList<PracticeSpots.Spot> forHabit(Habit habit, RulesetInfo ruleset, PracticeSpots spots, IReadOnlyList<PracticeSpots.Spot> there, int inMap, Sources sources, double easiest,
                                                           double hardest)
        {
            var result = new List<PracticeSpots.Spot>();
            var before = currentSet()!.Beatmaps.Where(b => b.Ruleset.OnlineID == ruleset.OnlineID).SelectMany(partsOf).Where(habit.IsFor).ToList();

            if (!habit.Needed(before.Count > 0))
            {
                Logger.Log($"[practice] {ruleset.Name}: no parts for {habit.Name} needed, {habit.Says}");
                return result;
            }

            int wanted = Math.Max(1, (int)Math.Round(inMap * habit.ShareOfMisses));

            result.AddRange(before.Where(p => beatmaps.QueryBeatmap(b => b.MD5Hash == p.Map) != null && !habit.IsOver(p.Map, p.Start, p.End))
                                  .Select(p => new PracticeSpots.Spot(p.Map, p.Start, p.End, default, Chosen: p.Chosen, Sliders: p.Sliders, Leaving: p.Leaving))
                                  .Where(p => !overlaps(there, p)).Take(wanted));

            if (result.Count < wanted)
            {
                int notes = Math.Clamp(spots.UsualNotes(there), 5, 30);

                // Where they did it, and as many maps more as are looked through for another part.
                string[] looked = habit.Maps.Concat(mapsToLookThrough(ruleset, easiest, hardest).Take(maps_to_look_through)).Distinct().Where(m => result.All(p => p.Map != m)).ToArray();
                var found = new List<(PracticeSpots.Spot spot, double expected)>();

                foreach (string map in looked)
                {
                    waitWhilePlaying();

                    if (habit.PartIn(map, notes, p => !overlaps(there, p)) is var (spot, expected))
                        found.Add((spot, expected));
                }

                // One from each song: the same notes are often in several of its maps, and the habit has to go in more than one place.
                var songs = result.Select(p => songOf(p.Map)).ToHashSet();
                result.AddRange(found.OrderByDescending(p => p.expected).Where(p => songs.Add(songOf(p.spot.Map))).Take(wanted - result.Count).Select(p => p.spot).ToList());

                foreach (string map in looked.Where(m => !result.Any(p => p.Map == m) && !there.Any(s => s.Map == m)))
                    sources.Forget(map);
            }

            Logger.Log($"[practice] {ruleset.Name}: {result.Count} parts for {habit.Name}, {habit.Says}");
            return result;

            string songOf(string map) => beatmaps.QueryBeatmap(b => b.MD5Hash == map)?.Metadata.Title is { Length: > 0 } title ? title : map;
        }

        /// <summary>
        /// Parts chosen by their shapes for the causes the player misses for, in the shares of those causes among their misses (<see cref="ShapeCatalog.CauseShares"/>),
        /// each the most missed of its cause. In turns, so the shares stay when the map has room for only the first ones. With no cause recorded, the most missed.
        /// </summary>
        /// <param name="shares">The share of each cause.</param>
        /// <param name="wanted">How many parts.</param>
        /// <param name="candidates">The parts there are for a cause (null for all misses), with the misses of that cause expected there.</param>
        internal static List<(PracticeSpots.Spot spot, double misses, string? cause)> ByCause(IReadOnlyDictionary<string, double> shares, int wanted,
                                                                                           Func<string?, IEnumerable<(PracticeSpots.Spot spot, double misses)>> candidates)
        {
            // Every play before 2026-12-20: as it always chose.
            if (shares.Count == 0 || wanted <= 0)
                return candidates(null).OrderByDescending(p => p.misses).Take(Math.Max(0, wanted)).Select(p => (p.spot, p.misses, (string?)null)).ToList();

            // As many for each as its share, the rest to the largest remainders.
            var counts = shares.ToDictionary(s => s.Key, s => (int)Math.Floor(s.Value * wanted));

            foreach (var share in shares.OrderByDescending(s => s.Value * wanted - Math.Floor(s.Value * wanted)).ThenByDescending(s => s.Value).Take(wanted - counts.Values.Sum()))
                counts[share.Key]++;

            var chosen = new List<(PracticeSpots.Spot spot, double misses, string cause, int rank)>();

            foreach (var (cause, count) in counts.Where(c => c.Value > 0).OrderByDescending(c => shares[c.Key]))
            {
                int rank = 0;

                foreach (var part in candidates(cause).OrderByDescending(p => p.misses))
                {
                    if (rank == count)
                        break;

                    // Never the same notes twice.
                    if (chosen.Any(c => c.spot.Map == part.spot.Map && c.spot.Start <= part.spot.End && c.spot.End >= part.spot.Start))
                        continue;

                    chosen.Add((part.spot, part.misses, cause, rank++));
                }
            }

            return chosen.OrderBy(c => (c.rank + 0.5) / counts[c.cause]).ThenByDescending(c => shares[c.cause])
                         .Select(c => (c.spot, c.misses, (string?)c.cause)).ToList();
        }

        /// <summary>
        /// The catalog last written for each ruleset, so it's written once for each one learnt.
        /// </summary>
        private readonly Dictionary<string, ShapeCatalog> written = new Dictionary<string, ShapeCatalog>();

        /// <summary>
        /// Catalogs learnt and not written yet.
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (RulesetInfo ruleset, ShapeCatalog catalog)> toWrite =
            new System.Collections.Concurrent.ConcurrentDictionary<string, (RulesetInfo, ShapeCatalog)>();

        private void writeCatalogs()
        {
            foreach (string name in toWrite.Keys.ToArray())
            {
                if (!toWrite.TryRemove(name, out var pending))
                    continue;

                try
                {
                    writeCatalog(pending.ruleset, pending.catalog);
                    written[name] = pending.catalog;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Logger.Log($"[catalog] Couldn't write the catalog of {pending.ruleset.Name}: {e.Message}");
                }
            }
        }

        /// <summary>
        /// How often each shape is in each map (by its hash and the ruleset), counted once.
        /// </summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string map, int ruleset), Dictionary<long, (int[] shape, int count)>> shapes_in_maps =
            new System.Collections.Concurrent.ConcurrentDictionary<(string, int), Dictionary<long, (int[], int)>>();

        /// <summary>
        /// Writes the catalog of shapes to "shapes-&lt;mode&gt;.txt": how many there are, how many are in the player's maps, and the ones they miss most.
        /// It's for looking into, never shown in the game.
        /// </summary>
        private void writeCatalog(RulesetInfo ruleset, ShapeCatalog catalog)
        {
            var inMaps = new Dictionary<long, (int[] shape, int count)>();

            string[] maps = realm.Run(r => r.All<BeatmapInfo>().Where(b => !b.Hidden).AsEnumerable()
                                            .Where(b => b.Ruleset.OnlineID == ruleset.OnlineID && b.BeatmapSet is BeatmapSetInfo set && !set.DeletePending && set.ID != SET_ID)
                                            .Select(b => b.MD5Hash).Distinct().ToArray());

            foreach (string hash in maps)
            {
                waitWhilePlaying();

                var counts = shapes_in_maps.GetOrAdd((hash, ruleset.OnlineID), _ =>
                {
                    var found = new Dictionary<long, (int[] shape, int count)>();

                    try
                    {
                        if (beatmaps.QueryBeatmap(b => b.MD5Hash == hash) is BeatmapInfo info)
                        {
                            // One for each note, also when it's a chord.
                            foreach (int[] shape in ShapeCatalog.Of(beatmaps.GetWorkingBeatmap(info).GetPlayableBeatmap(ruleset), ruleset.OnlineID).Values.Distinct())
                            {
                                long code = ShapeCatalog.CodeOf(ruleset.OnlineID, shape);
                                found[code] = (shape, found.GetValueOrDefault(code).count + 1);
                            }
                        }
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        Logger.Log($"[catalog] Couldn't read a map: {e.Message}");
                    }

                    return found;
                });

                foreach (var (code, (shape, count)) in counts)
                    inMaps[code] = (shape, inMaps.GetValueOrDefault(code).count + count);
            }

            string text = $"Catalog of note shapes in {ruleset.Name}, {DateTime.Now:yyyy-MM-dd HH:mm}, from {maps.Length} maps\n" + catalog.Write(inMaps);

            using (var stream = storage.GetStream($"shapes-{ruleset.ShortName}.txt", FileAccess.Write, FileMode.Create))
            using (var writer = new StreamWriter(stream))
                writer.Write(text);

            Logger.Log($"[catalog] {ruleset.Name}: {ShapeCatalog.Combinations(ruleset.OnlineID):N0} shapes, {inMaps.Count:N0} in {maps.Length} maps, {catalog.Played.Count:N0} played; "
                       + $"tells misses {catalog.Gain:N1} better than the speed alone on maps it didn't learn from");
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

            /// <summary>
            /// How many beats of their music the parts start with before their first note (<see cref="PracticeSpots.CountIn"/>). Null for a measure.
            /// </summary>
            public int? CountIn { get; set; }

            /// <summary>
            /// The spots that aren't to come back before tomorrow (<see cref="SameDayTrial"/>).
            /// </summary>
            public IReadOnlyList<PracticeSpots.Spot> Waiting { get; set; } = Array.Empty<PracticeSpots.Spot>();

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

            // A mode's share of a map played in every mode is named "<map>-<mode>" (AllModesRuleset.PlayableModes): it's that map, in that mode.
            // Without this, whole maps played in every mode taught the Practice maps nothing (2026-12-18: 7,800 first tries left out).
            private BeatmapInfo? find(string hash) => updater.beatmaps.QueryBeatmap(b => b.MD5Hash == hash)
                                                      ?? (shareOf(hash) is var (map, _) && updater.beatmaps.QueryBeatmap(b => b.MD5Hash == map) is BeatmapInfo original
                                                                                    && original.BeatmapSet?.ID != SET_ID
                                                          ? original
                                                          : null);

            private static (string map, string mode)? shareOf(string hash)
            {
                int dash = hash.LastIndexOf('-');
                return dash > 0 ? (hash[..dash], hash[(dash + 1)..]) : null;
            }

            /// <summary>
            /// Lets a map go that was only looked through, so it isn't kept until every map is made.
            /// </summary>
            public void Forget(string hash) => opened.Remove(hash);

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

                if (info.MD5Hash != hash && shareOf(hash) is var (_, mode))
                {
                    var share = AllModesRuleset.SplitIntoModes(working.Beatmap).FirstOrDefault(m => m.PlaysIn?.ShortName == mode)
                                ?? throw new InvalidOperationException($"{hash} has no {mode} share");

                    share.BeatmapInfo.MD5Hash = hash;
                    return new PracticeSpots.Map(share, new FlatWorkingBeatmap(share).GetPlayableBeatmap(ruleset.RulesetInfo, with));
                }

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

                var source = playable == null
                    ? new PracticeMapBuilder.Source(spot with { Random = null }, open(info, spot.Map).Playable, info.UserSettings.Offset, CountIn)
                    : new PracticeMapBuilder.Source(spot, playable, info.UserSettings.Offset, CountIn);

                // A new layout gets the jumps the hand is late on (2026-12-21).
                if (spot.NewLayout && LateJumps is double late && ruleset.PlaceJumps(source.Playable, spot.Start, spot.End, late))
                    source = source with { Spot = source.Spot with { Jumps = Math.Round(late, 1) } };

                return source;
            }

            /// <summary>
            /// What the player has to learn in this ruleset.
            /// </summary>
            public PracticeSpots? Spots { get; set; }

            /// <summary>
            /// What each of some parts is made of, with the notes where they'll be (<see cref="PatternChain"/>).
            /// </summary>
            public Func<PracticeSpots.Spot, PatternChain.Piece>? PiecesOf(IReadOnlyList<PracticeMapBuilder.Source> parts)
                => Spots == null ? null : spot => Spots.PieceOf(spot, parts.First(p => p.Spot == spot).Playable);

            /// <summary>
            /// How fast the jumps the player is late on are, in radii per second of the song (<see cref="LateJumpSpeed"/>). Null if that isn't known.
            /// </summary>
            public double? LateJumps { get; set; }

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
