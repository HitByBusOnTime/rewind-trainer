// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;

namespace osu.Game.Performance
{
    /// <summary>
    /// How many frames a second to draw while a program records the game, so that things move evenly both in the video and on the screen.
    /// </summary>
    /// <remarks>
    /// A video, and a screen, show the newest frame there is each time. If the game's rate isn't a multiple of theirs, how old that frame is goes up and down, and things move
    /// in uneven steps. Measured with the game's real frame times on a 50 Hz screen, as how much the steps in a 60 fps video (and on the screen) differ:
    /// 100 frames a second 28% (3%), 120 15% (20%), 300 11% (5%), 400 14% (5%).
    /// </remarks>
    public class RecordingFrameRate
    {
        /// <summary>
        /// What's taken if the program doesn't say how many frames a second its video has.
        /// </summary>
        public const double USUAL_VIDEO = 60;

        /// <summary>
        /// The game never draws more often than this (GameHost.maximum_sane_fps).
        /// </summary>
        private const double most = 1000;

        /// <summary>
        /// How far a rate can be from a multiple of the screen's: 49.99 Hz and 59.94 fps are 50 and 60 here.
        /// </summary>
        private const double close_enough = 0.01;

        /// <summary>
        /// Below this part of <see cref="Rate"/> the game isn't keeping up. Then frames come unevenly, and the recording program has too little of the graphics card.
        /// </summary>
        private const double keeps_up = 0.9;

        /// <summary>
        /// The checks at the start of a map that don't count, one a second. The first map after the game was opened is slow for 3 to 4 seconds, while its code is made ready.
        /// In the player's second recording that was taken for a slow computer, and the whole map was drawn 120 times a second instead of the 300 it can hold.
        /// </summary>
        private const int checks_warming_up = 10;

        /// <summary>
        /// For how many checks in a row it has to be too slow.
        /// </summary>
        private const int checks_too_slow = 10;

        /// <summary>
        /// After how many checks at a lower rate the full one is tried again. Twice as many each time it's too slow again in the same map.
        /// </summary>
        private const int checks_until_retry = 30;

        /// <summary>
        /// The frames to draw each second.
        /// </summary>
        public double Rate { get; private set; }

        private readonly double screen;
        private readonly double video;
        private readonly double full;

        private (double draw, double update)? own;
        private int warmingUp = checks_warming_up;
        private int tooSlow;
        private int lowered;
        private int untilRetry = checks_until_retry;

        public RecordingFrameRate(double screen, double video)
        {
            this.screen = screen;
            this.video = video;
            Rate = full = rateFor(screen > 0 ? screen : 60, video);
        }

        public bool IsFor(double screen, double video) => this.screen == screen && this.video == video;

        /// <summary>
        /// The lowest rate that's a multiple of both, but no lower than what the game draws by itself (twice the screen's).
        /// </summary>
        private static double rateFor(double screen, double video)
        {
            double leastTimes = Math.Max(2, Math.Ceiling(2 * screen * (1 - close_enough) / video));

            for (double times = leastTimes; times * video <= most; times++)
            {
                double screens = times * video / screen;
                if (Math.Abs(screens - Math.Round(screens)) <= close_enough * screens)
                    return times * video;
            }

            return Math.Min(leastTimes * video, most);
        }

        /// <summary>
        /// The frame rate of a video from how often OBS takes a frame of the game at most, in nanoseconds.
        /// </summary>
        public static double VideoRate(ulong interval)
        {
            // It takes two for each of the video, unless the player limited it to one.
            double video = 1e9 / (2 * (double)interval);

            if (!(video >= 5 && video <= 500))
                return USUAL_VIDEO;

            // What fits twice the rate fits this one too, and a limited one is right again.
            while (video < 45)
                video *= 2;

            return video;
        }

        /// <summary>
        /// The limits to set, given the ones that are set now. If those aren't from here, they are the game's own and are remembered for <see cref="Before"/>.
        /// </summary>
        public (double draw, double update) Limits(double draw, double update)
        {
            if (!isFromHere(draw, update))
                own = (draw, update);

            return limits;
        }

        /// <summary>
        /// The limits to go back to after the recording.
        /// </summary>
        public (double draw, double update) Before(double draw, double update) => isFromHere(draw, update) && own != null ? own.Value : (draw, update);

        /// <summary>
        /// The game says 300.00001 after it was set to 300, so they are never quite the same.
        /// </summary>
        private bool isFromHere(double draw, double update) => Math.Abs(draw - limits.draw) < 0.01 && Math.Abs(update - limits.update) < 0.01;

        /// <summary>
        /// What moves in a frame is as old as the last update, so there have to be more of those. The game has twice as many too.
        /// </summary>
        private (double draw, double update) limits => (Rate, Math.Min(Rate * 2, most));

        /// <summary>
        /// Another map starts, which can be a lot easier to draw: back to the full rate.
        /// </summary>
        public void StartOver()
        {
            Rate = full;
            warmingUp = checks_warming_up;
            tooSlow = lowered = 0;
            untilRetry = checks_until_retry;
        }

        /// <summary>
        /// Lowers <see cref="Rate"/> if the game can't draw that often, and tries the full one again later. To be called once a second while playing, with how many frames a second there really were.
        /// </summary>
        /// <returns>Whether it changed.</returns>
        public bool Drawn(double framesPerSecond)
        {
            if (warmingUp > 0)
            {
                warmingUp--;
                return false;
            }

            if (Rate < full && ++lowered >= untilRetry)
            {
                Rate = full;
                tooSlow = lowered = 0;
                untilRetry *= 2;
                return true;
            }

            tooSlow = framesPerSecond < Rate * keeps_up ? tooSlow + 1 : 0;

            // Twice the video's is the least that's worth it.
            if (tooSlow < checks_too_slow || Rate <= video * 2)
                return false;

            tooSlow = lowered = 0;
            Rate = Math.Max(2, Math.Floor(framesPerSecond * keeps_up / video)) * video;
            return true;
        }
    }
}
