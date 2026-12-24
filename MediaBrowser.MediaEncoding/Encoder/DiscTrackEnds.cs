using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.MediaEncoding.Dvd;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.MediaEncoding.Encoder;

/// <summary>
/// Finds the tracks of a disc image's title that last until its end.
/// </summary>
internal static class DiscTrackEnds
{
    // Holds two seconds of video, even at a Blu-ray's highest bit rate.
    private const int ReadSize = 12 * 1024 * 1024;

    // Start codes of packets with neither MPEG video nor MPEG audio.
    private const int PrivateStream = 0x1BD;
    private const int ExtendedStream = 0x1FD;

    // Timestamps have 33 bits, and count at 90 kHz.
    private const int TimestampBits = 33;
    private const int TimestampRate = 90_000;

    // Neighboring packets of different tracks are close together, unless the timestamps start over.
    private const long MaxDifference = 10 * TimestampRate;

    // Titles often end with a moment of black without sound, which players get past.
    private static readonly TimeSpan _maxGap = TimeSpan.FromSeconds(2);

    // DVD video comes in packs of a sector each.
    private static readonly Format _dvd = new(2048, ReadDvdPack);

    // Blu-ray clips hold 188-byte transport stream packets, each after a 4-byte arrival time.
    private static readonly Format _bluray = new(192, ReadBlurayPacket);

    // Reads a unit's track, and when to present what starts in it. Not every unit says so.
    private delegate (int Track, long Time)? UnitReader(ReadOnlySpan<byte> unit);

    /// <summary>
    /// Finds the tracks that last until the end of a DVD title.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <param name="title">The title.</param>
    /// <returns>The stream ids of the tracks.</returns>
    public static IReadOnlySet<int> Find(Stream image, DvdTitleInfo title)
        => Find(image, title.Parts.Select(p => (p.Duration, (IReadOnlyList<(long, long)>)[(p.Range.Start, p.Range.End)])).ToList(), _dvd);

    /// <summary>
    /// Finds the tracks that last until the end of a Blu-ray playlist.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <param name="clips">The playlist's clips.</param>
    /// <returns>The packet ids of the tracks.</returns>
    public static IReadOnlySet<int> Find(Stream image, IReadOnlyList<BlurayImageClip> clips)
        => Find(image, clips.Select(c => (c.Duration, c.Ranges)).ToList(), _bluray);

    // Timestamps can run over.
    private static long GetDifference(long time, long previous) => (time - previous) << (64 - TimestampBits) >> (64 - TimestampBits);

    private static HashSet<int> Find(Stream image, List<(TimeSpan Duration, IReadOnlyList<(long Start, long End)> Ranges)> parts, Format format)
    {
        var tracks = new HashSet<int>();
        var gap = TimeSpan.Zero;
        for (var i = parts.Count - 1; i >= 0 && gap <= _maxGap; i--)
        {
            foreach (var (track, partGap) in ReadGaps(image, parts[i].Ranges, format))
            {
                if (gap + partGap <= _maxGap)
                {
                    tracks.Add(track);
                }
            }

            gap += parts[i].Duration;
        }

        return tracks;
    }

    // Reads how long before the end of a part each of its tracks ends, as far as its last few megabytes tell.
    private static Dictionary<int, TimeSpan> ReadGaps(Stream image, IReadOnlyList<(long Start, long End)> ranges, Format format)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ReadSize);
        try
        {
            // Fill the buffer from its end.
            var start = ReadSize;
            for (var i = ranges.Count - 1; i >= 0 && start > 0; i--)
            {
                var size = (int)Math.Min(start, ranges[i].End - ranges[i].Start);
                start -= size;
                image.Position = ranges[i].End - size;
                image.ReadExactly(buffer, start, size);
            }

            var lastTimes = new Dictionary<int, long>();
            var lastTimestamps = new Dictionary<int, long>();
            long? previous = null;
            long elapsed = 0;
            for (var i = start + ((ReadSize - start) % format.UnitSize); i < ReadSize; i += format.UnitSize)
            {
                if (format.Read(buffer.AsSpan(i, format.UnitSize)) is not var (track, time))
                {
                    continue;
                }

                // Tracks take turns, so the time also goes back a little.
                var difference = GetDifference(time, previous ?? time);
                if (Math.Abs(difference) > MaxDifference
                    && lastTimestamps.TryGetValue(track, out var last)
                    && GetDifference(time, last) is >= 0 and <= MaxDifference and var progress)
                {
                    // This is the rest of a track that has ended, and not where the timestamps start over.
                    lastTimes[track] += progress;
                    lastTimestamps[track] = time;
                    continue;
                }

                elapsed += Math.Abs(difference) <= MaxDifference ? difference : 0;
                previous = time;
                lastTimes[track] = elapsed;
                lastTimestamps[track] = time;
            }

            var end = lastTimes.Values.DefaultIfEmpty().Max();
            return lastTimes.ToDictionary(t => t.Key, t => TimeSpan.FromSeconds((double)(end - t.Value) / TimestampRate));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static (int Track, long Time)? ReadDvdPack(ReadOnlySpan<byte> pack)
    {
        var packet = pack[(14 + (pack[13] & 7))..];
        if (ReadTimestamp(packet) is not { } time)
        {
            return null;
        }

        // Private stream 1 holds the tracks that MPEG doesn't know. Their ids come first in its data.
        var id = (int)BinaryPrimitives.ReadUInt32BigEndian(packet);
        return (id == PrivateStream ? packet[9 + packet[8]] : id, time);
    }

    private static (int Track, long Time)? ReadBlurayPacket(ReadOnlySpan<byte> packet)
    {
        // Only packets in which a frame starts have a timestamp. It can come after an adaptation field.
        var start = 8 + ((packet[7] & 0x20) != 0 ? 1 + packet[8] : 0);
        return packet[4] == 0x47 && (packet[5] & 0x40) != 0 && start < packet.Length && ReadTimestamp(packet[start..]) is { } time
            ? (BinaryPrimitives.ReadUInt16BigEndian(packet[5..]) & 0x1FFF, time)
            : null;
    }

    private static long? ReadTimestamp(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 14
            || BinaryPrimitives.ReadUInt32BigEndian(packet) is not (PrivateStream or (>= 0x1C0 and <= 0x1EF) or ExtendedStream)
            || (packet[7] & 0x80) == 0)
        {
            return null;
        }

        // There are marker bits in between.
        return ((packet[9] & 0x0EL) << 29)
            | ((long)packet[10] << 22)
            | ((packet[11] & 0xFEL) << 14)
            | ((long)packet[12] << 7)
            | ((long)packet[13] >> 1);
    }

    private sealed record Format(int UnitSize, UnitReader Read);
}
