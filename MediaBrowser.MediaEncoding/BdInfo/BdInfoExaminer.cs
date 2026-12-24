using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using BDInfo;
using DiscUtils.Udf;
using Jellyfin.Extensions;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// Class BdInfoExaminer.
/// </summary>
public class BdInfoExaminer : IBlurayExaminer
{
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="BdInfoExaminer" /> class.
    /// </summary>
    /// <param name="fileSystem">The filesystem.</param>
    public BdInfoExaminer(IFileSystem fileSystem)
    {
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Gets the disc info.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>BlurayDiscInfo.</returns>
    public BlurayDiscInfo GetDiscInfo(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentNullException(nameof(path));
        }

        // A file rather than a folder is a disc image (.iso). Read its UDF file system
        // directly, the way VLC's libbluray does, instead of mounting or extracting it.
        if (File.Exists(path))
        {
            var isRecognized = false;
            var info = GetImageInfo(path, disc => BlurayPlaylistSelector.Select(ReadPlaylists(disc), out isRecognized));
            info.IsRecognizedAmongDecoys = isRecognized;
            return info;
        }

        var bdrom = new BDROM(BdInfoDirectoryInfo.FromFileSystemPath(_fileSystem, path));

        bdrom.Scan();

        return BuildDiscInfo(BlurayPlaylistSelector.Select(bdrom.PlaylistFiles.Values, out _), false);
    }

    /// <inheritdoc />
    public BlurayDiscInfo GetPlaylistInfo(string path, int playlist)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var name = string.Create(CultureInfo.InvariantCulture, $"{playlist:D5}.MPLS");
        var info = GetImageInfo(path, disc =>
        {
            var file = disc.PlaylistFiles.Values.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (file is not null)
            {
                ReadPlaylist(disc, file, []);
            }

            return file;
        });
        BlurayMenuLoop.Shorten(info);
        return info;
    }

    /// <summary>
    /// Reads a playlist of a disc image, and what it needs to know about its clips.
    /// </summary>
    /// <remarks>
    /// Scanning the whole disc would also look into every clip for details of its tracks. That takes gigabytes of
    /// memory, and ffprobe finds the same details when it opens the image.
    /// </remarks>
    /// <param name="disc">The disc.</param>
    /// <param name="playlist">The playlist.</param>
    /// <param name="clips">The clips that are known already.</param>
    internal static void ReadPlaylist(BDROM disc, TSPlaylistFile playlist, HashSet<TSStreamClipFile> clips)
    {
        playlist.Scan(disc.StreamFiles, disc.StreamClipFiles);
        foreach (var clip in playlist.StreamClips)
        {
            if (clips.Add(clip.StreamClipFile))
            {
                clip.StreamClipFile.Scan();
            }
        }

        playlist.Initialize();
    }

    private static List<TSPlaylistFile> ReadPlaylists(BDROM disc)
    {
        var read = new List<TSPlaylistFile>();
        var clips = new HashSet<TSStreamClipFile>();
        Exception? firstError = null;
        foreach (var playlist in disc.PlaylistFiles.Values)
        {
            try
            {
                ReadPlaylist(disc, playlist, clips);
                read.Add(playlist);
            }
            catch (Exception ex) when (ex is not IOException)
            {
                // The disc can still list extras that somebody has left out of the image, for example.
                firstError ??= ex;
            }
        }

        if (read.Count == 0 && firstError is not null)
        {
            ExceptionDispatchInfo.Throw(firstError);
        }

        return read;
    }

    private BlurayDiscInfo GetImageInfo(string path, Func<BDROM, TSPlaylistFile?> getPlaylist)
    {
        using var image = new PositionTrackingStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
        using var reader = new UdfReader(image);
        var playlist = getPlaylist(new BDROM(new BdInfoUdfDirectoryInfo(reader, path, string.Empty)));
        var info = BuildDiscInfo(playlist, true);
        if (playlist is not null)
        {
            info.ImageClips = BlurayImageClipReader.Read(reader, image, playlist);
            info.HasLoops = playlist.HasLoops;
        }

        return info;
    }

    /// <summary>
    /// Builds the disc info from the playlist to play.
    /// </summary>
    /// <param name="playlist">The playlist, or <c>null</c> if the disc has none.</param>
    /// <param name="isDiscImage">
    /// Whether the disc was read from an image. Images are played through ffmpeg's bluray protocol,
    /// which lists tracks in PID order, so their streams are put in that order. No file paths are
    /// returned for images, because the clip files only exist inside the image.
    /// </param>
    /// <returns>BlurayDiscInfo.</returns>
    private BlurayDiscInfo BuildDiscInfo(TSPlaylistFile? playlist, bool isDiscImage)
    {
        var outputStream = new BlurayDiscInfo
        {
            MediaStreams = Array.Empty<MediaStream>()
        };

        if (playlist is null)
        {
            return outputStream;
        }

        outputStream.Chapters = playlist.Chapters.ToArray();

        outputStream.RunTimeTicks = TimeSpan.FromSeconds(playlist.TotalLength).Ticks;

        // BDInfo lists the video once more for every other angle.
        var sortedStreams = isDiscImage
            ? playlist.SortedStreams.Where(s => s.AngleIndex == 0).OrderBy(s => s.PID).ToList()
            : playlist.SortedStreams;
        var mediaStreams = new List<MediaStream>(sortedStreams.Count);
        var streamPids = new List<int>(sortedStreams.Count);

        for (int i = 0; i < sortedStreams.Count; i++)
        {
            var stream = sortedStreams[i];
            switch (stream)
            {
                case TSVideoStream videoStream:
                    AddVideoStream(mediaStreams, i, videoStream);
                    break;
                case TSAudioStream audioStream:
                    AddAudioStream(mediaStreams, i, audioStream);
                    if (isDiscImage && audioStream.StreamType == TSStreamType.AC3_TRUE_HD_AUDIO)
                    {
                        // ffmpeg lists the AC-3 version that comes with TrueHD as a track of its own.
                        mediaStreams.Add(new MediaStream
                        {
                            Codec = "ac3",
                            Language = audioStream.LanguageCode,
                            Type = MediaStreamType.Audio,
                            Index = i
                        });
                    }

                    break;
                case TSTextStream:
                case TSGraphicsStream:
                    AddSubtitleStream(mediaStreams, i, stream);
                    break;
            }

            while (streamPids.Count < mediaStreams.Count)
            {
                streamPids.Add(stream.PID);
            }
        }

        outputStream.MediaStreams = mediaStreams.ToArray();
        outputStream.StreamPids = streamPids;
        outputStream.PlaylistPids = playlist.PlaylistStreams.Keys.Select(pid => (int)pid).ToList();

        outputStream.PlaylistName = playlist.Name;
        outputStream.ClipNames = playlist.StreamClips.Where(c => c.AngleIndex == 0).Select(c => c.Name).ToList();

        if (isDiscImage)
        {
            outputStream.Files = Array.Empty<string>();
        }
        else if (playlist.StreamClips is not null && playlist.StreamClips.Count > 0)
        {
            // Get the files in the playlist
            outputStream.Files = playlist.StreamClips.Where(i => i.AngleIndex == 0).Select(i => i.StreamFile.FileInfo.FullName).ToArray();
        }

        return outputStream;
    }

    /// <summary>
    /// Adds the video stream.
    /// </summary>
    /// <param name="streams">The streams.</param>
    /// <param name="index">The stream index.</param>
    /// <param name="videoStream">The video stream.</param>
    private void AddVideoStream(List<MediaStream> streams, int index, TSVideoStream videoStream)
    {
        var mediaStream = new MediaStream
        {
            BitRate = Convert.ToInt32(videoStream.BitRate),
            Width = videoStream.Width,
            Height = videoStream.Height,
            Codec = GetNormalizedCodec(videoStream),
            IsInterlaced = videoStream.IsInterlaced,
            Type = MediaStreamType.Video,
            Index = index
        };

        if (videoStream.FrameRateDenominator > 0)
        {
            float frameRateEnumerator = videoStream.FrameRateEnumerator;
            float frameRateDenominator = videoStream.FrameRateDenominator;

            mediaStream.AverageFrameRate = mediaStream.RealFrameRate = frameRateEnumerator / frameRateDenominator;
        }

        streams.Add(mediaStream);
    }

    /// <summary>
    /// Adds the audio stream.
    /// </summary>
    /// <param name="streams">The streams.</param>
    /// <param name="index">The stream index.</param>
    /// <param name="audioStream">The audio stream.</param>
    private void AddAudioStream(List<MediaStream> streams, int index, TSAudioStream audioStream)
    {
        var stream = new MediaStream
        {
            Codec = GetNormalizedCodec(audioStream),
            Language = audioStream.LanguageCode,
            ChannelLayout = string.Format(CultureInfo.InvariantCulture, "{0:D}.{1:D}", audioStream.ChannelCount, audioStream.LFE),
            Channels = audioStream.ChannelCount + audioStream.LFE,
            SampleRate = audioStream.SampleRate,
            Type = MediaStreamType.Audio,
            Index = index
        };

        var bitrate = Convert.ToInt32(audioStream.BitRate);

        if (bitrate > 0)
        {
            stream.BitRate = bitrate;
        }

        streams.Add(stream);
    }

    /// <summary>
    /// Adds the subtitle stream.
    /// </summary>
    /// <param name="streams">The streams.</param>
    /// <param name="index">The stream index.</param>
    /// <param name="stream">The stream.</param>
    private void AddSubtitleStream(List<MediaStream> streams, int index, TSStream stream)
    {
        streams.Add(new MediaStream
        {
            Language = stream.LanguageCode,
            Codec = GetNormalizedCodec(stream),
            Type = MediaStreamType.Subtitle,
            Index = index
        });
    }

    private string GetNormalizedCodec(TSStream stream)
        => stream.StreamType switch
        {
            TSStreamType.MPEG1_VIDEO => "mpeg1video",
            TSStreamType.MPEG2_VIDEO => "mpeg2video",
            TSStreamType.VC1_VIDEO => "vc1",
            TSStreamType.AC3_PLUS_AUDIO or TSStreamType.AC3_PLUS_SECONDARY_AUDIO => "eac3",
            TSStreamType.DTS_AUDIO or TSStreamType.DTS_HD_AUDIO or TSStreamType.DTS_HD_MASTER_AUDIO or TSStreamType.DTS_HD_SECONDARY_AUDIO => "dts",
            TSStreamType.PRESENTATION_GRAPHICS => "pgssub",
            _ => stream.CodecShortName
        };
}
