using System;
using System.Collections.Generic;
using System.Linq;
using BDInfo;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// Finds the playlist that plays a Blu-ray disc's movie.
/// </summary>
/// <remarks>
/// That is normally the longest one. Some discs hide it among hundreds of decoys, which play the movie's clips
/// in a shuffled order. On those, the right order is the one in which the audio runs on from clip to clip.
/// </remarks>
internal static class BlurayPlaylistSelector
{
    // Different cuts of a movie can share clips, but don't come in this many orders of the very same ones.
    private const int MinDecoyOrders = 3;

    // Decoys can also have a clip or two more or less than the movie.
    private const double MinRelativeLength = 0.9;

    // Leaves room for clips whose audio wasn't cut from the movie's, such as a studio logo.
    private const double MinContinuity = 0.75;

    /// <summary>
    /// Finds the movie's playlist.
    /// </summary>
    /// <param name="playlists">The disc's playlists, scanned.</param>
    /// <param name="isRecognized">Whether the movie was told apart from decoys, rather than just being the longest.</param>
    /// <returns>The playlist, or <c>null</c> if none is valid.</returns>
    public static TSPlaylistFile? Select(IEnumerable<TSPlaylistFile> playlists, out bool isRecognized)
    {
        isRecognized = false;
        var valid = playlists.Where(p => p.IsValid).OrderByDescending(p => p.TotalLength).ToList();
        if (valid.Count == 0)
        {
            return null;
        }

        var longest = valid[0];
        var pid = longest.SortedStreams.FirstOrDefault(s => s.StreamType == TSStreamType.AC3_TRUE_HD_AUDIO)?.PID;
        if (!pid.HasValue)
        {
            return longest;
        }

        var candidates = valid.Where(p => p.TotalLength >= longest.TotalLength * MinRelativeLength).ToList();
        var clips = candidates
            .SelectMany(GetClips)
            .DistinctBy(c => c.Name)
            .ToDictionary(c => c.Name, c => c.StreamFile, StringComparer.Ordinal);
        var best = SelectOrder(
            candidates.ConvertAll(p => (IReadOnlyList<string>)GetClips(p).Select(c => c.Name).ToList()),
            name => BlurayImageClipReader.ReadClip(clips[name].FileInfo.OpenRead, clip => TrueHdClock.Read(clip, pid.Value)));
        isRecognized = best.HasValue;
        return candidates[best ?? 0];
    }

    /// <summary>
    /// Finds the clip order of the movie among decoys.
    /// </summary>
    /// <param name="orders">The clips of each playlist, in playing order.</param>
    /// <param name="readClock">Reads a clip's audio clock.</param>
    /// <returns>The index of the order, or <c>null</c> if there are no decoys or they can't be told apart.</returns>
    internal static int? SelectOrder(IReadOnlyList<IReadOnlyList<string>> orders, Func<string, TrueHdClock?> readClock)
    {
        var hasDecoys = orders
            .GroupBy(o => string.Join(',', o.Order(StringComparer.Ordinal)), StringComparer.Ordinal)
            .Any(g => g.Select(o => string.Join(',', o)).Distinct(StringComparer.Ordinal).Count() >= MinDecoyOrders);
        if (!hasDecoys)
        {
            return null;
        }

        var clocks = orders.SelectMany(o => o).Distinct(StringComparer.Ordinal).ToDictionary(c => c, readClock, StringComparer.Ordinal);
        int? best = null;
        var bestContinuity = 0.0;
        for (var i = 0; i < orders.Count; i++)
        {
            var order = orders[i];
            if (order.Count < 2)
            {
                continue;
            }

            var joins = order.Zip(order.Skip(1), (a, b) => clocks[a] is { } from && clocks[b] is { } to && from.ContinuesInto(to));
            var continuity = joins.Count(j => j) / (double)(order.Count - 1);
            if (continuity > bestContinuity)
            {
                best = i;
                bestContinuity = continuity;
            }
        }

        return bestContinuity >= MinContinuity ? best : null;
    }

    private static IEnumerable<TSStreamClip> GetClips(TSPlaylistFile playlist)
        => playlist.StreamClips.Where(c => c.AngleIndex == 0 && c.StreamFile is not null);
}
