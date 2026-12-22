using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MediaBrowser.MediaEncoding.Dvd;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// Writes the script that has ffmpeg's concat demuxer play a Blu-ray playlist straight from the disc image.
/// </summary>
/// <remarks>
/// ffmpeg's own Blu-ray support plays the clips of a playlist as one file. The timestamps start over at each clip,
/// which breaks seeking and transcoding.
/// </remarks>
internal static class BlurayConcatScript
{
    /// <summary>
    /// Writes the script for a playlist.
    /// </summary>
    /// <param name="path">The path of the disc image.</param>
    /// <param name="clips">The playlist's clips.</param>
    /// <returns>The script.</returns>
    public static string Create(string path, IReadOnlyList<BlurayImageClip> clips)
    {
        var script = new StringBuilder("ffconcat version 1.0\n");
        foreach (var clip in clips)
        {
            var url = DvdConcatScript.GetUrl(path, clip.Ranges.Select(r => new DvdByteRange(r.Start, r.End)).ToList());
            script.Append("file '").Append(url.Replace("'", @"'\''", StringComparison.Ordinal)).Append("'\n");
            if (clip.InPoint is { } inPoint)
            {
                script.Append(CultureInfo.InvariantCulture, $"inpoint {inPoint.TotalSeconds:0.######}\n");
            }

            if (clip.OutPoint is { } outPoint)
            {
                script.Append(CultureInfo.InvariantCulture, $"outpoint {outPoint.TotalSeconds:0.######}\n");
            }

            script.Append(CultureInfo.InvariantCulture, $"duration {clip.Duration.TotalSeconds:0.######}\n");
        }

        return script.ToString();
    }
}
