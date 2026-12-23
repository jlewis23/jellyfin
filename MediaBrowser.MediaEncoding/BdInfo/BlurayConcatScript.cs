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
///
/// The concat demuxer takes its streams from the first clip, and goes by their order in the others. That is wrong when
/// a movie starts with a logo, for example, which has fewer tracks.
/// </remarks>
internal static class BlurayConcatScript
{
    /// <summary>
    /// Writes the script for a playlist.
    /// </summary>
    /// <param name="path">The path of the disc image.</param>
    /// <param name="clips">The playlist's clips.</param>
    /// <param name="streamPids">The packet ids of the playlist's streams, in ascending order.</param>
    /// <returns>The script.</returns>
    public static string Create(string path, IReadOnlyList<BlurayImageClip> clips, IReadOnlyList<int> streamPids)
    {
        var script = new StringBuilder("ffconcat version 1.0\n");
        if (clips.Any(c => !c.StreamPids.SequenceEqual(clips[0].StreamPids))
            && clips.FirstOrDefault(c => c.StreamPids.Order().SequenceEqual(streamPids)) is { } model)
        {
            // Two streams can share an id, and ffmpeg would mix them up.
            if (streamPids.Distinct().Count() == streamPids.Count)
            {
                foreach (var pid in streamPids)
                {
                    DvdConcatScript.AppendStream(script, pid);
                }
            }

            // Start with a clip that has all streams, without playing any of it.
            AppendFile(script, path, model);
            script.Append("outpoint 0\nduration 0\n");
        }

        foreach (var clip in clips)
        {
            AppendFile(script, path, clip);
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

    private static void AppendFile(StringBuilder script, string path, BlurayImageClip clip)
    {
        var url = DvdConcatScript.GetUrl(path, clip.Ranges.Select(r => new DvdByteRange(r.Start, r.End)).ToList());
        script.Append("file '").Append(url.Replace("'", @"'\''", StringComparison.Ordinal)).Append("'\n");
    }
}
