// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Game.Overlays;
using osu.Game.Configuration;
using osu.Game.Online.PracticeSharing;
using osu.Game.Overlays.Dialog;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Bindables;

namespace osu.Game.Tests.Visual.Settings
{
    /// <summary>
    /// Nothing is shared without a yes, and the question isn't asked again either way.
    /// </summary>
    public partial class TestSceneShareDataDialog : OsuTestScene
    {
        [Resolved]
        private OsuConfigManager config { get; set; } = null!;

        /// <summary>
        /// The game asks at the start only until it was answered. A server that answers nothing, so nothing goes anywhere.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TestAskedOnlyOnce(bool asked)
        {
            DialogOverlay dialogs = null!;

            AddStep(asked ? "answered before" : "not asked yet", () =>
            {
                config.SetValue(OsuSetting.SharePracticeDataAsked, asked);
                config.SetValue(OsuSetting.SharePracticeData, false);
            });
            AddStep("start", () => Child = new DependencyProvidingContainer
            {
                RelativeSizeAxes = Axes.Both,
                CachedDependencies = new (Type, object)[] { (typeof(IDialogOverlay), dialogs = new DialogOverlay()) },
                Children = new Drawable[] { dialogs, new PracticeDataSharing(new Uri("http://localhost:9/")) },
            });

            if (asked)
            {
                AddWaitStep("a while", 40);
                AddAssert("not asked", () => dialogs.CurrentDialog == null);
            }
            else
                AddUntilStep("asked", () => dialogs.CurrentDialog is ShareDataDialog);

            AddStep("put back", () =>
            {
                dialogs.CurrentDialog?.Hide();
                config.SetValue(OsuSetting.SharePracticeDataAsked, false);
            });
        }

        /// <summary>
        /// The game starts with the intro, where no pop-up can show: the question waits for the menu instead of being lost
        /// (2026-12-21: nobody was ever asked).
        /// </summary>
        [Test]
        public void TestAskedOnceThePopUpCanBeSeen()
        {
            DialogOverlay dialogs = null!;
            var overlays = new Overlays();

            AddStep("not asked yet", () =>
            {
                config.SetValue(OsuSetting.SharePracticeDataAsked, false);
                config.SetValue(OsuSetting.SharePracticeData, false);
            });
            AddStep("start in the intro", () =>
            {
                overlays.Mode.Value = OverlayActivation.Disabled;
                Child = new DependencyProvidingContainer
                {
                    RelativeSizeAxes = Axes.Both,
                    CachedDependencies = new (Type, object)[] { (typeof(IDialogOverlay), dialogs = new DialogOverlay()), (typeof(IOverlayManager), overlays) },
                    Children = new Drawable[] { dialogs, new PracticeDataSharing(new Uri("http://localhost:9/")) },
                };
            });
            AddWaitStep("the intro plays", 40);
            AddAssert("nothing up", () => dialogs.CurrentDialog == null);
            AddStep("the menu", () => overlays.Mode.Value = OverlayActivation.All);
            AddUntilStep("asked", () => dialogs.CurrentDialog is ShareDataDialog && dialogs.State.Value == Visibility.Visible);
            AddStep("put back", () =>
            {
                dialogs.CurrentDialog?.Hide();
                config.SetValue(OsuSetting.SharePracticeDataAsked, false);
            });
        }

        private class Overlays : IOverlayManager
        {
            public readonly Bindable<OverlayActivation> Mode = new Bindable<OverlayActivation>(OverlayActivation.All);

            public IBindable<OverlayActivation> OverlayActivationMode => Mode;

            public IDisposable RegisterBlockingOverlay(OverlayContainer overlayContainer) => new InvokeOnDisposal(() => { });

            public void ShowBlockingOverlay(OverlayContainer overlay)
            {
            }

            public void HideBlockingOverlay(OverlayContainer overlay)
            {
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TestAnswer(bool yes)
        {
            ShareDataDialog dialog = null!;

            AddStep("not asked yet", () =>
            {
                config.SetValue(OsuSetting.SharePracticeDataAsked, false);
                config.SetValue(OsuSetting.SharePracticeData, !yes);
            });
            AddStep("ask", () => Child = dialog = new ShareDataDialog());
            AddUntilStep("shown", () => dialog.IsLoaded);
            AddStep(yes ? "yes" : "no", () =>
            {
                if (yes)
                    dialog.PerformOkAction();
                else
                    dialog.PerformAction<PopupDialogCancelButton>();
            });
            AddUntilStep("asked", () => config.Get<bool>(OsuSetting.SharePracticeDataAsked));
            AddAssert(yes ? "shared" : "not shared", () => config.Get<bool>(OsuSetting.SharePracticeData) == yes);
            AddStep("put back", () =>
            {
                config.SetValue(OsuSetting.SharePracticeDataAsked, false);
                config.SetValue(OsuSetting.SharePracticeData, false);
            });
        }
    }
}
