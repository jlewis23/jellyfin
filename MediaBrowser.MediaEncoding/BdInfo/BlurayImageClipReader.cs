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
                using var stream = reader.OpenFile($@"BDMV\STREAM\{name}.m2ts", FileMode.Open, FileAccess.Read);
                clipRanges = GetRanges(stream, image);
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

        // Files are stored in long runs of sectors. If both ends of a stretch lie as far apart in the image as
        // in the file, it is one run. Otherwise look at each half.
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
