// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Screens.Play;

namespace osu.Game.Tests.Visual.Gameplay
{
    /// <summary>
    /// A play without a rewind mod goes into the practice record too, so the Practice map learns from it (2026-12-19: "make it get data for pratice maps using
    /// all the mods not just rewind oveload and just normal plays").
    /// </summary>
    public partial class TestSceneNormalPlayRecord : PlayerTestScene
    {
        protected override Ruleset CreatePlayerRuleset() => new OsuRuleset();

        protected override bool HasCustomSteps => true;

        private List<JObject> record()
        {
            if (!LocalStorage.Exists(PracticeLog.FILENAME))
                return new List<JObject>();

            using (var stream = LocalStorage.GetStream(PracticeLog.FILENAME, FileAccess.Read, FileMode.Open))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd().Split('\n').Where(l => l.Length > 0).Select(JObject.Parse).ToList();
        }

        private int linesOf(string type) => record().Count(l => (string?)l["t"] == type);

        [Test]
        public void TestANormalPlayIsRecorded()
        {
            AddStep("nothing recorded", () => LocalStorage.Delete(PracticeLog.FILENAME));
            AddStep("play with No Fail (the test's), without hitting", () => LoadPlayer());
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddUntilStep("notes missed", () => Player.ChildrenOfType<NormalPlayRecord>().Single().Missed, () => Is.GreaterThan(2));
            AddAssert("the misses wait while it plays", () => linesOf("slip"), () => Is.Zero);

            AddStep("pause", () => Player.Pause());
            AddUntilStep("now they're written", () => linesOf("slip"), () => Is.GreaterThan(2));
            AddAssert("a play without a rewind mod, with its mods", () =>
            {
                var play = record().Single(l => (string?)l["t"] == "play");
                return play["mod"]?.Type == JTokenType.Null && play["mods"]!.Select(m => (string?)m["acronym"]).SequenceEqual(new[] { "NF" });
            });

            AddStep("leave", () => Stack.Exit());
            AddUntilStep("it ends", () => linesOf("end"), () => Is.EqualTo(1));
        }

        [Test]
        public void TestARewindModRecordsItsOwnPlay()
        {
            AddStep("play with Rewind Overload", () => LoadPlayer(new Mod[] { new OsuModRewindOverloadOnMiss() }));
            AddUntilStep("player loaded", () => Player.IsLoaded && Player.Alpha == 1);
            AddAssert("not twice", () => Player.ChildrenOfType<NormalPlayRecord>(), () => Is.Empty);
        }
    }
}
