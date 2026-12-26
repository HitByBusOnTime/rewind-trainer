// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.Events;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using osuTK;

namespace osu.Game.Rulesets.UI
{
    /// <summary>
    /// Rewind Trainer: why a note was missed, from what the player pressed around it (2026-12-20, "the objective its perfect prediction"). A miss of aim, of timing
    /// or of reading needs other practice, and the speed alone can't tell them apart: the record keeps the cause of each miss (<see cref="Mods.PracticeLog"/>) and
    /// the Practice map chooses parts by the causes the player misses for (<see cref="Mods.ShapeCatalog"/>).
    /// Each ruleset tells its own (<see cref="DrawableRuleset{TObject}.CreateMissCauses"/>). It only watches: nothing is shown, and no press is taken from the game.
    /// </summary>
    public abstract partial class MissCauses : Component
    {
        /// <summary>
        /// Pressed for that note, but outside its hit window; or a long note let go of too early or too late.
        /// </summary>
        public const string TIMING = "timing";

        /// <summary>
        /// Pressed in time, but not on it: the cursor or the catcher was somewhere else.
        /// </summary>
        public const string AIM = "aim";

        /// <summary>
        /// Pressed in time, but the wrong thing: another column in mania, the other colour in taiko.
        /// </summary>
        public const string WRONG = "wrong";

        /// <summary>
        /// Nothing was pressed near it.
        /// </summary>
        public const string NONE = "none";

        /// <summary>
        /// A spinner, drum roll or swell that wasn't finished.
        /// </summary>
        public const string SPIN = "spin";

        /// <summary>
        /// Every cause, in the order they're shown.
        /// </summary>
        public static readonly string[] ALL = { TIMING, AIM, WRONG, NONE, SPIN };

        /// <summary>
        /// Why a result is a miss, or why it rewinds although it was hit (always <see cref="TIMING"/> then: it wasn't hit perfectly in time).
        /// Ask while the result is new: it's told from what was pressed up to then, and the cursor where it is then.
        /// </summary>
        /// <returns>One of <see cref="ALL"/>, or null if it can't be told.</returns>
        public abstract string? CauseOf(JudgementResult result);

        /// <summary>
        /// What to show for a miss, or for a hit that rewinds although it was hit: asked like <see cref="CauseOf"/>, right after it. Every one says what was wrong
        /// (2026-12-24: "give a visual feedback to all the types of mistakes so every mistake has a reason"). Null if there's nothing to say, and for a note
        /// nothing was pressed for (<see cref="MarkOfNotPressed"/>).
        /// </summary>
        public virtual MissMark? MarkOf(JudgementResult result) => null;

        /// <summary>
        /// What to show for a press in a lane with nothing to hit there (a rewind by rule, before any note is missed): the note it was likely meant for, in another
        /// lane near its time, or else only where the press was.
        /// </summary>
        /// <param name="lane">Its lane, 0 in modes without them.</param>
        /// <param name="time">When it was pressed.</param>
        public virtual MissMark? MarkOfStrayPress(int lane, double time) => null;

        /// <summary>
        /// For modes where notes are clicked at a place of their own: whether the last click was for nothing. It hit nothing, and there was nothing it had to do.
        /// </summary>
        public virtual bool ClickedForNothing => false;

        /// <summary>
        /// Misses the note that the last click was in time for but went past. That can take a moment, to see what was wrong with it.
        /// </summary>
        /// <returns>Whether there is such a note.</returns>
        public virtual bool MissClickedFor() => false;

        /// <summary>
        /// What to show for a key held for too long (a rewind by rule): from what it was pressed for to where it was still down.
        /// </summary>
        /// <param name="lane">Its lane.</param>
        /// <param name="pressed">When it was pressed.</param>
        /// <param name="until">When it was still down.</param>
        public virtual MissMark? MarkOfHeldKey(int lane, double pressed, double until) => null;

        /// <summary>
        /// What to show for a note nothing was pressed for (<see cref="NONE"/>): only the ring on it.
        /// </summary>
        public virtual MissMark? MarkOfNotPressed(JudgementResult result) => null;

        /// <summary>
        /// A mark once the notes went somewhere else: the same mistake on the same pattern, where that is now (2026-12-25: "to change position and visuals so it makes sense with the new
        /// orientation of the circles of random rewind"). By default nothing about it changes, as in taiko, where notes only get other colours.
        /// </summary>
        /// <param name="mark">The mark as it was given (<see cref="MarkOf"/> and the others), from before they moved.</param>
        /// <param name="moved">Where they went.</param>
        public virtual MissMark Moved(MissMark mark, NotesMoved moved) => mark;

        /// <summary>
        /// Where the cursor or the catcher is now, in the playfield's units. Null in modes without one.
        /// </summary>
        public virtual Vector2? Pointer => null;

        /// <summary>
        /// Where on the screen to show that <see cref="Pointer"/> was somewhere at a time.
        /// </summary>
        public virtual Vector2 PointerOnScreen(Vector2 pointer, double time) => pointer;

        /// <summary>
        /// Whether a note lies over a mark that the mark isn't about, so it could be taken for that one's: it doesn't show then.
        /// </summary>
        /// <param name="mark">The mark, as it is on the screen now.</param>
        /// <param name="noteTime">When the note it's about is, or the part of it that was missed.</param>
        /// <returns>Whether there's one, how much of the mark can still be hidden (from 1 to 0, which it is when its own note appears, 2026-12-22:
        /// "a speed wich makes it so it isnt like purple when the corect circle apears"), and how long a change takes in the song's milliseconds.</returns>
        public virtual (bool over, float most, double fade) AnotherNoteOver(MissMark mark, double noteTime) => (false, 0, 1);

        /// <summary>
        /// For notes that scroll: where on the screen a note would be hit at a time, in its lane. Null in other modes.
        /// </summary>
        public virtual Vector2? PressOnScreen(HitObject note, double time) => null;

        /// <summary>
        /// For notes that scroll: where on the screen the words about a mark go, and which side of them is there. They move with it, next to what the notes move in, so they're never
        /// over a note that's still to be played. Null in other modes, and as long as the mark is where notes aren't seen yet.
        /// </summary>
        public virtual (Vector2 at, Anchor origin)? WordsAt(MissMark mark) => null;

        /// <summary>
        /// For notes that scroll: where on the screen "early" or "late" goes for a note that was hit, and which side of the word is there. Null in other modes: it's next to the press.
        /// </summary>
        /// <param name="note">Where the note is.</param>
        /// <param name="press">Where the note would have been hit when it was pressed.</param>
        public virtual (Vector2 at, Anchor origin)? WordAtPress(Vector2 note, Vector2 press) => null;

        /// <summary>
        /// Whether a mark is where notes are seen, at least half of it.
        /// </summary>
        /// <param name="notes">What the notes move in.</param>
        /// <param name="mark">The mark.</param>
        protected static bool IsSeen(Drawable notes, MissMark mark) => notes.ScreenSpaceDrawQuad.AABBFloat.Inflate(new Vector2(mark.Radius)).Contains(mark.Target);

        /// <summary>
        /// Level with a mark where notes fall, on the side it's nearer to.
        /// </summary>
        protected static (Vector2 at, Anchor origin) Beside(RectangleF notes, MissMark mark)
            => mark.Target.X < notes.Centre.X - 1 ? (new Vector2(notes.Left, mark.Target.Y), Anchor.CentreRight) : (new Vector2(notes.Right, mark.Target.Y), Anchor.CentreLeft);

        /// <summary>
        /// Where the cursor had to come from to a note, if it had to leave that place to get there. Null in modes without a cursor.
        /// </summary>
        /// <param name="noteTime">When the note is that it had to get to.</param>
        /// <returns>The note before, how far from its end the cursor is still on it, and the note it had to get to with its radius, in the playfield's units.</returns>
        public virtual (HitObject before, Vector2 from, float area, Vector2 to, float radius)? JumpTo(double noteTime) => null;

        /// <summary>
        /// Where on the screen the end of a note is, and half its size there. Null in modes without a cursor.
        /// </summary>
        public virtual (Vector2 at, float radius)? EndOnScreen(HitObject note) => null;

        /// <summary>
        /// For notes with a place of their own: where on the screen a note is, and half its size there. Null in other modes.
        /// </summary>
        public virtual (Vector2 at, float radius)? CircleOnScreen(HitObject note) => null;

        /// <summary>
        /// For notes that scroll to a line: a mark of a press that was too early or too late. The ring is where the note had to be (on the line), the dot where it was
        /// when the key was pressed, as the osu! mark shows where the cursor was (2026-12-21: "can it be added something like that for taiko, mania and catch").
        /// </summary>
        /// <param name="container">What the note scrolls in.</param>
        /// <param name="line">Where on the screen the note is hit.</param>
        /// <param name="radius">Half the note's size, on the screen.</param>
        /// <param name="noteTime">When the note had to be hit.</param>
        /// <param name="pressed">When it was pressed.</param>
        protected static MissMark TimingMark(Scrolling.ScrollingHitObjectContainer container, float radius, double noteTime, double pressed)
        {
            // On the note, wherever it is: after a rewind it's further back, where that part is played again (2026-12-21: "whould it make more sence to apear on the
            // section you made that mistake"). The press is where its time is: before the note if early.
            MissMark at() => new MissMark(container.ScreenSpacePositionAtTime(noteTime), radius, container.ScreenSpacePositionAtTime(pressed, noteTime)) { OffBy = pressed - noteTime };
            return at() with { Follow = at };
        }

        private static readonly HitResult[] widest_first = { HitResult.Meh, HitResult.Ok, HitResult.Good, HitResult.Great, HitResult.Perfect };

        /// <summary>
        /// How far from its time an object can be pressed and still be hit, or 0 if it isn't hit by pressing.
        /// </summary>
        protected static double HitWindowOf(HitObject hitObject)
        {
            if (hitObject.HitWindows is not HitWindows windows || windows == HitWindows.Empty)
                return 0;

            foreach (var result in widest_first)
            {
                if (windows.IsHitResultAllowed(result))
                    return windows.WindowFor(result);
            }

            return 0;
        }

        /// <summary>
        /// How far off something was that was hit, as a share of how far off it can be: 0 is as good as can be, 1 is only just hit. Null if there's no such thing, as for a spinner
        /// (<see cref="Mods.PracticeAccuracy"/>). By default that's its timing.
        /// </summary>
        public virtual double? OffBy(JudgementResult result)
        {
            var note = result.HitObject;

            if (!result.IsHit || !result.Judgement.MaxResult.IsBasic() || !HitEventExtensions.AffectsUnstableRate(note, result.Type) || HitWindowOf(note) is not (> 0 and double window))
                return null;

            // The end of a long note in mania can be further off than its windows say.
            double missWindow = MissWindowOf(note);
            return Math.Abs(result.TimeOffset) / (missWindow > 0 && note.MaximumJudgementOffset > missWindow ? window * note.MaximumJudgementOffset / missWindow : window);
        }

        /// <summary>
        /// How far from its time a press still counts for an object, as a miss outside its <see cref="HitWindowOf"/>.
        /// </summary>
        protected static double MissWindowOf(HitObject hitObject)
        {
            double hit = HitWindowOf(hitObject);

            if (hitObject.HitWindows is not HitWindows windows || windows == HitWindows.Empty || !windows.IsHitResultAllowed(HitResult.Miss))
                return hit;

            return Math.Max(hit, windows.WindowFor(HitResult.Miss));
        }
    }

    /// <summary>
    /// Rewind Trainer: what the rewind's pause shows for a miss (2026-12-21, "show me what I did wrong"): a ring where it should have been, a dot where it was.
    /// In screen space, taken when the miss is new.
    /// </summary>
    /// <param name="Target">The middle of where it should have been: the circle, the slider's ball, the note's column at the judgement line.</param>
    /// <param name="Radius">How far from <paramref name="Target"/> still counts, on the screen.</param>
    /// <param name="Pressed">Where it was: the cursor, or the column that was pressed.</param>
    public readonly record struct MissMark(Vector2 Target, float Radius, Vector2 Pressed)
    {
        /// <summary>
        /// For osu!: where the cursor was, in the playfield's units, for the record.
        /// </summary>
        public AimMiss? Aim { get; init; }

        /// <summary>
        /// For osu!: the cursor left a slider's follow circle while a button was held. <see cref="Aim"/> is then measured in follow-circle radii, and its way is the ball's.
        /// </summary>
        public bool Slider { get; init; }

        /// <summary>
        /// For a slider: its whole way from its start, on the screen. The ring is the ball when the cursor left it.
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<Vector2>? BallPath { get; init; }

        /// <summary>
        /// For a slider: how far from its ball the cursor could be, on the screen.
        /// </summary>
        public float? FollowRadius { get; init; }

        /// <summary>
        /// For notes that scroll: the mark where the note is now, so it goes back with it in a rewind and stays on it.
        /// </summary>
        public Func<MissMark>? Follow { get; init; }

        /// <summary>
        /// For mania: the column pressed less the column of the note (-1: the one to its left).
        /// </summary>
        public int? WrongBy { get; init; }

        /// <summary>
        /// For a press that was too early (below 0) or too late: by how much, in the song's milliseconds.
        /// </summary>
        public double? OffBy { get; init; }

        /// <summary>
        /// For mania: it was pressed at the same moment as a note it isn't in a chord with.
        /// </summary>
        public bool Together { get; init; }

        /// <summary>
        /// When the note it's on is, if that can be another one than the rewind is for: the key that split a chord isn't always the last.
        /// </summary>
        public double? NoteTime { get; init; }

        /// <summary>
        /// Nothing was pressed, so there's only the ring.
        /// </summary>
        public bool NotPressed { get; init; }

        /// <summary>
        /// The note that was missed, for where the mark goes if that moves (<see cref="MissCauses.Moved(MissMark, NotesMoved)"/>). Null if there's none, as for a press for nothing.
        /// </summary>
        public HitObject? Note { get; init; }

        /// <summary>
        /// For mania: the column that was pressed, if it isn't the note's.
        /// </summary>
        public int? Lane { get; init; }

        /// <summary>
        /// For catch: where the catcher was, in the playfield's units.
        /// </summary>
        public Vector2? Pointer { get; init; }

        /// <summary>
        /// When the press was that <see cref="Pressed"/> is about, if it was before the miss itself.
        /// </summary>
        public double? PressedAt { get; init; }

        /// <summary>
        /// For a click <see cref="AimMiss.SHORT"/> of its circle: when the cursor got onto it after the click, from the circle's time (below 0: before it), or
        /// <see cref="double.PositiveInfinity"/> if it didn't before the circle was missed. Null if that isn't known.
        /// </summary>
        /// <remarks>
        /// "Too short" was three mistakes in one, each with something else to do about it (2026-12-22, from 2,643 of them in the player's replays). In 49% the click was right on the beat
        /// and the cursor came 51 ms after it, in 20% the click came 44 ms before the beat and the cursor was there by then, and in 31% the cursor stopped before it got there.
        /// </remarks>
        public double? CursorCame { get; init; }

        /// <summary>
        /// For a click <see cref="AimMiss.SHORT"/> of its circle: how much later than usual the cursor left the note before, in the song's milliseconds, if it would have been there in time
        /// otherwise (<see cref="Mods.HandLeaving"/>). The mark is on that note then, as that's where it went wrong, and the one that was missed is <see cref="Missed"/>.
        /// </summary>
        public double? LeftLate { get; init; }

        /// <summary>
        /// The note that was missed, on the screen, if the mark is on another one.
        /// </summary>
        public (Vector2 at, float radius)? Missed { get; init; }

        /// <summary>
        /// How many times in a row this note was missed the same way in this play, this one counted. 0 if it wasn't counted.
        /// </summary>
        public int Times { get; init; }

        /// <summary>
        /// For a slider that was let go of: the way of its ball while it was held, on the screen.
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<Vector2>? HeldPath { get; init; }

        /// <summary>
        /// The cursor was on it, so how far it was from the middle has nothing to do with the mistake.
        /// </summary>
        public bool OnIt { get; init; }

        /// <summary>
        /// There was nothing to hit, so there's only the press.
        /// </summary>
        public bool NothingThere { get; init; }

        /// <summary>
        /// For what has to be finished (a spinner, a drum roll): how much of it was, from 0 to 1.
        /// </summary>
        public double? Finished { get; init; }

        /// <summary>
        /// For a click that came too early in osu!: how big the closing ring still was then, on the screen.
        /// </summary>
        public float? ClosingRadius { get; init; }

        /// <summary>
        /// It was hit, but not as well as it had to be: where only an SS will do (2026-12-24: "make visual inticators for SS that say not pressed perfectly or something").
        /// </summary>
        public bool NotPerfect { get; init; }

        /// <summary>
        /// It was hit, but further off than it may be in that part of a Practice map (<see cref="Mods.PracticeAccuracy"/>, 2026-12-24: "if you miss because it uses that for the visual indicator to
        /// say that").
        /// </summary>
        public bool NotAccurate { get; init; }

        /// <summary>
        /// What was wrong, where the rest of the mark doesn't tell.
        /// </summary>
        public string? Reason { get; init; }

        /// <summary>
        /// What was wrong, in a few words.
        /// </summary>
        public string? Says => (NotAccurate ? "not accurate enough" : NotPerfect ? "not perfect" : null) is string hit ? wrong is string how ? $"{hit}, {how}" : hit : wrong;

        private string? wrong => Reason ?? (NotPressed ? "not pressed"
            : WrongBy != null ? "wrong key"
            : Together ? "pressed together"
            : OffBy != null ? OffBy < 0 ? "too early" : "too late"
            : Slider ? "left the slider"
            : Aim?.Kind switch { AimMiss.SHORT => shortBecause, AimMiss.PAST => "too far", AimMiss.SIDE => "off to the side", _ => null });

        /// <summary>
        /// What's said, and recorded, where the cursor came too late: because it left the circle before too late, or for no reason that's known.
        /// </summary>
        public const string LEFT_LATE = "left too late", CAME_LATE = "cursor too late";

        private string shortBecause => LeftLate != null ? LEFT_LATE : CursorCame switch { null => "too short", double.PositiveInfinity => "stopped short", <= 0 => "clicked too soon", _ => CAME_LATE };
    }

    /// <summary>
    /// Rewind Trainer: a click in time that missed by where the cursor was (2026-12-21, from the player's replays: 39% still on the way there, 26% past it,
    /// 35% to the side). Positions are in the playfield's own units.
    /// </summary>
    /// <param name="Clicked">Where the cursor was at the click.</param>
    /// <param name="Target">The middle of the note that was missed.</param>
    /// <param name="Radius">The note's radius.</param>
    /// <param name="From">Where the cursor came from: the end of the note before. The same as <paramref name="Target"/> if there's none.</param>
    public readonly record struct AimMiss(Vector2 Clicked, Vector2 Target, float Radius, Vector2 From)
    {
        public const string SHORT = "short";
        public const string PAST = "past";
        public const string SIDE = "side";

        private Vector2 way => (Target - From).Length > Radius ? Vector2.Normalize(Target - From) : Vector2.Zero;

        /// <summary>
        /// How far past the note the click was along the way to it, in radii: below 0 short of it, still on the way.
        /// </summary>
        public float Along => Vector2.Dot(Clicked - Target, way) / Radius;

        /// <summary>
        /// How far off to the side of the way to it the click was, in radii (all of the distance if there's no way to speak of).
        /// </summary>
        public float Sideways => way == Vector2.Zero ? (Clicked - Target).Length / Radius : Math.Abs(Vector2.Dot(Clicked - Target, way.PerpendicularLeft)) / Radius;

        /// <summary>
        /// <see cref="SHORT"/>, <see cref="PAST"/> or <see cref="SIDE"/>: whichever of the two directions it was off by more.
        /// </summary>
        public string Kind => Sideways >= Math.Abs(Along) ? SIDE : Along < 0 ? SHORT : PAST;
    }

    /// <summary>
    /// <see cref="MissCauses"/> for a ruleset whose notes are hit by pressing its actions. It keeps the last presses in a ring, so watching costs nothing per frame
    /// (2026-12: the player had lag before): no allocation for a press, a short look back for a miss.
    /// </summary>
    public abstract partial class MissCauses<TAction> : MissCauses, IKeyBindingHandler<TAction>
        where TAction : struct
    {
        /// <summary>
        /// One press of an action.
        /// </summary>
        protected struct Press
        {
            /// <summary>
            /// When, in the song's time.
            /// </summary>
            public double Time;

            public TAction Action;

            /// <summary>
            /// Where the cursor was, in the playfield's own units, for modes where that matters (<see cref="PositionOf"/>).
            /// </summary>
            public Vector2 Position;

            /// <summary>
            /// Whether it hit a note, so it wasn't for another one.
            /// </summary>
            public bool Used;
        }

        /// <summary>
        /// More than are ever pressed within a note's miss window, even when the song is slowed down a lot.
        /// </summary>
        private const int capacity = 64;

        private readonly Press[] presses = new Press[capacity];
        private int newest = -1;

        /// <summary>
        /// How many presses are kept.
        /// </summary>
        protected int PressCount { get; private set; }

        /// <summary>
        /// A press kept, the latest first.
        /// </summary>
        /// <param name="ago">0 for the latest, up to <see cref="PressCount"/> - 1.</param>
        protected ref Press PressAt(int ago) => ref presses[(newest - ago + capacity) % capacity];

        private readonly DrawableRuleset drawableRuleset;

        protected MissCauses(DrawableRuleset drawableRuleset)
        {
            this.drawableRuleset = drawableRuleset;

            // Before anything else that hears of results: those may ask for a cause straight away.
            drawableRuleset.NewResult += markUsed;
            drawableRuleset.RevertResult += OnRevertResult;
        }

        /// <summary>
        /// Called for every result, before anything else hears of it.
        /// </summary>
        protected virtual void OnNewResult(JudgementResult result)
        {
        }

        /// <summary>
        /// Called when a result is undone, as a rewind goes back past it.
        /// </summary>
        protected virtual void OnRevertResult(JudgementResult result)
        {
        }

        /// <summary>
        /// Whether a press of an action can hit something, so it's kept.
        /// </summary>
        protected virtual bool Counts(TAction action) => true;

        /// <summary>
        /// Where a press at a place on the screen is, in the units the notes are placed in. Only for modes where that matters.
        /// </summary>
        protected virtual Vector2 PositionOf(Vector2 screenSpacePosition) => Vector2.Zero;

        /// <summary>
        /// Whether an object is hit by a press, so a press it was hit by was for it and no other.
        /// </summary>
        protected virtual bool IsPressedFor(HitObject hitObject) => false;

        /// <summary>
        /// Whether a press can be the one that hit an object (<see cref="IsPressedFor"/>).
        /// </summary>
        protected virtual bool CanHit(in Press press, HitObject hitObject) => true;

        public virtual bool OnPressed(KeyBindingPressEvent<TAction> e)
        {
            if (!e.Repeat && Counts(e.Action))
            {
                newest = (newest + 1) % capacity;
                PressCount = Math.Min(PressCount + 1, capacity);
                presses[newest] = new Press { Time = Time.Current, Action = e.Action, Position = PositionOf(e.ScreenSpaceMousePosition) };
            }

            // Only watching.
            return false;
        }

        /// <summary>
        /// The last time an action was let go of, and which.
        /// </summary>
        protected (double time, TAction action)? LastRelease { get; private set; }

        public void OnReleased(KeyBindingReleaseEvent<TAction> e)
        {
            if (Counts(e.Action))
                LastRelease = (Time.Current, e.Action);
        }

        protected override void Update()
        {
            base.Update();

            // Presses after a rewind's landing never happened, as far as the notes after it are concerned.
            while (PressCount > 0 && presses[newest].Time > Time.Current)
            {
                newest = (newest - 1 + capacity) % capacity;
                PressCount--;
            }
        }

        private void markUsed(JudgementResult result)
        {
            OnNewResult(result);

            if (!result.IsHit || !IsPressedFor(result.HitObject))
                return;

            // A press hits in the moment it's made.
            for (int ago = 0; ago < PressCount; ago++)
            {
                ref var press = ref PressAt(ago);

                if (press.Time < result.TimeAbsolute - 1)
                    return;

                if (!press.Used && press.Time <= result.TimeAbsolute + 1 && CanHit(press, result.HitObject))
                {
                    press.Used = true;
                    return;
                }
            }
        }

        protected override void Dispose(bool isDisposing)
        {
            drawableRuleset.NewResult -= markUsed;
            drawableRuleset.RevertResult -= OnRevertResult;
            base.Dispose(isDisposing);
        }
    }
}
