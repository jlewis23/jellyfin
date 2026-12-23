using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BDInfo;
using DiscUtils.Udf;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// Finds where a Blu-ray image stores the clips of a playlist, so they can be played straight from it.
/// </summary>
internal static class BlurayImageClipReader
{
    private const int SectorSize = 2048;

    // Clips come in units of 32 packets. Each packet starts with its arrival time in four bytes, and a sync byte.
    private const int UnitSize = 6144;
    private const int PacketSize = 192;

    // Playlists and clips measure time at 45 kHz, and rarely agree to the last tick.
    private static readonly TimeSpan _tolerance = TimeSpan.FromSeconds(0.1);

    /// <summary>
    /// Finds the clips of a playlist.
    /// </summary>
    /// <param name="reader">The image's file system.</param>
    /// <param name="image">The image that the file system reads from.</param>
    /// <param name="playlist">The playlist.</param>
    /// <returns>The clips in playing order, or none if they can't be played by themselves.</returns>
    public static IReadOnlyList<BlurayImageClip> Read(UdfReader reader, PositionTrackingStream image, TSPlaylistFile playlist)
    {
        // Encrypted clips need libbluray.
        if (reader.DirectoryExists("AACS"))
        {
            return [];
        }

        var clips = new List<BlurayImageClip>();
        var ranges = new Dictionary<string, IReadOnlyList<(long Start, long End)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in playlist.StreamClips.Where(c => c.AngleIndex == 0))
        {
            var name = Path.GetFileNameWithoutExtension(clip.Name);
            if (!ranges.TryGetValue(name, out var clipRanges))
            {
                clipRanges = ReadClip(
                    () => reader.OpenFile($@"BDMV\STREAM\{name}.m2ts", FileMode.Open, FileAccess.Read),
                    file => GetRanges(file, image));
                if (clipRanges is null)
                {
                    // libbluray can still play it.
                    return [];
                }

                ranges[name] = clipRanges;
            }

            // A playlist can play just a part of a clip.
            var timeIn = TimeSpan.FromSeconds(clip.TimeIn);
            var timeOut = TimeSpan.FromSeconds(clip.TimeOut);
            var (start, end) = GetPresentationTimes(reader, name) ?? (timeIn, timeOut);
            clips.Add(new BlurayImageClip(
                clipRanges,
                timeOut - timeIn,
                timeIn - start > _tolerance ? timeIn : null,
                end - timeOut > _tolerance ? timeOut : null)
            {
                StreamPids = GetStreamPids(clip.StreamClipFile)
            });
        }

        return clips;
    }

    // As in the playlist's list of streams, ffmpeg makes two of a TrueHD track and the AC-3 track that comes with it.
    private static List<int> GetStreamPids(TSStreamClipFile clip)
        => clip.Streams.Values
            .SelectMany(s => Enumerable.Repeat((int)s.PID, s.StreamType == TSStreamType.AC3_TRUE_HD_AUDIO ? 2 : 1))
            .ToList();

    /// <summary>
    /// Reads something from a clip, unless it is in more parts than DiscUtils can handle.
    /// </summary>
    /// <remarks>
    /// DiscUtils only knows as many parts of a file as fit into the file's entry, which is about a hundred. The movies
    /// of 3D discs have thousands, since each part is followed by the same scene for the other eye.
    /// </remarks>
    /// <typeparam name="T">The type of what to read.</typeparam>
    /// <param name="openClip">Opens the clip.</param>
    /// <param name="read">Reads from the clip.</param>
    /// <returns>What was read, or <c>null</c> if the clip can't be read to its end.</returns>
    internal static T? ReadClip<T>(Func<Stream> openClip, Func<Stream, T?> read)
    {
        try
        {
            using var clip = openClip();
            return EndsWithVideo(clip) ? read(clip) : default;
        }
        catch (Exception ex) when (ex is EndOfStreamException or not IOException)
        {
            // How DiscUtils fails depends on the length of the clip and the kind of image.
            return default;
        }
    }

    // After the last part that it knows, DiscUtils can also read something else.
    private static bool EndsWithVideo(Stream clip)
    {
        if (clip.Length < UnitSize)
        {
            return false;
        }

        var unit = new byte[UnitSize];
        clip.Position = (clip.Length / UnitSize * UnitSize) - UnitSize;
        clip.ReadExactly(unit);
        return unit.Chunk(PacketSize).All(p => p[4] == 0x47);
    }

    /// <summary>
    /// Finds where an image stores a file.
    /// </summary>
    /// <param name="file">The file, opened from the image.</param>
    /// <param name="image">The image.</param>
    /// <returns>The parts of the image that hold the file, in order.</returns>
    internal static IReadOnlyList<(long Start, long End)> GetRanges(Stream file, PositionTrackingStream image)
    {
        var ranges = new List<(long Start, long End)>();
        if (file.Length == 0)
        {
            return ranges;
        }

        var sector = new byte[1];
        long Locate(long offset)
        {
            file.Position = offset;
            file.ReadExactly(sector);
            return image.LastReadPosition;
        }

        // Files are stored in long runs of sectors, one after the other. If both ends of a stretch lie as far apart in
        // the image as in the file, it is one run. Otherwise look at each half.
        void Add(long first, long firstPosition, long last, long lastPosition)
        {
            if (lastPosition - firstPosition == last - first)
            {
                var end = Math.Min(last + SectorSize, file.Length) - last + lastPosition;
                if (ranges.Count > 0 && ranges[^1].End == firstPosition)
                {
                    ranges[^1] = (ranges[^1].Start, end);
                }
                else
                {
                    ranges.Add((firstPosition, end));
                }

                return;
            }

            var middle = first + ((last - first) / SectorSize / 2 * SectorSize);
            Add(first, firstPosition, middle, Locate(middle));
            Add(middle + SectorSize, Locate(middle + SectorSize), last, lastPosition);
        }

        var lastSector = (file.Length - 1) / SectorSize * SectorSize;
        Add(0, Locate(0), lastSector, Locate(lastSector));
        return ranges;
    }

    // The clip information file gives the timestamps that a clip starts and ends with.
    private static (TimeSpan Start, TimeSpan End)? GetPresentationTimes(UdfReader reader, string clip)
    {
        using var stream = reader.OpenFile($@"BDMV\CLIPINF\{clip}.clpi", FileMode.Open, FileAccess.Read);
        var data = new byte[Math.Min(stream.Length, 64 * 1024)];
        stream.ReadExactly(data);

        // Sequence info: one arrival time sequence, which holds the presentation time sequences.
        if (data.Length < 12)
        {
            return null;
        }

        var sequence = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
        if (sequence < 0 || sequence + 26 > data.Length)
        {
            return null;
        }

        int count = data[sequence + 10];
        var last = sequence + 12 + ((count - 1) * 14);
        if (data[sequence + 5] != 1 || count == 0 || last + 14 > data.Length)
        {
            return null;
        }

        return (Time(data, sequence + 12 + 6), Time(data, last + 10));
    }

    private static TimeSpan Time(byte[] data, int offset)
        => TimeSpan.FromSeconds(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset)) / 45000.0);
}
