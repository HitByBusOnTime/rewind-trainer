// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class PracticeHistoryTest
    {
        private readonly List<string> lines = new List<string>();

        [SetUp]
        public void SetUp() => lines.Clear();

        private void play(bool speedsUp, double reached = 100, double? mapSpeed = null, string map = "a", string ruleset = "osu", string mod = "RO", string other = "")
        {
            string id = $"p{lines.Count}";
            string mods = $"{{\"acronym\":\"{mod}\"}}" + (other.Length == 0 ? string.Empty : $",{{\"acronym\":\"{other}\",\"settings\":{{\"seed\":{lines.Count}}}}}");

            lines.Add($"{{\"t\":\"play\",\"v\":3,\"id\":\"{id}\",\"ruleset\":\"{ruleset}\",\"mod\":\"{mod}\",\"mods\":[{mods}],\"map\":\"{map}\",\"start\":0,\"end\":100,\"speedsUp\":{(speedsUp ? "true" : "false")}}}");
            lines.Add($"{{\"t\":\"end\",\"id\":\"{id}\",\"reached\":{reached},\"finished\":{(reached >= 100 ? "true" : "false")},\"mapSpeed\":{mapSpeed?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}}}");
        }

        private double? read(params string[] otherMods) => PracticeHistory.LastMapSpeed(lines, "a", "osu", otherMods.Append("RO")).usual;

        [Test]
        public void TestLatestPlayCounts()
        {
            Assert.That(read(), Is.Null);

            play(true, mapSpeed: 1.31);
            play(true, mapSpeed: 1.4);
            play(false);
            Assert.That(read(), Is.EqualTo(1.4));
        }

        [Test]
        public void TestSpeedKeptUp()
        {
            (double? usual, double? keptUp) last() => PracticeHistory.LastMapSpeed(lines, "a", "osu", new[] { "RO" });

            // From before it was recorded.
            play(true, mapSpeed: 1.3);
            Assert.That(last(), Is.EqualTo(((double?)1.3, (double?)null)));

            play(true, mapSpeed: 1.1);
            lines[^1] = lines[^1].Replace("\"mapSpeed\"", "\"topSpeed\":1.25,\"mapSpeed\"");
            Assert.That(last(), Is.EqualTo(((double?)1.1, (double?)1.25)));
        }

        [Test]
        public void TestPlayLeftEarlyDoesntCount()
        {
            play(true, mapSpeed: 1.2);
            play(true, reached: 20, mapSpeed: 3);
            Assert.That(read(), Is.EqualTo(1.2));
        }

        [Test]
        public void TestOtherMapsModesAndModsDontCount()
        {
            play(true, mapSpeed: 1.5, map: "b");
            play(true, mapSpeed: 1.5, ruleset: "mania");
            play(true, mapSpeed: 1.6, other: "HR");
            Assert.That(read(), Is.Null);
            Assert.That(read("HR"), Is.EqualTo(1.6));
        }

        [TestCase("OC")]
        [TestCase("CC")]
        [TestCase("NF")]
        public void TestModsThatDontChangeThePlay(string mod)
        {
            play(true, mapSpeed: 1.4);
            Assert.That(read(mod), Is.EqualTo(1.4), "turned on since");

            play(true, mapSpeed: 1.2, other: mod);
            Assert.That(read(), Is.EqualTo(1.2), "turned off since");
        }

        [Test]
        public void TestNotMissingSaysNothingAboutNotSS()
        {
            play(true, mapSpeed: 1.4);
            play(true, mapSpeed: 0.9, mod: "OS");
            Assert.That(read(), Is.EqualTo(1.4));
            Assert.That(PracticeHistory.LastMapSpeed(lines, "a", "osu", new[] { "OS" }).usual, Is.EqualTo(0.9));
        }

        [Test]
        public void TestRandomWithAnySeedIsTheSameMap()
        {
            play(true, mapSpeed: 1.5, other: "RD");
            Assert.That(read("RD"), Is.EqualTo(1.5));
        }

        [Test]
        public void TestDamagedAndOlderLines()
        {
            lines.Add("{\"t\":\"play\",\"id\":\"cut o");
            lines.Add("{\"t\":\"play\",\"id\":\"old\",\"ruleset\":\"osu\",\"mod\":\"RO\",\"mods\":[{\"acronym\":\"RO\"}],\"map\":\"a\",\"start\":0.0,\"end\":100.0}");
            lines.Add("{\"t\":\"end\",\"id\":\"old\",\"reached\":null,\"finished\":false}");
            lines.Add("{\"t\":\"end\",\"id\":\"old\",\"reached\":100.0,\"finished\":true}");
            Assert.That(read(), Is.Null);
        }
    }
}
