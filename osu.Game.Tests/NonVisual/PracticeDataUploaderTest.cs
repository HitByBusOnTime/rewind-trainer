// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using osu.Framework.Testing;
using osu.Game.Online.PracticeSharing;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Tests.NonVisual
{
    [TestFixture]
    public class PracticeDataUploaderTest
    {
        private TemporaryNativeStorage storage = null!;
        private Server server = null!;

        [SetUp]
        public void SetUp()
        {
            storage = new TemporaryNativeStorage("practice-share");
            server = new Server();
        }

        [TearDown]
        public void TearDown() => storage.Dispose();

        private PracticeDataUploader uploader(int chunkBytes = 1 << 20) => new PracticeDataUploader(storage, new Uri("https://example.test/"), "test", server, chunkBytes);

        private void append(string file, string text)
        {
            using var stream = storage.GetStream(file, FileAccess.Write, FileMode.Append);
            stream.Write(Encoding.UTF8.GetBytes(text));
        }

        [Test]
        public void TestSendsWholeLinesOnceEach()
        {
            append(PracticeLog.FILENAME, "{\"t\":\"play\",\"id\":\"a\"}\n{\"t\":\"end\",\"id\":\"a\"}\n{\"t\":\"pla");
            append(PracticeLog.NOTES_FILENAME, "{\"t\":\"notes\",\"id\":\"a\"}\n");

            Assert.That(uploader().UploadAsync().GetAwaiter().GetResult(), Is.True);
            Assert.That(server.Received.Select(r => (r.method, r.path, r.file, r.body)), Is.EqualTo(new[]
            {
                ("POST", "/upload", "log", "{\"t\":\"play\",\"id\":\"a\"}\n{\"t\":\"end\",\"id\":\"a\"}\n"),
                ("POST", "/upload", "notes", "{\"t\":\"notes\",\"id\":\"a\"}\n"),
            }));
            Assert.That(server.Received.Select(r => r.install).Distinct().Single(), Has.Length.EqualTo(32));

            server.Received.Clear();
            Assert.That(uploader().UploadAsync().GetAwaiter().GetResult(), Is.True);
            Assert.That(server.Received, Is.Empty, "nothing new");

            append(PracticeLog.FILENAME, "y\",\"id\":\"b\"}\n");
            uploader().UploadAsync().GetAwaiter().GetResult();
            Assert.That(server.Received.Single().body, Is.EqualTo("{\"t\":\"play\",\"id\":\"b\"}\n"), "the line once it's whole");
        }

        [Test]
        public void TestNothingIsLostWhenTheServerFails()
        {
            append(PracticeLog.FILENAME, "{\"t\":\"play\",\"id\":\"a\"}\n");
            server.Status = HttpStatusCode.InternalServerError;

            Assert.That(uploader().UploadAsync().GetAwaiter().GetResult(), Is.False);

            server.Status = HttpStatusCode.OK;
            server.Received.Clear();
            Assert.That(uploader().UploadAsync().GetAwaiter().GetResult(), Is.True);
            Assert.That(server.Received.Single(r => r.file == "log").body, Is.EqualTo("{\"t\":\"play\",\"id\":\"a\"}\n"));
        }

        [Test]
        public void TestBigRecordsGoInPiecesCutAfterALine()
        {
            string[] lines = Enumerable.Range(0, 50).Select(i => $"{{\"t\":\"speed\",\"id\":\"a\",\"at\":{i}}}\n").ToArray();
            append(PracticeLog.FILENAME, string.Concat(lines));

            uploader(100).UploadAsync().GetAwaiter().GetResult();

            var pieces = server.Received.Where(r => r.file == "log").Select(r => r.body).ToList();
            Assert.That(pieces, Has.Count.GreaterThan(10));
            Assert.That(pieces.All(p => p.EndsWith('\n') && p.Length <= 100), Is.True);
            Assert.That(string.Concat(pieces), Is.EqualTo(string.Concat(lines)));
        }

        [Test]
        public void TestTurningItOffDeletesItAndStartsOver()
        {
            append(PracticeLog.FILENAME, "{\"t\":\"play\",\"id\":\"a\"}\n");
            uploader().UploadAsync().GetAwaiter().GetResult();
            string first = server.Received[0].install;

            server.Status = HttpStatusCode.ServiceUnavailable;
            Assert.That(uploader().DeleteAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(uploader().DeletePending, Is.True, "tried again later");

            server.Status = HttpStatusCode.OK;
            server.Received.Clear();
            Assert.That(uploader().DeletePendingAsync().GetAwaiter().GetResult(), Is.True);
            Assert.That(server.Received.Select(r => (r.method, r.install)), Is.EqualTo(new[] { ("DELETE", first) }));
            Assert.That(uploader().DeletePending, Is.False);

            server.Received.Clear();
            uploader().UploadAsync().GetAwaiter().GetResult();
            Assert.That(server.Received.Single(r => r.file == "log").install, Is.Not.EqualTo(first), "a new id");
            Assert.That(server.Received.Single(r => r.file == "log").body, Is.EqualTo("{\"t\":\"play\",\"id\":\"a\"}\n"), "all of it again");
        }

        [Test]
        public void TestARecordStartedAgainIsSentFromItsStart()
        {
            append(PracticeLog.FILENAME, "{\"t\":\"play\",\"id\":\"a\"}\n{\"t\":\"end\",\"id\":\"a\"}\n");
            uploader().UploadAsync().GetAwaiter().GetResult();

            storage.Delete(PracticeLog.FILENAME);
            append(PracticeLog.FILENAME, "{\"t\":\"play\",\"id\":\"c\"}\n");
            server.Received.Clear();
            uploader().UploadAsync().GetAwaiter().GetResult();

            Assert.That(server.Received.Single(r => r.file == "log").body, Is.EqualTo("{\"t\":\"play\",\"id\":\"c\"}\n"));
        }

        /// <summary>
        /// The real requests against the server's own code: run the data server's `node serve_local.mjs` and set ZZ_SHARE_URL=http://localhost:8787/.
        /// </summary>
        [Test]
        [Explicit("needs the server running")]
        public void TestAgainstTheServer()
        {
            string? url = Environment.GetEnvironmentVariable("ZZ_SHARE_URL");

            if (url == null)
                Assert.Ignore("ZZ_SHARE_URL isn't set");

            append(PracticeLog.FILENAME, "{\"t\":\"play\",\"id\":\"a\"}\n{\"t\":\"end\",\"id\":\"a\"}\n");
            append(PracticeLog.NOTES_FILENAME, "{\"t\":\"notes\",\"id\":\"a\",\"tries\":[[1.0,2.0,0,1.0]]}\n");

            var real = new PracticeDataUploader(storage, new Uri(url!), "test");

            Assert.That(real.UploadAsync().GetAwaiter().GetResult(), Is.True, "sent");
            Assert.That(real.DeleteAsync().GetAwaiter().GetResult(), Is.True, "deleted");
        }

        /// <summary>
        /// Takes the requests instead of a server, and unzips what they send.
        /// </summary>
        private class Server : HttpMessageHandler
        {
            public readonly List<(string method, string path, string install, string? file, string body)> Received = new List<(string, string, string, string?, string)>();

            public HttpStatusCode Status = HttpStatusCode.OK;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = string.Empty;

                if (request.Content != null)
                {
                    using var zip = new GZipStream(new MemoryStream(await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)), CompressionMode.Decompress);
                    using var reader = new StreamReader(zip);
                    body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                }

                Received.Add((request.Method.Method, request.RequestUri!.AbsolutePath, request.Headers.GetValues("X-Install").Single(),
                    request.Headers.TryGetValues("X-File", out var file) ? file.Single() : null, body));

                return new HttpResponseMessage(Status);
            }
        }
    }
}
