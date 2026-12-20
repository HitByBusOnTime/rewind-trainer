// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Catch.UI
{
    /// <summary>
    /// Rewind Trainer: in catch nothing is pressed for a fruit, so every miss is the catcher being somewhere else (see <see cref="MissCauses"/>).
    /// </summary>
    public partial class CatchMissCauses : MissCauses
    {
        public override string? CauseOf(JudgementResult result) => AIM;
    }
}
