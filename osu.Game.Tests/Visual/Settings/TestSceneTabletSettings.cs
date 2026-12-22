// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using Moq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Input.Handlers;
using osu.Framework.Input.Handlers.Mouse;
using osu.Framework.Input.Handlers.Tablet;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Framework.Utils;
using osu.Game.Graphics.Containers;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Input;
using osu.Game.Overlays;
using osu.Game.Overlays.Notifications;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections.Input;
using osu.Game.Screens.Play;
using osu.Game.Tests.NonVisual;
using osuTK;

namespace osu.Game.Tests.Visual.Settings
{
    [TestFixture]
    public partial class TestSceneTabletSettings : OsuTestScene
    {
        private TestTabletHandler tabletHandler;
        private TabletSettings settings;

        [Cached]
        private OverlayColourProvider colourProvider = new OverlayColourProvider(OverlayColourScheme.Purple);

        [SetUpSteps]
        public void SetUpSteps()
        {
            AddStep("create settings", () =>
            {
                tabletHandler = new TestTabletHandler();

                Children = new Drawable[]
                {
                    new OsuScrollContainer(Direction.Vertical)
                    {
                        RelativeSizeAxes = Axes.Both,
                        Child = settings = new TabletSettings(tabletHandler)
                        {
                            RelativeSizeAxes = Axes.None,
                            Width = SettingsPanel.PANEL_WIDTH,
                            Anchor = Anchor.TopCentre,
                            Origin = Anchor.TopCentre,
                        }
                    }
                };
            });

            AddStep("set square size", () => tabletHandler.SetTabletSize(new Vector2(100, 100)));
        }

        [Test]
        public void TestVariousTabletSizes()
        {
            AddStep("Test with wide tablet", () => tabletHandler.SetTabletSize(new Vector2(160, 100)));
            AddStep("Test with square tablet", () => tabletHandler.SetTabletSize(new Vector2(300, 300)));
            AddStep("Test with tall tablet", () => tabletHandler.SetTabletSize(new Vector2(100, 300)));
            AddStep("Test with very tall tablet", () => tabletHandler.SetTabletSize(new Vector2(100, 700)));
            AddStep("Test no tablet present", () => tabletHandler.SetTabletSize(Vector2.Zero));
        }

        /// <summary>
        /// Clicks that land where another area would have put them on their circles: once no map is played the area goes there by itself, and the player is told.
        /// Set back by hand it stays, whatever is played with it (2026-12-22, "auto adjust should be automatic").
        /// </summary>
        [Test]
        public void TestAdjustsByItself()
        {
            var old = new AimSettings { Tablet = true, Area = new Vector2(140, 88), Middle = new Vector2(76, 48), Rotation = 180, Screen = new Vector2(910, 512) };
            var right = old with { Area = new Vector2(126, 84), Middle = new Vector2(78, 47) };

            startWith(() => new AimAutoAdjust(tabletHandler));
            AddStep("a tablet with an area", () =>
            {
                tabletHandler.SetTabletSize(new Vector2(152, 95));
                set(old);
            });

            AddStep("one play", () => play(1));
            AddUntilStep("looked at", () => adjuster.Looked, () => Is.EqualTo(1));
            AddAssert("not sure yet, so nothing changed", () => now().SameAs(old) && told.Count == 0);

            AddStep("keep the aspect ratio", () => settings.ChildrenOfType<FormCheckBox>().Single().Current.Value = true);
            AddStep("playing", () => playing.Value = LocalUserPlayingState.Playing);
            AddStep("more plays", () => play(11));
            AddWaitStep("play on", 5);
            AddAssert("nothing changed in the middle of a play", () => now().SameAs(old) && adjuster.Looked == 1);

            AddStep("done playing", () => playing.Value = LocalUserPlayingState.NotPlaying);
            AddUntilStep("adjusted", () => !now().SameAs(old));
            AddWaitStep("let the sliders follow", 3);
            AddAssert("to the right area", () => (now().Area - right.Area).Length + (now().Middle - right.Middle).Length, () => Is.LessThan(2.5f));
            AddAssert("shown in the sliders", () => settings.ChildrenOfType<FormSliderBar<float>>().Any(s => s.Current.Value == tabletHandler.AreaSize.Value.X));
            AddAssert("told once, with the old and the new", () => told.Single(), () => Does.StartWith("Your tablet area was adjusted").And.Contains("width 140 to 12").And.Contains("height 88 to "));

            AddStep("set back by hand", () => set(old));
            AddStep("play more", () => play(5));
            AddUntilStep("looked at", () => adjuster.Looked, () => Is.EqualTo(3));
            AddAssert("stays", () => now().SameAs(old) && told.Count == 1);

            void play(int plays)
            {
                var random = new Random(plays);

                for (int i = 0; i < plays; i++)
                    AimRecord.Write(storage, old, AimAdjustTest.Clicks(random, 300, target => AimAdjust.OnScreen(old, AimAdjust.OnTablet(right, target)), 15));

                adjuster.PlayRecorded(old);
            }

            void set(AimSettings to)
            {
                tabletHandler.AreaSize.Value = to.Area;
                tabletHandler.AreaOffset.Value = to.Middle;
                tabletHandler.Rotation.Value = to.Rotation;
            }

            AimSettings now() => AimSettings.Of(tabletHandler, Vector2.One);
        }

        /// <summary>
        /// The same for a mouse the hand moves too far. Plays from before the sensitivity was changed by hand say nothing.
        /// </summary>
        [Test]
        public void TestAdjustsMouseByItself()
        {
            MouseHandler mouse = null;

            startWith(() => new AimAutoAdjust(mouse: mouse = new MouseHandler { UseRelativeMode = { Value = true }, Sensitivity = { Value = 1.5 } }));

            AddStep("changed by hand since", () => play(12));
            AddWaitStep("wait", 5);
            AddAssert("nothing to look at", () => adjuster.Looked == 0 && adjuster.Waiting == null && mouse.Sensitivity.Value == 1.5);

            AddStep("as it was played with", () => mouse.Sensitivity.Value = 1);
            AddStep("a play", () => play(1));
            AddUntilStep("adjusted", () => mouse.Sensitivity.Value, () => Is.EqualTo(0.8).Within(0.02));
            AddAssert("told", () => told.Single(), () => Does.StartWith("Your mouse sensitivity was adjusted to where your clicks land: 1x to 0."));

            void play(int plays)
            {
                var random = new Random(plays);
                var played = new AimSettings { Sensitivity = 1 };

                for (int i = 0; i < plays; i++)
                    AimRecord.Write(storage, played, AimAdjustTest.Clicks(random, 300, at => at, 15, 1 / 0.8));

                adjuster.PlayRecorded(played);
            }
        }

        private AimAutoAdjust adjuster;
        private Bindable<LocalUserPlayingState> playing;
        private readonly List<string> told = new List<string>();

        private void startWith(Func<AimAutoAdjust> create) => AddStep("no plays yet", () =>
        {
            storage.Delete(AimRecord.FILENAME);
            told.Clear();
            playing = new Bindable<LocalUserPlayingState>();

            var playInfo = new Mock<ILocalUserPlayInfo>();
            playInfo.SetupGet(p => p.PlayingState).Returns(playing);

            var notifications = new Mock<INotificationOverlay>();
            notifications.Setup(n => n.Post(It.IsAny<Notification>())).Callback((Notification n) => told.Add(n.Text.ToString()));

            Add(new DependencyProvidingContainer
            {
                RelativeSizeAxes = Axes.Both,
                CachedDependencies = new (Type, object)[] { (typeof(ILocalUserPlayInfo), playInfo.Object), (typeof(INotificationOverlay), notifications.Object) },
                Child = adjuster = create(),
            });
        });

        [Resolved]
        private Storage storage { get; set; }

        [Test]
        public void TestWideAspectRatioValidity()
        {
            AddStep("Test with wide tablet", () => tabletHandler.SetTabletSize(new Vector2(160, 100)));

            AddStep("Reset to full area", () => settings.ChildrenOfType<DangerousSettingsButtonV2>().First().TriggerClick());
            ensureValid();

            AddStep("rotate 10", () => tabletHandler.Rotation.Value = 10);
            ensureInvalid();

            AddStep("scale down", () => tabletHandler.AreaSize.Value *= 0.9f);
            ensureInvalid();

            AddStep("scale down", () => tabletHandler.AreaSize.Value *= 0.9f);
            ensureInvalid();

            AddStep("scale down", () => tabletHandler.AreaSize.Value *= 0.9f);
            ensureValid();
        }

        [Test]
        public void TestRotationValidity()
        {
            AddAssert("area valid", () => settings.AreaSelection.IsWithinBounds);

            AddStep("rotate 90", () => tabletHandler.Rotation.Value = 90);
            ensureValid();

            AddStep("rotate 180", () => tabletHandler.Rotation.Value = 180);

            ensureValid();

            AddStep("rotate 270", () => tabletHandler.Rotation.Value = 270);

            ensureValid();

            AddStep("rotate 360", () => tabletHandler.Rotation.Value = 360);

            ensureValid();

            AddStep("rotate 0", () => tabletHandler.Rotation.Value = 0);
            ensureValid();

            AddStep("rotate 45", () => tabletHandler.Rotation.Value = 45);
            ensureInvalid();

            AddStep("rotate 0", () => tabletHandler.Rotation.Value = 0);
            ensureValid();
        }

        [Test]
        public void TestOffsetValidity()
        {
            ensureValid();
            AddStep("move right", () => tabletHandler.AreaOffset.Value = Vector2.Zero);
            ensureInvalid();
            AddStep("move back", () => tabletHandler.AreaOffset.Value = tabletHandler.AreaSize.Value / 2);
            ensureValid();
        }

        private void ensureValid() => AddAssert("area valid", () => settings.AreaSelection.IsWithinBounds);

        private void ensureInvalid() => AddAssert("area invalid", () => !settings.AreaSelection.IsWithinBounds);

        public class TestTabletHandler : InputHandler, ITabletHandler
        {
            public Bindable<Vector2> AreaOffset { get; } = new Bindable<Vector2>();
            public Bindable<Vector2> AreaSize { get; } = new Bindable<Vector2>();
            public Bindable<Vector2> OutputAreaOffset { get; } = new Bindable<Vector2>();
            public Bindable<Vector2> OutputAreaSize { get; } = new Bindable<Vector2>();

            public Bindable<float> Rotation { get; } = new Bindable<float>();

            public BindableFloat PressureThreshold { get; } = new BindableFloat
            {
                MinValue = 0f,
                MaxValue = 1f,
                Precision = 0.005f,
            };

            public IBindable<TabletInfo> Tablet => tablet;

            private readonly Bindable<TabletInfo> tablet = new Bindable<TabletInfo>();

            public override bool IsActive => true;

            public void SetTabletSize(Vector2 size)
            {
                tablet.Value = size != Vector2.Zero ? new TabletInfo($"test tablet T-{RNG.Next(999):000}", size) : null;

                AreaSize.Default = new Vector2(size.X, size.Y);

                // if it's clear the user has not configured the area, take the full area from the tablet that was just found.
                if (AreaSize.Value == Vector2.Zero)
                    AreaSize.SetDefault();

                AreaOffset.Default = new Vector2(size.X / 2, size.Y / 2);

                // likewise with the position, use the centre point if it has not been configured.
                // it's safe to assume no user would set their centre point to 0,0 for now.
                if (AreaOffset.Value == Vector2.Zero)
                    AreaOffset.SetDefault();
            }
        }
    }
}
