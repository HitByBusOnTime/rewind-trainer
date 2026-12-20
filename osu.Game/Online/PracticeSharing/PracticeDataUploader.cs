// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Rulesets.Mods;

namespace osu.Game.Online.PracticeSharing
{
    /// <summary>
    /// Sends what was added to the practice record since the last time to the server that collects it, for players who said yes (see <see cref="PracticeDataSharing"/>).
    /// </summary>
    /// <remarks>
    /// The record has no names, paths or accounts: maps, mods, speeds and which notes were hit or missed (checked 2026-12-20). It goes with a random install id,
    /// which is also what deletes it again.
    /// </remarks>
    public class PracticeDataUploader
    {
        /// <summary>
        /// How far each file was sent, and the install id it went with.
        /// </summary>
        public const string STATE_FILENAME = "practice-shared.json";

        /// <summary>
        /// The files that are shared, and what the server calls them.
        /// </summary>
        private static readonly (string file, string name)[] shared_files =
        {
            (PracticeLog.FILENAME, "log"),
            (PracticeLog.NOTES_FILENAME, "notes"),
        };

        private readonly Storage storage;
        private readonly Uri endpoint;
        private readonly string version;
        private readonly int chunkBytes;
        private readonly HttpClient client;

        /// <param name="storage">Where the practice record is.</param>
        /// <param name="endpoint">The server, ending with a slash.</param>
        /// <param name="version">The game's version, sent along.</param>
        /// <param name="handler">For tests: what sends the requests.</param>
        /// <param name="chunkBytes">At most how much of the record goes in one request, before it's compressed. The server takes up to 2 MB compressed.</param>
        public PracticeDataUploader(Storage storage, Uri endpoint, string version, HttpMessageHandler? handler = null, int chunkBytes = 4 * 1024 * 1024)
        {
            this.storage = storage;
            this.endpoint = endpoint;
            this.version = version;
            this.chunkBytes = chunkBytes;
            client = handler == null ? new HttpClient() : new HttpClient(handler);
            client.Timeout = TimeSpan.FromSeconds(60);
        }

        /// <summary>
        /// The install id what was shared went with, if anything was.
        /// </summary>
        public string? InstallId => readState().Install;

        /// <summary>
        /// Whether what was shared still has to be deleted, as the server couldn't be reached when sharing was turned off.
        /// </summary>
        public bool DeletePending => readState().Delete != null;

        /// <summary>
        /// Sends everything that wasn't sent yet: whole lines only, so one still being written waits.
        /// </summary>
        /// <returns>Whether all of it was sent.</returns>
        public async Task<bool> UploadAsync(CancellationToken cancellation = default)
        {
            var state = readState();
            state.Install ??= Guid.NewGuid().ToString("N");

            foreach (var (file, name) in shared_files)
            {
                long from = state.Sent.GetValueOrDefault(name);
                byte[] added = readFrom(file, ref from);

                foreach (var chunk in chunksOf(added))
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "upload"));
                    request.Headers.Add("X-Install", state.Install);
                    request.Headers.Add("X-Version", version);
                    request.Headers.Add("X-File", name);
                    request.Content = new ByteArrayContent(gzip(chunk));
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

                    if (!await send(request, cancellation).ConfigureAwait(false))
                        return false;

                    from += chunk.Length;
                    state.Sent[name] = from;
                    writeState(state);
                }

                // Nothing new, or a file that was started again.
                if (state.Sent.GetValueOrDefault(name) != from)
                {
                    state.Sent[name] = from;
                    writeState(state);
                }
            }

            return true;
        }

        /// <summary>
        /// Deletes everything that was shared from the server, and forgets the install id: sharing again starts over with a new one.
        /// If the server can't be reached it's tried again by <see cref="DeletePendingAsync"/>.
        /// </summary>
        /// <returns>Whether it was deleted.</returns>
        public async Task<bool> DeleteAsync(CancellationToken cancellation = default)
        {
            var state = readState();
            string? install = state.Delete ?? state.Install;

            writeState(new State { Delete = install });

            if (install == null)
            {
                writeState(new State());
                return true;
            }

            return await DeletePendingAsync(cancellation).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes what an earlier <see cref="DeleteAsync"/> couldn't.
        /// </summary>
        public async Task<bool> DeletePendingAsync(CancellationToken cancellation = default)
        {
            var state = readState();

            if (state.Delete == null)
                return true;

            using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(endpoint, "upload"));
            request.Headers.Add("X-Install", state.Delete);

            if (!await send(request, cancellation).ConfigureAwait(false))
                return false;

            state.Delete = null;
            writeState(state);
            return true;
        }

        private async Task<bool> send(HttpRequestMessage request, CancellationToken cancellation)
        {
            try
            {
                using var response = await client.SendAsync(request, cancellation).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                    return true;

                Logger.Log($"[share] the server said {(int)response.StatusCode} to {request.Method}");
                return false;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
            {
                Logger.Log($"[share] couldn't reach the server: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// What was added to a file after <paramref name="from"/>, up to its last whole line. A file shorter than that was started again, so it's read from the start.
        /// </summary>
        private byte[] readFrom(string file, ref long from)
        {
            if (!storage.Exists(file))
            {
                from = 0;
                return Array.Empty<byte>();
            }

            using var stream = storage.GetStream(file, FileAccess.Read, FileMode.Open);

            if (stream.Length < from)
                from = 0;

            stream.Seek(from, SeekOrigin.Begin);
            byte[] bytes = new byte[stream.Length - from];
            stream.ReadExactly(bytes);

            int end = Array.LastIndexOf(bytes, (byte)'\n') + 1;
            return end == bytes.Length ? bytes : bytes[..end];
        }

        /// <summary>
        /// Pieces of at most <see cref="chunkBytes"/>, cut after a line. A line longer than that goes alone.
        /// </summary>
        private IEnumerable<byte[]> chunksOf(byte[] bytes)
        {
            int start = 0;

            while (start < bytes.Length)
            {
                int end = Math.Min(bytes.Length, start + chunkBytes);

                if (end < bytes.Length)
                {
                    int lastLine = Array.LastIndexOf(bytes, (byte)'\n', end - 1, end - start);
                    end = lastLine >= start ? lastLine + 1 : Array.IndexOf(bytes, (byte)'\n', end) + 1;

                    if (end <= start)
                        end = bytes.Length;
                }

                yield return bytes[start..end];

                start = end;
            }
        }

        private static byte[] gzip(byte[] bytes)
        {
            using var output = new MemoryStream();

            using (var zip = new GZipStream(output, CompressionLevel.Optimal))
                zip.Write(bytes);

            return output.ToArray();
        }

        private State readState()
        {
            try
            {
                if (!storage.Exists(STATE_FILENAME))
                    return new State();

                using var stream = storage.GetStream(STATE_FILENAME, FileAccess.Read, FileMode.Open);
                using var reader = new StreamReader(stream);
                return JsonConvert.DeserializeObject<State>(reader.ReadToEnd()) ?? new State();
            }
            catch (Exception e)
            {
                Logger.Log($"[share] couldn't read {STATE_FILENAME}: {e.Message}");
                return new State();
            }
        }

        private void writeState(State state)
        {
            using var stream = storage.CreateFileSafely(STATE_FILENAME);
            using var writer = new StreamWriter(stream);
            writer.Write(JsonConvert.SerializeObject(state));
        }

        private class State
        {
            public string? Install { get; set; }

            /// <summary>
            /// How many bytes of each file were sent.
            /// </summary>
            public Dictionary<string, long> Sent { get; set; } = new Dictionary<string, long>();

            /// <summary>
            /// An install id whose data still has to be deleted.
            /// </summary>
            public string? Delete { get; set; }
        }
    }
}
