// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Game.Beatmaps;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osuTK.Graphics;

namespace osu.Game.Screens.Select
{
    /// <summary>
    /// Connects the player's own difficulties with the official ones they were made from. A difficulty that isn't from the website,
    /// added to the same set and named after one, like "Easy (fast edit)" or "Easy (copy)", says "FROM Easy", and "Easy" says
    /// "HAS YOUR MAP", both in the same colour. Each pair gets its own colour, so the two can be matched when they sit in different
    /// star folders. One renamed to something else ("practic") doesn't say what it came from, so it's marked nothing.
    /// A "FROM" badge also says how far into the song the player's difficulty starts, like "FROM Easy · 40%",
    /// counted the way the editor counts, so the original opened in the editor at 40% is where it starts.
    /// </summary>
    public partial class YourMapBadge : CircularContainer
    {
        public enum BadgeKind
        {
            None,

            /// <summary>
            /// An official difficulty, or a set, with a difficulty of the player's own made from it.
            /// </summary>
            HasYourMap,

            /// <summary>
            /// The player's own difficulty, made from an official one in the same set.
            /// </summary>
            MadeFrom,
        }

        public readonly record struct Mark(BadgeKind Kind, string Text, Color4 Colour)
        {
            public static readonly Mark Empty = new Mark(BadgeKind.None, string.Empty, Color4.Transparent);

            /// <summary>
            /// For a "FROM" badge, the player's difficulty.
            /// </summary>
            public BeatmapInfo? Yours { get; init; }

            /// <summary>
            /// For a "FROM" badge, the official difficulty it was made from.
            /// </summary>
            public BeatmapInfo? Source { get; init; }
        }

        /// <summary>
        /// Bright colours told apart easily, all readable with black text. Pairs in one set never share one.
        /// </summary>
        private static readonly Color4[] colours =
        {
            Color4Extensions.FromHex("ffd60a"), // yellow
            Color4Extensions.FromHex("4cc9f0"), // sky blue
            Color4Extensions.FromHex("ff70a6"), // pink
            Color4Extensions.FromHex("80ed99"), // green
            Color4Extensions.FromHex("ff9f1c"), // orange
            Color4Extensions.FromHex("c77dff"), // purple
            Color4Extensions.FromHex("ff595e"), // red
            Color4Extensions.FromHex("2ec4b6"), // teal
        };

        private const int max_name_length = 18;

        /// <summary>
        /// Whether a difficulty is the player's own: it isn't one from the website. The game's own sample maps aren't counted.
        /// </summary>
        public static bool IsYourOwn(BeatmapInfo beatmap) => beatmap.OnlineID <= 0 && beatmap.BeatmapSet?.Protected != true;

        private static readonly Regex copy_suffix = new Regex(@" \((copy|fast edit|\d+)\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// The name of the difficulty a copy was made from: "Easy (fast edit)", "Easy (copy)" and "Easy (copy) (2)" all give "Easy".
        /// </summary>
        public static string MadeFrom(string difficultyName)
        {
            string previous;

            do
            {
                previous = difficultyName;
                difficultyName = copy_suffix.Replace(difficultyName, string.Empty);
            } while (difficultyName != previous);

            return difficultyName;
        }

        /// <summary>
        /// Every name a copy's name could have come from, nearest first, taking one suffix off at a time,
        /// in case the original itself ends in one, like "Insane (2)".
        /// </summary>
        private static IEnumerable<string> namesOnTheWay(string difficultyName)
        {
            string next = copy_suffix.Replace(difficultyName, string.Empty);

            while (next != difficultyName)
            {
                yield return next;

                difficultyName = next;
                next = copy_suffix.Replace(difficultyName, string.Empty);
            }
        }

        /// <summary>
        /// The official difficulty one of the player's own was made from: the nearest name on the way that's an official difficulty
        /// in the same set. "Easy (copy) (copy)" passes over "Easy (copy)", which is the player's too, to "Easy".
        /// </summary>
        public static BeatmapInfo? SourceOf(BeatmapInfo yours)
        {
            if (!IsYourOwn(yours) || yours.BeatmapSet == null)
                return null;

            foreach (string name in namesOnTheWay(yours.DifficultyName))
            {
                var source = yours.BeatmapSet.Beatmaps.FirstOrDefault(b => !IsYourOwn(b) && b.DifficultyName == name);

                if (source != null)
                    return source;
            }

            return null;
        }

        /// <summary>
        /// The official difficulties in a set that have a difficulty of the player's own made from them, easiest first.
        /// </summary>
        private static List<BeatmapInfo> sourcesIn(BeatmapSetInfo set)
            => set.Beatmaps.Where(IsYourOwn).Select(SourceOf).OfType<BeatmapInfo>().Distinct()
                  .OrderBy(b => b.StarRating).ThenBy(b => b.DifficultyName).ThenBy(b => b.ID)
                  .ToList();

        /// <summary>
        /// The colour of a source and everything made from it: the next colour along for each source in a set,
        /// starting from a place picked by the set, so neighbouring sets don't all start yellow.
        /// </summary>
        private static Color4 colourOf(BeatmapInfo source, List<BeatmapInfo> sources)
        {
            var set = source.BeatmapSet!;
            int start = (int)((uint)(set.OnlineID > 0 ? set.OnlineID : set.ID.GetHashCode()) % (uint)colours.Length);
            return colours[(start + sources.IndexOf(source)) % colours.Length];
        }

        private static string shortened(string name) => name.Length <= max_name_length ? name : name[..(max_name_length - 1)].TrimEnd() + "…";

        public static Mark MarkOf(BeatmapInfo beatmap)
        {
            if (beatmap.BeatmapSet == null)
                return Mark.Empty;

            if (IsYourOwn(beatmap))
            {
                var source = SourceOf(beatmap);

                return source == null
                    ? Mark.Empty
                    : new Mark(BadgeKind.MadeFrom, $"FROM {shortened(source.DifficultyName)}", colourOf(source, sourcesIn(beatmap.BeatmapSet)))
                    {
                        Yours = beatmap,
                        Source = source,
                    };
            }

            var sources = sourcesIn(beatmap.BeatmapSet);

            return sources.Contains(beatmap)
                ? new Mark(BadgeKind.HasYourMap, "HAS YOUR MAP", colourOf(beatmap, sources))
                : Mark.Empty;
        }

        /// <summary>
        /// A set with any official difficulty that has one of the player's made from it, in the colour of the first such difficulty.
        /// </summary>
        public static Mark MarkOf(BeatmapSetInfo beatmapSet)
        {
            var sources = sourcesIn(beatmapSet);

            return sources.Count == 0 ? Mark.Empty : new Mark(BadgeKind.HasYourMap, "HAS YOUR MAP", colourOf(sources[0], sources));
        }

        /// <summary>
        /// Where a difficulty made from another starts, as the percentage the editor shows at its first object:
        /// that time out of the whole song, rounded down. (Out of the original's notes instead, it said 92% for a start
        /// that the editor shows at 80%, because the song goes on long after the last note.)
        /// </summary>
        public static int? StartPercent(double yoursStart, double songLength)
        {
            if (songLength <= 0)
                return null;

            return (int)Math.Clamp(Math.Floor(yoursStart / songLength * 100), 0, 100);
        }

        /// <summary>
        /// When each version of a difficulty has its first object, read from its file once.
        /// </summary>
        private static readonly ConcurrentDictionary<string, Task<double?>> first_object_times = new ConcurrentDictionary<string, Task<double?>>();

        /// <summary>
        /// How long each song is, read once.
        /// </summary>
        private static readonly ConcurrentDictionary<string, Task<double?>> song_lengths = new ConcurrentDictionary<string, Task<double?>>();

        private static Task<double?> songLength(BeatmapManager beatmaps, BeatmapInfo beatmap)
            => song_lengths.GetOrAdd($"{beatmap.BeatmapSet?.ID}/{beatmap.Metadata.AudioFile}", _ => Task.Run(() => beatmaps.ReadTrackLength(beatmap)));

        private static Task<double?> firstObjectTime(BeatmapManager beatmaps, BeatmapInfo beatmap)
            => first_object_times.GetOrAdd($"{beatmap.ID}:{beatmap.MD5Hash}", _ => Task.Run(() =>
            {
                try
                {
                    var objects = beatmaps.GetWorkingBeatmap(beatmap).Beatmap.HitObjects;
                    return objects.Count > 0 ? objects.Min(h => h.StartTime) : (double?)null;
                }
                catch
                {
                    return null;
                }
            }));

        public static BadgeKind KindOf(BeatmapInfo beatmap) => MarkOf(beatmap).Kind;

        public static BadgeKind KindOf(BeatmapSetInfo beatmapSet) => MarkOf(beatmapSet).Kind;

        [Resolved]
        private BeatmapManager? beatmaps { get; set; }

        private Box background = null!;
        private OsuSpriteText text = null!;

        private Mark mark = Mark.Empty;

        public BadgeKind Kind => mark.Kind;

        public string Text => mark.Text;

        public Color4 BadgeColour => mark.Colour;

        public Mark Shown
        {
            get => mark;
            set
            {
                mark = value;

                if (IsLoaded)
                    updateDisplay();
            }
        }

        public YourMapBadge()
        {
            AutoSizeAxes = Axes.Both;
            Masking = true;
            Alpha = 0;
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            Children = new Drawable[]
            {
                background = new Box { RelativeSizeAxes = Axes.Both },
                text = new OsuSpriteText
                {
                    Font = OsuFont.GetFont(size: OsuFont.Style.Caption2.Size, weight: FontWeight.Bold),
                    Margin = new MarginPadding { Horizontal = 6, Vertical = 1 },
                    Colour = Color4.Black,
                },
            };
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            updateDisplay();
        }

        private void updateDisplay()
        {
            if (mark.Kind == BadgeKind.None)
            {
                Alpha = 0;
                return;
            }

            background.Colour = mark.Colour;
            text.Text = mark.Text;
            Alpha = 1;

            if (mark.Kind == BadgeKind.MadeFrom)
                addStartPercent(mark);
        }

        private void addStartPercent(Mark shown)
        {
            if (beatmaps == null || shown.Yours == null || shown.Source == null)
                return;

            var source = shown.Source;
            var starts = Task.WhenAll(firstObjectTime(beatmaps, shown.Yours), songLength(beatmaps, source));

            // Already read (scrolling back to it, say): straight away, so it doesn't flicker.
            if (starts.IsCompletedSuccessfully)
            {
                show(starts.GetResultSafely());
                return;
            }

            starts.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                    Schedule(() => show(t.GetResultSafely()));
            });

            void show(double?[] found)
            {
                if (mark != shown || found[0] is not double yoursStart || found[1] is not double length)
                    return;

                if (StartPercent(yoursStart, length) is int percent)
                    text.Text = $"{shown.Text} · {percent}%";
            }
        }
    }
}
