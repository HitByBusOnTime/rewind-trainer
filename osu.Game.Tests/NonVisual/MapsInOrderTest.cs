// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Screens.Play;
using osu.Game.Screens.Select;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class MapsInOrderTest
    {
        /// <summary>
        /// One after the other, as they are by then, without those that are gone.
        /// </summary>
        [Test]
        public void TestGoesOnToWhatIsStillThere()
        {
            var maps = Enumerable.Range(0, 4).Select(i => new GroupedBeatmap(null, new BeatmapInfo { DifficultyName = $"{i}" }) { Place = i + 1 }).ToArray();
            var newer = new BeatmapInfo { ID = maps[3].Beatmap.ID, DifficultyName = "newer" };

            var order = new MapsInOrder(maps[0], maps.Skip(1), map => map.ID == maps[1].Beatmap.ID ? null : map.ID == newer.ID ? newer : map);

            Assert.That(order.Current, Is.SameAs(maps[0]));
            Assert.That(order.HasNext, Is.True);

            Assert.That(order.MoveNext(), Is.SameAs(maps[2].Beatmap), "the one before it is gone");
            Assert.That(order.Current, Is.SameAs(maps[2]));

            Assert.That(order.MoveNext(), Is.SameAs(newer));
            Assert.That(order.Current, Is.SameAs(maps[3]));
            Assert.That(order.HasNext, Is.False);

            Assert.That(order.MoveNext(), Is.Null);
            Assert.That(order.Current, Is.SameAs(maps[3]), "still at the last one");
        }

        /// <summary>
        /// When a map is played again after the next one was already gone on to.
        /// </summary>
        [Test]
        public void TestGoesBack()
        {
            var maps = Enumerable.Range(0, 3).Select(i => new GroupedBeatmap(null, new BeatmapInfo { DifficultyName = $"{i}" }) { Place = i + 1 }).ToArray();
            var order = new MapsInOrder(maps[0], maps.Skip(1), map => map);

            order.MoveBack();
            Assert.That(order.Current, Is.SameAs(maps[0]), "nothing to go back from");

            order.MoveNext();
            order.MoveNext();
            order.MoveBack();
            Assert.That(order.Current, Is.SameAs(maps[1]));
            Assert.That(order.HasNext, Is.True);
            Assert.That(order.MoveNext(), Is.SameAs(maps[2].Beatmap));
        }
    }
}
