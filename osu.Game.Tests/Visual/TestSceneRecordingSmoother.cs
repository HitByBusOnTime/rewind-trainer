// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Threading;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Game.Performance;
using osu.Game.Screens.Play;

namespace osu.Game.Tests.Visual
{
    [HeadlessTest]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public partial class TestSceneRecordingSmoother : OsuTestScene
    {
        [Cached(typeof(ILocalUserPlayInfo))]
        private readonly PlayInfo playInfo = new PlayInfo();

        private double drawn;

        [Resolved]
        private GameHost host { get; set; } = null!;

        private (double draw, double update) before;
        private Mutex? capturing;
        private MemoryMappedFile? info;

        /// <summary>
        /// What OBS leaves while it captures a program, made here in its place.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)] // Its frame rate can't be read.
        public void TestDrawsAtARateForTheVideoWhileObsCaptures(bool says)
        {
            AddStep("own limits", () =>
            {
                before = (host.MaximumDrawHz, host.MaximumUpdateHz);
                drawn = 299;
                playInfo.State.Value = LocalUserPlayingState.NotPlaying;
                (host.MaximumDrawHz, host.MaximumUpdateHz) = (100, 200);
                Child = new OnFiftyHertz(() => drawn);
            });
            AddWaitStep("wait", 5);
            AddAssert("its own rate", limits, () => Is.EqualTo((100, 200)));

            AddStep("OBS captures", () =>
            {
                if (says)
                {
                    info = MemoryMappedFile.CreateNew($"CaptureHook_HookInfo{Environment.ProcessId}", 648);
                    using (var view = info.CreateViewAccessor()) view.Write(56, 1_000_000_000ul / 120);
                }

                capturing = new Mutex(false, $"CaptureHook_KeepAlive{Environment.ProcessId}");
            });
            AddUntilStep("300 frames a second", limits, () => Is.EqualTo((300, 600)));

            AddStep("frame limiter changes", () => (host.MaximumDrawHz, host.MaximumUpdateHz) = (200, 400));
            AddUntilStep("300 again", limits, () => Is.EqualTo((300, 600)));

            AddStep("OBS stops", stopCapturing);
            AddUntilStep("its own rate again", limits, () => Is.EqualTo((200, 400)));
        }

        /// <summary>
        /// In the player's first recording the song list was slow while it loaded, and the whole map after it was drawn 120 times a second instead of 300.
        /// </summary>
        [Test]
        public void TestOnlyDrawsLessIfAMapIsTooSlow()
        {
            AddStep("OBS captures, at 144 frames a second", () =>
            {
                before = (host.MaximumDrawHz, host.MaximumUpdateHz);
                (host.MaximumDrawHz, host.MaximumUpdateHz) = (100, 200);
                drawn = 144;
                playInfo.State.Value = LocalUserPlayingState.NotPlaying;
                capturing = new Mutex(false, $"CaptureHook_KeepAlive{Environment.ProcessId}");
                Child = new OnFiftyHertz(() => drawn);
            });
            AddUntilStep("300 frames a second", limits, () => Is.EqualTo((300, 600)));
            AddWaitStep("wait in song select", 5);
            AddAssert("still 300", limits, () => Is.EqualTo((300, 600)));

            AddStep("play a map at 299", () =>
            {
                drawn = 299;
                playInfo.State.Value = LocalUserPlayingState.Playing;
            });
            AddWaitStep("wait", 5);
            AddAssert("still 300", limits, () => Is.EqualTo((300, 600)));

            AddStep("it gets too slow", () => drawn = 144);
            AddUntilStep("120 frames a second", limits, () => Is.EqualTo((120, 240)));

            AddStep("another map, right after it", () =>
            {
                drawn = 299;
                playInfo.State.Value = LocalUserPlayingState.NotPlaying;
                playInfo.State.Value = LocalUserPlayingState.Playing;
            });
            AddUntilStep("300 again", limits, () => Is.EqualTo((300, 600)));

            AddStep("OBS stops", stopCapturing);
            AddUntilStep("its own rate again", limits, () => Is.EqualTo((100, 200)));
        }

        [TearDownSteps]
        public void TearDownSteps() => AddStep("put back", () =>
        {
            stopCapturing();
            Clear();
            (host.MaximumDrawHz, host.MaximumUpdateHz) = before;
        });

        private (int, int) limits() => ((int)Math.Round(host.MaximumDrawHz), (int)Math.Round(host.MaximumUpdateHz));

        private void stopCapturing()
        {
            capturing?.Dispose();
            info?.Dispose();
            capturing = null;
            info = null;
        }

        private class PlayInfo : ILocalUserPlayInfo
        {
            public readonly Bindable<LocalUserPlayingState> State = new Bindable<LocalUserPlayingState>();

            public IBindable<LocalUserPlayingState> PlayingState => State;
        }

        private partial class OnFiftyHertz : RecordingSmoother
        {
            private readonly Func<double> drawn;

            public OnFiftyHertz(Func<double> drawn)
            {
                this.drawn = drawn;
            }

            protected override double TimeBetweenChecks => 10;
            protected override double ScreenRate => 49.99;
            protected override double? FramesDrawn => drawn();
        }
    }
}
