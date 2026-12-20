// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Allocation;
using osu.Framework.Graphics.Sprites;
using osu.Game.Configuration;
using osu.Game.Overlays.Dialog;

namespace osu.Game.Online.PracticeSharing
{
    /// <summary>
    /// Asks once whether to share the practice record (see <see cref="PracticeDataSharing"/>). Nothing is sent without a yes.
    /// </summary>
    public partial class ShareDataDialog : PopupDialog
    {
        public const string BODY = "Share your practice record anonymously: which notes you hit and missed, at what speed, with which mods and on which maps. "
                                   + "No name, account, replays or other files.\n\n"
                                   + "Turn it off any time in Settings > Gameplay, and what was shared is deleted.";

        [Resolved]
        private OsuConfigManager config { get; set; } = null!;

        public ShareDataDialog()
        {
            Icon = FontAwesome.Solid.HandsHelping;
            HeaderText = "Help make Rewind Trainer better?";
            BodyText = BODY;

            Buttons = new PopupDialogButton[]
            {
                new PopupDialogOkButton
                {
                    Text = "Yes, share it",
                    Action = () => answer(true),
                },
                new PopupDialogCancelButton
                {
                    Text = "No thanks",
                    Action = () => answer(false),
                },
            };
        }

        private void answer(bool yes)
        {
            config.SetValue(OsuSetting.SharePracticeDataAsked, true);
            config.SetValue(OsuSetting.SharePracticeData, yes);
        }
    }
}
