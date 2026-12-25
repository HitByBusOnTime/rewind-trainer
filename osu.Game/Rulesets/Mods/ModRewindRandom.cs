// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Mods
{
    /// <summary>
    /// Rewind Trainer: with one of the rewind mods, the notes that are played again after a rewind are somewhere else each time (2026-12-24: "it rewinds but its like random so it shift its
    /// positions after every rewind"). What goes wrong at the same place over and over is a habit, and the same move doesn't work any more when the notes aren't there ("this should break them").
    /// </summary>
    /// <remarks>
    /// Only notes that were tried already move. What comes after them is where the map has it, so the first try at every note stays the map's own, as the record of the player needs it to be.
    /// What went wrong is still the same move: from the note right before the missed one to that one, and on from there, it's as far and as fast as it was, in another place. So the mark of it goes with
    /// it (<see cref="MissCauses.Moved(MissMark, NotesMoved)"/>), and the same mistake is counted on. What leads into it is another pattern each time (2026-12-25: "change the preceding pattern",
    /// "introduce different lead-in patterns", "if its partialy then make it fully"): for a day it was the same one turned another way, and a habit can start with what comes before.
    /// It's as hard as what the map has there. Getting through because it became easier teaches nothing. When the notes come stays the song's, as a press off the music would be learnt too.
    /// Once the same note went wrong again, the way into it is another one as well at half of the places (<see cref="OtherWay"/>).
    /// </remarks>
    public abstract class ModRewindRandom : Mod, IApplicableMod
    {
        public const string NAME = "Rewind Random";
        public const string ACRONYM = "RR";

        public override string Name => NAME;
        public override string Acronym => ACRONYM;
        public override IconUsage? Icon => FontAwesome.Solid.Random;

        // Next to the mods it belongs to.
        public override ModType Type => ModType.DifficultyReduction;

        public override LocalisableString Description => "After every rewind, the notes you play again are somewhere else, and other patterns lead into the one you missed. Only together with a rewind mod.";

        public override Type[] RequiredMods => new[] { typeof(ModRewind) };

        public override bool ValidForMultiplayer => false;
        public override bool ValidForMultiplayerAsFreeMod => false;

        /// <summary>
        /// Puts notes somewhere else, each time in a new way. Called when gameplay is back before the first of them, and none of them is judged.
        /// </summary>
        /// <param name="ruleset">What the map is played in.</param>
        /// <param name="beatmap">The map as it's being played.</param>
        /// <param name="from">The first note to move is the first one from here on.</param>
        /// <param name="to">When the last note to move starts.</param>
        /// <param name="missed">When the note starts that went wrong. What comes before the one right before it is the lead-in.</param>
        /// <param name="other">If the way into the missed note is to be another one than the map's. It's the map's where there's no other one.</param>
        /// <returns>Where things went, or null if nothing moved.</returns>
        public abstract NotesMoved? Move(DrawableRuleset ruleset, IBeatmap beatmap, double from, double to, double missed, OtherWay? other = null);

        /// <summary>
        /// Whether the way into a note is changed when it goes wrong over and over. Half of the places get that, by chance and the same ones in every play and every Practice map, so the player's
        /// own record shows whether they learn more there.
        /// </summary>
        public static bool GetsOtherWays(IBeatmap beatmap, double time)
        {
            var part = beatmap.PracticeParts.PartAt(time);
            return GetsOtherWays(part?.Map ?? beatmap.BeatmapInfo.MD5Hash, time - (part?.Shift ?? 0));
        }

        /// <param name="map">The hash of the map the note is from.</param>
        /// <param name="time">When it starts there.</param>
        public static bool GetsOtherWays(string map, double time)
            => MD5.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{map}|{Math.Round(time)}")))[0] % 2 == 0;

        /// <summary>
        /// Another length for the way into the note that went wrong. Someone who stops short of it by as much as a circle gets a jump that's longer or shorter by that. If it's the timing that's off,
        /// it's one the map has nearby at about the same rhythm, so the hand has to go by the music and not by how far it is.
        /// </summary>
        /// <param name="way">How long it is in the map, and how much time there is for it.</param>
        /// <param name="nearby">The same for the ways near it.</param>
        /// <param name="least">The least difference that's worth it.</param>
        /// <param name="longer">Whether it should be longer. If it can't be, it's the other one.</param>
        /// <param name="offBy">How far from the note it was along the way, if that's what went wrong.</param>
        /// <param name="longest">The longest it can be.</param>
        /// <param name="random">What picks it.</param>
        /// <returns>The length, or null if there's no other one.</returns>
        public static float? OtherLength((float length, double time) way, IReadOnlyList<(float length, double time)> nearby, float least, bool longer, double? offBy, float longest, Random random)
        {
            return find(longer) ?? find(!longer);

            float? find(bool more)
            {
                // By more than half it would be another jump altogether.
                if (offBy is double off && Math.Min(Math.Max(off, least), way.length / 2) is var by && by >= least && (!more || way.length + by <= longest))
                    return (float)(way.length + (more ? by : -by));

                float[] others = nearby.Where(w => w.time <= way.time * 1.5 && w.time >= way.time / 1.5)
                                       .Select(w => (float)(w.length / Math.Max(1, w.time) * way.time))
                                       .Where(l => l <= longest && (more ? l >= way.length + least : l <= way.length - least)).ToArray();

                return others.Length == 0 ? null : others[random.Next(others.Length)];
            }
        }

        /// <summary>
        /// How many notes before the ones that move say how the map goes there.
        /// </summary>
        protected const int NEARBY = 16;

        /// <summary>
        /// The note right before the missed one, up to which everything can be another pattern. -1 if there's none.
        /// </summary>
        protected static int LastOfLeadIn(IReadOnlyList<HitObject> again, double missed)
        {
            int last = again.Count - 1;

            while (last >= 0 && again[last].StartTime > missed - 1)
                last--;

            return last;
        }

        /// <summary>
        /// Other lengths for the ways between the notes of a lead-in, that take as much speed all in all: theirs in another order, each halfway to one the map has nearby at about the same rhythm.
        /// Where all of those are the same, as in a stream, they stay the same.
        /// </summary>
        /// <param name="ways">How long each way is, and how much time there is for it.</param>
        /// <param name="nearby">The same for the ways the map has near them.</param>
        /// <param name="random">What picks them.</param>
        public static float[] OtherLengths(IReadOnlyList<(float length, double time)> ways, IReadOnlyList<(float length, double time)> nearby, Random random)
        {
            double[] speeds = ways.Select(speedOf).ToArray();
            double all = speeds.Sum();

            if (all <= 0)
                return ways.Select(w => w.length).ToArray();

            random.Shuffle(speeds);

            var known = ways.Concat(nearby).Where(w => w.length > 0).ToArray();
            float longest = known.Max(w => w.length);

            for (int i = 0; i < speeds.Length; i++)
            {
                // Notes on top of each other stay that, only others do it.
                if (speeds[i] <= 0)
                    continue;

                double time = ways[i].time;
                double[] alike = known.Where(w => w.time <= time * 1.5 && w.time >= time / 1.5).Select(speedOf).ToArray();

                if (alike.Length > 0)
                    speeds[i] = Math.Sqrt(speeds[i] * alike[random.Next(alike.Length)]);
            }

            // With one way there's nothing to make up for it, and it would be as long as it was.
            double scale = speeds.Length > 1 ? all / speeds.Sum() : 1;

            return speeds.Select((s, i) => Math.Min(longest, (float)(s * scale * Math.Max(1, ways[i].time)))).ToArray();

            static double speedOf((float length, double time) way) => way.length / Math.Max(1, way.time);
        }

        /// <summary>
        /// Whether two notes are in the same part of a map made of parts. The one before the first of a part is another song's.
        /// </summary>
        protected static bool SamePart(IBeatmap beatmap, double time, double other) => beatmap.PracticeParts.PartAt(time) == beatmap.PracticeParts.PartAt(other);
    }

    /// <summary>
    /// Where a <see cref="ModRewindRandom"/> took the notes.
    /// </summary>
    /// <param name="First">The first note that's played again.</param>
    /// <param name="Lane">In modes with lanes: which one now is what a lane was at a time.</param>
    /// <param name="Way">In modes with a cursor or a catcher: where it would have been.</param>
    /// <param name="SameFrom">From when on it's still the same pattern, if what leads up to that is another one: when the note right before the missed one starts.</param>
    /// <param name="Other">How the way into the missed note isn't the map's: how long it is and how long the map has it, or whether it's for the same finger or colour now. Null if it's the map's.</param>
    public record NotesMoved(HitObject First, Func<double, int, int>? Lane = null, MovedWay? Way = null, double? SameFrom = null, string? Other = null);

    /// <summary>
    /// That the way into the missed note is to be another one than the map's (2026-12-25: "we are changing the speed of the whole thing but what if we change it for specific things as well like circles
    /// for the random rewind based on something to help improvement", for all game modes). In the player's record half of the misses at a stuck spot were at one note, and what was pressed too early
    /// mostly came after a slower way than the ones around it, which slowing everything makes slower still. The music can't be another one for a single note, but how far or with which finger can.
    /// </summary>
    /// <param name="Longer">Whether it should be longer than the map's, which takes turns: it's never only made easier. In modes with keys there's only one other way.</param>
    /// <param name="OffBy">How far along the way the cursor was from the note, in its radii, if that's what went wrong.</param>
    public record OtherWay(bool Longer, double? OffBy = null);
}
