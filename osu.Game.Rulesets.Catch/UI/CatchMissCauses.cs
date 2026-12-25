// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Framework.Graphics;
using osu.Game.Rulesets.Catch.Objects;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.UI;
using osuTK;

namespace osu.Game.Rulesets.Catch.UI
{
    /// <summary>
    /// Rewind Trainer: in catch nothing is pressed for a fruit, so every miss is the catcher being somewhere else (see <see cref="MissCauses"/>).
    /// </summary>
    public partial class CatchMissCauses : MissCauses
    {
        private readonly DrawableCatchRuleset ruleset;

        /// <summary>
        /// Everything the catcher has to be under, in order. Bananas are left out: missing them costs nothing.
        /// </summary>
        private PalpableCatchHitObject[]? toCatch;

        public CatchMissCauses(DrawableCatchRuleset ruleset)
        {
            this.ruleset = ruleset;
        }

        public override string? CauseOf(JudgementResult result) => AIM;

        /// <summary>
        /// How far from the middle of the plate a fruit was caught: 1 is at its edge.
        /// </summary>
        public override double? OffBy(JudgementResult result)
        {
            var catcher = playfield.CatcherArea.Catcher;

            return result.IsHit && result.HitObject is PalpableCatchHitObject fruit and not (Banana or TinyDroplet) && catcher.CatchWidth > 0
                ? Math.Min(1, Math.Abs(catcher.X - fruit.EffectiveX) / (catcher.CatchWidth / 2))
                : null;
        }

        private CatchPlayfield playfield => (CatchPlayfield)ruleset.Playfield;

        public override Vector2? Pointer => new Vector2(playfield.CatcherArea.Catcher.X, 0);

        /// <summary>
        /// Next to the fruit, away from where the catcher was. Only fruits of the same moment are level with it.
        /// </summary>
        public override (Vector2 at, Anchor origin)? WordsAt(MissMark mark)
        {
            if (!IsSeen(playfield.HitObjectContainer, mark))
                return null;

            bool left = mark.Pressed.X > mark.Target.X;
            return (mark.Target + new Vector2(left ? -mark.Radius : mark.Radius, 0), left ? Anchor.CentreRight : Anchor.CentreLeft);
        }

        /// <summary>
        /// As high as a fruit is that lands at that time, so the catcher's way goes up between the fruits it was meant for.
        /// </summary>
        public override Vector2 PointerOnScreen(Vector2 pointer, double time)
        {
            var catcher = playfield.CatcherArea.Catcher;
            float x = catcher.Parent is Drawable space ? space.ToScreenSpace(new Vector2(pointer.X, catcher.Y)).X : pointer.X;
            return new Vector2(x, playfield.HitObjectContainer.ScreenSpacePositionAtTime(time).Y);
        }

        /// <summary>
        /// As for an osu! circle: the ring is on the fruit, wherever it is after the rewind, and the dot level with it where the catcher was. Whether the catcher stopped short
        /// on the way from the fruit before, or went past, goes in the record (2026-12-21: "can it be added something like that for taiko, mania and catch").
        /// </summary>
        public override MissMark? MarkOf(JudgementResult result)
        {
            // One that was caught has a mark too, for where it has to be nearer the middle of the plate.
            if (result.HitObject is not PalpableCatchHitObject fruit || fruit is Banana)
                return null;

            var catcher = playfield.CatcherArea.Catcher;

            if (catcher.Parent is not Drawable space)
                return null;

            Vector2 at(float x) => space.ToScreenSpace(new Vector2(x, catcher.Y));

            Vector2 target = at(fruit.EffectiveX);
            Vector2 caughtAt = at(catcher.X);
            float radius = (at(fruit.EffectiveX + catcher.CatchWidth / 2) - target).Length;
            Vector2 from = previous(fruit) is PalpableCatchHitObject before ? at(before.EffectiveX) : target;

            return markOf(fruit, new Vector2(catcher.X, 0), radius, new AimMiss(caughtAt, target, radius, from));
        }

        private MissMark markOf(PalpableCatchHitObject fruit, Vector2 catcherAt, float radius, AimMiss aim)
        {
            MissMark now() => new MissMark(PointerOnScreen(new Vector2(fruit.EffectiveX, 0), fruit.StartTime), radius, PointerOnScreen(catcherAt, fruit.StartTime)) { Aim = aim, Note = fruit, Pointer = catcherAt };
            return now() with { Follow = now };
        }

        public override MissMark Moved(MissMark mark, NotesMoved moved)
        {
            if (moved.Way is not MovedWay way || mark is not { Note: PalpableCatchHitObject fruit, Pointer: Vector2 catcherAt, Aim: AimMiss aim })
                return mark;

            var now = markOf(fruit, way.Near(fruit, catcherAt), mark.Radius, aim);
            return mark with { Target = now.Target, Pressed = now.Pressed, Pointer = now.Pointer, Follow = now.Follow };
        }

        private PalpableCatchHitObject? previous(PalpableCatchHitObject fruit)
        {
            toCatch ??= ruleset.Objects.SelectMany(o => o is JuiceStream stream ? stream.NestedHitObjects.OfType<PalpableCatchHitObject>() : o is PalpableCatchHitObject p ? new[] { p } : Array.Empty<PalpableCatchHitObject>())
                               .Where(o => o is not Banana)
                               .OrderBy(o => o.StartTime)
                               .ToArray();

            int index = Array.IndexOf(toCatch, fruit);
            return index > 0 ? toCatch[index - 1] : null;
        }
    }
}
