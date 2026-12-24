using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Writes the script that has ffmpeg's concat demuxer play a DVD title straight from the disc image.
/// </summary>
/// <remarks>
/// A title's video can lie in several places on the disc, each with timestamps of its own, which the concat
/// demuxer joins into one timeline. The script also lists the title's tracks as the disc's IFO files do. ffmpeg
/// would otherwise number tracks in the order it comes across them, and miss subtitles that start late.
/// </remarks>
internal static class DvdConcatScript
{
    /// <summary>
    /// The ffmpeg options needed to read a script.
    /// </summary>
    public const string InputOptions = "-f concat -safe 0 -protocol_whitelist file,subfile,concat,concatf,data";

    private const int VideoStreamId = 0x1E0;

    // ffmpeg's subfile protocol reads the wrong data from parts of 2 GB and more.
    private const long MaxChunkSize = 1L << 30;

    // Older versions don't know the lines that describe a track, and reject the whole script.
    private static readonly Version _minDescriptionVersion = new(5, 0);

    // The first version with the concatf protocol.
    private static readonly Version _minListVersion = new(5, 0);

    /// <summary>
    /// Gets the tracks that a script lists for a title, which come after its video.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="ffmpegVersion">The version of ffmpeg, or <c>null</c> if it is unknown.</param>
    /// <returns>All of the title's tracks, or only its sound if ffmpeg is too old to be told about subtitles.</returns>
    public static IReadOnlyList<DvdTrackInfo> GetTracks(DvdTitleInfo title, Version? ffmpegVersion)
        => CanDescribeTracks(ffmpegVersion) ? title.Tracks : title.Tracks.Where(t => !t.IsSubtitle).ToList();

    /// <summary>
    /// Writes the script for a title.
    /// </summary>
    /// <param name="path">The path of the disc image.</param>
    /// <param name="title">The title.</param>
    /// <param name="getLanguage">Turns a two-letter language code into the one to show.</param>
    /// <param name="ffmpegVersion">The version of ffmpeg, or <c>null</c> if it is unknown.</param>
    /// <returns>The script.</returns>
    public static string Create(string path, DvdTitleInfo title, Func<string, string> getLanguage, Version? ffmpegVersion)
    {
        var script = new StringBuilder("ffconcat version 1.0\n");
        AppendStream(script, VideoStreamId);
        foreach (var track in GetTracks(title, ffmpegVersion))
        {
            AppendStream(script, track.StreamId);
            if (!CanDescribeTracks(ffmpegVersion))
            {
                continue;
            }

            // ffmpeg can't tell by itself if a track only starts later in the title.
            script.Append("stream_codec ").Append(GetCodec(track)).Append('\n');
            if (track.IsSubtitle)
            {
                script.Append("stream_extradata ").Append(GetSubtitleHeader(title)).Append('\n');
            }

            if (!string.IsNullOrEmpty(track.Language))
            {
                script.Append("stream_meta language ").Append(getLanguage(track.Language)).Append('\n');
            }

            if (track.IsCommentary)
            {
                script.Append("stream_meta title Commentary\n");
            }
        }

        foreach (var part in title.Parts)
        {
            script.Append("file ")
                .Append(Quote(GetUrl(path, part.Range)))
                .Append('\n')
                .Append(CultureInfo.InvariantCulture, $"duration {part.Duration.TotalSeconds:0.######}\n");
        }

        return script.ToString();
    }

    /// <summary>
    /// Gets the ffmpeg URL of parts of a disc image.
    /// </summary>
    /// <param name="path">The path of the image.</param>
    /// <param name="ranges">The parts of the image.</param>
    /// <returns>The URL, which reads the parts as if they were one file.</returns>
    public static string GetUrl(string path, params IReadOnlyList<DvdByteRange> ranges)
    {
        var urls = new List<string>();
        foreach (var range in ranges)
        {
            for (var start = range.Start; start < range.End; start += MaxChunkSize)
            {
                var end = Math.Min(start + MaxChunkSize, range.End);
                urls.Add(string.Create(CultureInfo.InvariantCulture, $"subfile,,start,{start},end,{end},,:{path}"));
            }
        }

        if (urls.Count == 1)
        {
            return urls[0];
        }

        if (!path.Contains('|', StringComparison.Ordinal))
        {
            return "concat:" + string.Join('|', urls);
        }

        // The concat protocol would split the path as well. Its other form reads the parts from a file, one on each line.
        var list = string.Concat(urls.Select(u => Quote(u) + "\n"));
        return "concatf:data:text/plain;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(list));
    }

    /// <summary>
    /// Checks whether a script can name a disc image.
    /// </summary>
    /// <param name="path">The path of the image.</param>
    /// <returns><c>false</c> if the path has line breaks. ffmpeg would take what follows them for lines of the script.</returns>
    public static bool CanName(string path)
        => !path.AsSpan().ContainsAny('\r', '\n');

    /// <summary>
    /// Checks whether ffmpeg can read more than one part of a disc image as if they were one file.
    /// </summary>
    /// <param name="path">The path of the image.</param>
    /// <param name="ffmpegVersion">The version of ffmpeg, or <c>null</c> if it is unknown.</param>
    /// <returns><c>false</c> if a script can't name the image, or if ffmpeg is too old for what is in the path.</returns>
    public static bool CanJoinParts(string path, Version? ffmpegVersion)
        => CanName(path)
            && (!path.Contains('|', StringComparison.Ordinal) || ffmpegVersion is null || ffmpegVersion >= _minListVersion);

    /// <summary>
    /// Quotes text for a script, or for a list of files.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The text in quotes.</returns>
    public static string Quote(string text)
        => "'" + text.Replace("'", @"'\''", StringComparison.Ordinal) + "'";

    /// <summary>
    /// Adds a stream to a script, which gets the data of the streams with the same id.
    /// </summary>
    /// <param name="script">The script.</param>
    /// <param name="id">The id.</param>
    public static void AppendStream(StringBuilder script, int id)
        => script.Append(CultureInfo.InvariantCulture, $"stream\nexact_stream_id 0x{id:x}\n");

    private static bool CanDescribeTracks(Version? ffmpegVersion) => ffmpegVersion is null || ffmpegVersion >= _minDescriptionVersion;

    private static string GetCodec(DvdTrackInfo track)
        => track switch
        {
            { IsSubtitle: true } => "dvd_subtitle",
            { StreamId: >= 0x1C0 } => "mp2",
            { StreamId: >= 0xA0 } => "pcm_dvd",
            { StreamId: >= 0x88 } => "dts",
            _ => "ac3"
        };

    // The colours live in the IFO, not in the video. ffmpeg takes them in the form of a VobSub .idx header.
    private static string GetSubtitleHeader(DvdTitleInfo title)
    {
        var colors = title.Palette.Select(c => string.Create(CultureInfo.InvariantCulture, $"{DvdColor.ToRgb(c):x6}"));
        var header = string.Create(CultureInfo.InvariantCulture, $"size: 720x{title.Height}\npalette: {string.Join(", ", colors)}\n");
        return Convert.ToHexString(Encoding.ASCII.GetBytes(header));
    }
}
