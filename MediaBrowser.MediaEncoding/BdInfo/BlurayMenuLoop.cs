using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// Shortens the videos behind Blu-ray menus. They loop by repeating their last clip, often for hours, and all of that
/// would be transcoded while a menu is open.
/// </summary>
internal static class BlurayMenuLoop
{
    private static readonly TimeSpan _maxTime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Leaves out repeats of a playlist's last clip after the first few minutes.
    /// </summary>
    /// <param name="playlist">The playlist.</param>
    public static void Shorten(BlurayDiscInfo playlist)
    {
        if (GetLength(playlist) is not { } length)
        {
            return;
        }

        var clips = playlist.ImageClips;
        var firstRepeat = clips.Count - 1;
        while (firstRepeat > 0 && IsSame(clips[firstRepeat - 1], clips[^1]))
        {
            firstRepeat--;
        }

        var time = TimeSpan.Zero;
        var count = 0;
        while (count < clips.Count && (count <= firstRepeat || time < _maxTime))
        {
            time += clips[count].Duration;
            count++;
        }

        if (count < clips.Count)
        {
            playlist.ImageClips = clips.Take(count).ToList();
            playlist.RunTimeTicks = time.Ticks;
        }
    }

    /// <summary>
    /// Gets the length of what a playlist repeats.
    /// </summary>
    /// <param name="playlist">The playlist.</param>
    /// <returns>The length of the last clip, or <c>null</c> if the playlist doesn't end in a loop.</returns>
    public static TimeSpan? GetLength(BlurayDiscInfo playlist)
        => playlist.ImageClips is { Count: > 1 } clips && IsSame(clips[^2], clips[^1]) && clips[^1].Duration > TimeSpan.Zero
            ? clips[^1].Duration
            : null;

    /// <summary>
    /// Finds the position in a shortened playlist that shows the same as one in the whole playlist.
    /// </summary>
    /// <param name="playlist">The shortened playlist.</param>
    /// <param name="position">The position in the whole playlist.</param>
    /// <returns>The position.</returns>
    public static TimeSpan GetPosition(BlurayDiscInfo playlist, TimeSpan position)
    {
        var end = TimeSpan.FromTicks(playlist.RunTimeTicks ?? 0);
        return position >= end && GetLength(playlist) is { } length
            ? end - length + TimeSpan.FromTicks((position - end).Ticks % length.Ticks)
            : position;
    }

    private static bool IsSame(BlurayImageClip clip, BlurayImageClip other)
        => clip.Ranges.Count > 0
            && clip.Ranges.SequenceEqual(other.Ranges)
            && clip.InPoint == other.InPoint
            && clip.OutPoint == other.OutPoint;
}
