// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ManagedBass;
using ManagedBass.Mix;
using osu.Framework.Audio.Callbacks;
using osu.Framework.Logging;

namespace osu.Game.Beatmaps
{
    /// <summary>
    /// Puts pieces of many songs into one audio file.
    /// </summary>
    public static class PracticeAudio
    {
        private const int sample_rate = 44100;
        private const int channels = 2;

        /// <summary>
        /// How much louder or quieter a song may get, so they're all about as loud.
        /// </summary>
        private const double most_louder = 2;

        private record Sound(short[] Samples, double Loudness, int Peak, PracticeMapBuilder.Clip Clip);

        /// <param name="clips">The pieces, in order.</param>
        /// <param name="open">Opens the song of a map by the map's hash.</param>
        /// <param name="length">How long the file should be, in milliseconds.</param>
        /// <param name="output">Where to write it to.</param>
        /// <param name="beforeEach">Called before each piece, to wait or to stop it.</param>
        public static void Write(IReadOnlyList<PracticeMapBuilder.Clip> clips, Func<string, Stream?> open, double length, Stream output, Action? beforeEach = null)
        {
            var sounds = new List<Sound>();

            foreach (var clip in clips)
            {
                beforeEach?.Invoke();

                try
                {
                    using var song = open(clip.Map);

                    if (song != null && read(song, clip) is Sound sound)
                        sounds.Add(sound);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Logger.Log($"Couldn't read a song for the Practice map: {e.Message}");
                }
            }

            double usual = sounds.Count == 0 ? 0 : sounds.Select(s => s.Loudness).Order().ElementAt(sounds.Count / 2);

            long total = samplesIn(length);
            long written = 0;

            writeHeader(output, total);

            foreach (var sound in sounds.OrderBy(s => s.Clip.At))
            {
                beforeEach?.Invoke();

                long start = samplesIn(sound.Clip.At);

                silence(start - written);

                double volume = sound.Loudness <= 0 ? 1 : Math.Clamp(usual / sound.Loudness, 1 / most_louder, most_louder);
                volume = Math.Min(volume, sound.Peak == 0 ? 1 : Math.Max(1, (double)short.MaxValue / sound.Peak));

                long fadeIn = samplesIn(sound.Clip.FadeIn);
                long fadeOut = samplesIn(sound.Clip.FadeOut);
                long samples = Math.Min(sound.Samples.Length / channels, total - Math.Max(start, written));
                byte[] bytes = new byte[samples * channels * 2];

                for (long i = 0; i < samples; i++)
                {
                    double fade = Math.Min(1, Math.Min(fadeIn == 0 ? 1 : (double)i / fadeIn, fadeOut == 0 ? 1 : (double)(samples - i) / fadeOut));

                    for (int c = 0; c < channels; c++)
                    {
                        short value = (short)Math.Clamp(sound.Samples[i * channels + c] * volume * fade, short.MinValue, short.MaxValue);
                        bytes[(i * channels + c) * 2] = (byte)value;
                        bytes[(i * channels + c) * 2 + 1] = (byte)(value >> 8);
                    }
                }

                output.Write(bytes);
                written += samples;
            }

            silence(total - written);
            output.Flush();

            void silence(long samples)
            {
                if (samples <= 0)
                    return;

                byte[] second = new byte[sample_rate * channels * 2];

                for (long left = samples * channels * 2; left > 0; left -= second.Length)
                    output.Write(second, 0, (int)Math.Min(left, second.Length));

                written += samples;
            }
        }

        private static long samplesIn(double milliseconds) => (long)Math.Round(milliseconds / 1000 * sample_rate);

        private static Sound? read(Stream song, PracticeMapBuilder.Clip clip)
        {
            using var callbacks = new FileCallbacks(new DataStreamFileProcedures(song));

            // Scanned first, as jumping to a time in an MP3 would only be about right otherwise.
            int decoder = Bass.CreateStream(StreamSystem.NoBuffer, BassFlags.Decode | BassFlags.Prescan | BassFlags.Float, callbacks.Callbacks, callbacks.Handle);

            if (decoder == 0)
            {
                Logger.Log($"Couldn't read a song for the Practice map: {Bass.LastError}");
                return null;
            }

            int mixer = 0;

            try
            {
                short[] samples = new short[samplesIn(clip.To - clip.From) * channels];

                // Before the song starts there's only silence.
                int offset = (int)samplesIn(Math.Max(0, -clip.From)) * channels;

                Bass.ChannelSetPosition(decoder, Bass.ChannelSeconds2Bytes(decoder, Math.Max(0, clip.From) / 1000));

                // Whatever the song has, it comes out with the same rate and as many channels.
                mixer = BassMix.CreateMixerStream(sample_rate, channels, BassFlags.Decode | BassFlags.Float | BassFlags.MixerNonStop);
                BassMix.MixerAddChannel(mixer, decoder, BassFlags.MixerChanNoRampin | BassFlags.MixerChanDownMix);

                float[] buffer = new float[sample_rate * channels / 4];
                double sum = 0;
                int peak = 0;

                for (int at = offset; at < samples.Length;)
                {
                    int got = Bass.ChannelGetData(mixer, buffer, Math.Min(buffer.Length, samples.Length - at) * sizeof(float)) / sizeof(float);

                    if (got <= 0)
                        break;

                    for (int i = 0; i < got; i++)
                    {
                        short value = (short)Math.Clamp(buffer[i] * short.MaxValue, short.MinValue, short.MaxValue);

                        samples[at + i] = value;
                        sum += (double)value * value;
                        peak = Math.Max(peak, Math.Abs((int)value));
                    }

                    at += got;
                }

                return new Sound(samples, Math.Sqrt(sum / Math.Max(1, samples.Length)), peak, clip);
            }
            finally
            {
                if (mixer != 0)
                    Bass.StreamFree(mixer);

                Bass.StreamFree(decoder);
            }
        }

        private static void writeHeader(Stream output, long samples)
        {
            using var writer = new BinaryWriter(output, Encoding.ASCII, true);

            int bytes = checked((int)(samples * channels * 2));

            writer.Write("RIFF"u8);
            writer.Write(36 + bytes);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(sample_rate);
            writer.Write(sample_rate * channels * 2);
            writer.Write((short)(channels * 2));
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(bytes);
        }
    }
}
