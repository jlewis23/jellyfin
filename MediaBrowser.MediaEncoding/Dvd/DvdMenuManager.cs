using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.DiscMenu;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Runs the menus of DVD images.
/// </summary>
public class DvdMenuManager : IDvdMenuManager
{
    // A disc could send the player through unreadable titles forever.
    private const int MaxUnreadableTitles = 20;

    // Studio logos and warnings that play before the menu.
    private const int MaxOpeningTitles = 20;

    private static readonly TimeSpan _sessionLifetime = TimeSpan.FromHours(12);

    private readonly ConcurrentDictionary<string, DvdMenuSession> _sessions = new(StringComparer.Ordinal);
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IUserManager _userManager;
    private readonly ILocalizationManager _localizationManager;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly ILogger<DvdMenuManager> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DvdMenuManager"/> class.
    /// </summary>
    /// <param name="mediaEncoder">The media encoder.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="localizationManager">The localization manager.</param>
    /// <param name="configurationManager">The server configuration manager.</param>
    /// <param name="logger">The logger.</param>
    public DvdMenuManager(
        IMediaEncoder mediaEncoder,
        IUserManager userManager,
        ILocalizationManager localizationManager,
        IServerConfigurationManager configurationManager,
        ILogger<DvdMenuManager> logger)
    {
        _mediaEncoder = mediaEncoder;
        _userManager = userManager;
        _localizationManager = localizationManager;
        _configurationManager = configurationManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<DvdMenuState?> Open(Video video, Guid userId, bool skipToMenu, string? language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(video);

        RemoveExpiredSessions();
        var path = video.Path;
        if (video.IsoType != IsoType.Dvd || string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        DvdDisc? disc;
        using (var image = OpenImage(path))
        {
            disc = DvdDiscReader.Read(image).FirstOrDefault();
        }

        if (disc is null)
        {
            _logger.LogWarning("Found no DVD-Video disc in {Path}", path);
            return null;
        }

        var session = new DvdMenuSession
        {
            Id = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            UserId = userId,
            VideoId = video.Id,
            Path = path,
            Disc = disc,
            LastUsed = DateTime.UtcNow,
            MovieStreams = video.GetMediaStreams(),
            Player = new DvdVirtualMachine(
                disc,
                (vobSector, cell) =>
                {
                    using var image = OpenImage(path);
                    return DvdMenuReader.HasButtons(image, vobSector, cell);
                },
                DiscPlayerSettings.Create(
                    language,
                    video,
                    userId,
                    _userManager,
                    _configurationManager.Configuration,
                    _localizationManager))
        };

        // The first commands set the disc up, so they run even when the viewer goes straight to the menu.
        session.Player.Start();
        if (skipToMenu && !SkipToMenu(session.Player))
        {
            session.Player.Start();
        }

        session.State = await Show(session, cancellationToken).ConfigureAwait(false);
        _sessions[session.Id] = session;
        return session.State;
    }

    /// <inheritdoc />
    public Task<DvdMenuState?> Press(string sessionId, Guid userId, int? number, int button, CancellationToken cancellationToken)
        => GoOn(
            sessionId,
            userId,
            number,
            session =>
            {
                var buttons = session.Screen?.Highlight?.Buttons;
                if (button > 0 && button <= buttons?.Count)
                {
                    session.Player.Activate(button, buttons[button - 1].Command);
                }
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<DvdMenuState?> EndTitle(string sessionId, Guid userId, int? number, CancellationToken cancellationToken)
        => GoOn(sessionId, userId, number, session => session.Player.EndTitle(), cancellationToken);

    /// <inheritdoc />
    public Task<DvdMenuState?> CallMenu(string sessionId, Guid userId, int? number, TimeSpan position, CancellationToken cancellationToken)
        => GoOn(
            sessionId,
            userId,
            number,
            session =>
            {
                var current = session.Player.Current;
                var (programChain, cell) = session.Title?.FindCell(position) ?? (current.ProgramChainNumber, current.CellNumber);
                session.Player.CallMenu(programChain, cell, position);
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<byte[]?> GetBackground(string sessionId, Guid userId, string screenId, CancellationToken cancellationToken)
        => Use(
            sessionId,
            userId,
            async session =>
            {
                if (session.Screen is null || !string.Equals(session.ScreenId, screenId, StringComparison.Ordinal))
                {
                    return null;
                }

                return session.Background ??= await ExtractPicture(session.Path, session.Screen.Picture, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<byte[]?> GetOverlay(string sessionId, Guid userId, string screenId, int button, bool isPressed, CancellationToken cancellationToken)
        => Use(
            sessionId,
            userId,
            session => Task.FromResult(
                session.Screen is null || !string.Equals(session.ScreenId, screenId, StringComparison.Ordinal)
                    ? null
                    : DvdMenuRenderer.Render(session.Screen, session.Shown.ProgramChain!.Palette, GetMenuHeight(session), button, isPressed)),
            cancellationToken);

    /// <inheritdoc />
    public void Close(string sessionId, Guid userId)
    {
        if (_sessions.TryGetValue(sessionId, out var session) && session.UserId.Equals(userId))
        {
            _sessions.TryRemove(sessionId, out _);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<MediaSourceInfo> GetOpenTitles(Guid videoId)
        => _sessions.Values
            .Where(s => s.VideoId.Equals(videoId))
            .Select(s => s.TitleSource)
            .OfType<MediaSourceInfo>()
            .DistinctBy(s => s.Id)
            .ToList();

    /// <summary>
    /// Checks whether a title is the movie, or a copy of it. Discs can list their movie more than once, for example for
    /// each language.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="movie">The disc's main title.</param>
    /// <returns><c>true</c> if it plays the same video, and the movie has all of its tracks.</returns>
    internal static bool IsMovie(DvdTitleInfo title, DvdTitleInfo movie)
        => title.Parts.SequenceEqual(movie.Parts) && title.Tracks.All(t => movie.Tracks.Any(m => m.StreamId == t.StreamId));

    /// <summary>
    /// Finds a track that the disc chose among those that ffmpeg plays.
    /// </summary>
    /// <param name="title">The title that the disc wants to play.</param>
    /// <param name="played">The title that is played, which is the movie for its copies.</param>
    /// <param name="streams">The tracks that ffmpeg found in the title that is played.</param>
    /// <param name="ffmpegVersion">The version of ffmpeg, or <c>null</c> if it is unknown.</param>
    /// <param name="isSubtitle">Whether to look for subtitles.</param>
    /// <param name="number">The track's number among those of its kind, or <c>null</c> if the disc chose none.</param>
    /// <returns>The track's index, or <c>null</c> to leave the choice to the app.</returns>
    internal static int? GetStreamIndex(DvdTitleInfo title, DvdTitleInfo played, IEnumerable<MediaStream> streams, Version? ffmpegVersion, bool isSubtitle, int? number)
    {
        // A copy of the movie can have less sound to choose from, such as only one language. Players take the first then.
        var tracks = title.Tracks.Where(t => t.IsSubtitle == isSubtitle).ToList();
        var chosen = number is null && !isSubtitle && tracks.Count < played.Tracks.Count(t => !t.IsSubtitle)
            ? tracks.FirstOrDefault()
            : tracks.FirstOrDefault(t => t.Number == number);
        var playedTracks = DvdConcatScript.GetTracks(played, ffmpegVersion).Where(t => t.IsSubtitle == isSubtitle).ToList();
        var index = playedTracks.FindIndex(t => t.StreamId == chosen?.StreamId);

        // Files next to the image can add tracks of their own, which come before the disc's.
        var type = isSubtitle ? MediaStreamType.Subtitle : MediaStreamType.Audio;
        var found = streams.Where(s => s.Type == type && !s.IsExternal).OrderBy(s => s.Index).ToList();
        return index >= 0 && found.Count == playedTracks.Count ? found[index].Index : null;
    }

    private static FileStream OpenImage(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);

    // The menu key often only skips to the next opening clip, so keep going until there is a menu.
    private static bool SkipToMenu(DvdVirtualMachine player)
    {
        for (var i = 0; i < MaxOpeningTitles && player.Current.Domain == DvdDomain.Title; i++)
        {
            var title = player.Current.TitleNumber;
            var stop = player.CallMenu(player.Current.ProgramChainNumber, player.Current.CellNumber, TimeSpan.Zero);
            if (stop.Domain == DvdDomain.Title && stop.TitleNumber == title)
            {
                player.EndTitle();
            }
        }

        return player.Current.IsMenu;
    }

    private static bool IsMenuWide(DvdMenuSession session)
        => session.Shown.TitleSetNumber == 0
            ? session.Disc.MenuIsWide
            : session.Disc.TitleSets[session.Shown.TitleSetNumber].MenuIsWide;

    private static int GetMenuHeight(DvdMenuSession session)
        => session.Shown.TitleSetNumber == 0
            ? session.Disc.MenuHeight
            : session.Disc.TitleSets[session.Shown.TitleSetNumber].MenuHeight;

    private async Task<T?> Use<T>(string sessionId, Guid userId, Func<DvdMenuSession, Task<T?>> action, CancellationToken cancellationToken)
        where T : class
    {
        if (!_sessions.TryGetValue(sessionId, out var session) || !session.UserId.Equals(userId))
        {
            return null;
        }

        await session.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            session.LastUsed = DateTime.UtcNow;
            return await action(session).ConfigureAwait(false);
        }
        finally
        {
            session.Lock.Release();
        }
    }

    // Has the disc go on, but only once from each state. An app that got no answer asks again, and the disc may have gone
    // on by then, or may have been interrupted while it worked out what to show.
    private Task<DvdMenuState?> GoOn(string sessionId, Guid userId, int? number, Action<DvdMenuSession> goOn, CancellationToken cancellationToken)
        => Use(
            sessionId,
            userId,
            async session =>
            {
                if (number is null || number == session.Number)
                {
                    session.Number++;
                    session.State = null;
                    goOn(session);
                }

                return session.State ??= await Show(session, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);

    private void RemoveExpiredSessions()
    {
        var oldest = DateTime.UtcNow - _sessionLifetime;
        foreach (var session in _sessions.Values.Where(s => s.LastUsed < oldest))
        {
            _sessions.TryRemove(session.Id, out _);
        }
    }

    private async Task<DvdMenuState> Show(DvdMenuSession session, CancellationToken cancellationToken)
    {
        for (var i = 0; i < MaxUnreadableTitles; i++)
        {
            var stop = session.Player.Current;
            _logger.LogDebug(
                "DVD session {Session}: {Domain}, title set {TitleSet}, program chain {ProgramChain}, cell {Cell}",
                session.Id,
                stop.Domain,
                stop.TitleSetNumber,
                stop.ProgramChainNumber,
                stop.CellNumber);

            if (stop.Domain == DvdDomain.Stopped)
            {
                break;
            }

            if (stop.Domain != DvdDomain.Title)
            {
                return ShowMenu(session, stop);
            }

            if (await ShowTitle(session, stop, cancellationToken).ConfigureAwait(false) is { } title)
            {
                return title;
            }

            _logger.LogWarning("Skipping unreadable title {Title} of DVD image {Path}", stop.TitleNumber, session.Path);
            session.Player.EndTitle();
        }

        session.Screen = null;
        session.ScreenId = null;
        return new DvdMenuState { SessionId = session.Id, Number = session.Number, Type = DvdMenuStateType.Stopped };
    }

    private static DvdMenuState ShowMenu(DvdMenuSession session, DvdStop stop)
    {
        var screenId = string.Create(CultureInfo.InvariantCulture, $"{stop.TitleSetNumber}-{stop.ProgramChainNumber}-{stop.CellNumber}");
        session.Shown = stop;
        var isWide = IsMenuWide(session);
        if (session.Screen is null || !string.Equals(session.ScreenId, screenId, StringComparison.Ordinal))
        {
            // Menus draw with their first subpicture track, which has a stream for each display shape.
            var control = stop.ProgramChain!.SubpictureControl[0];
            var stream = (control & 0x80000000) == 0 ? 0 : (int)((control >> (isWide ? 16 : 24)) & 0x1F);
            using var image = OpenImage(session.Path);
            session.Screen = DvdMenuReader.Read(image, stop.VobSector, stop.Cell!, isWide, stream);
            session.ScreenId = screenId;
            session.Background = null;
        }

        var highlight = session.Screen.Highlight;
        var selected = highlight is { ForcedButton: > 0 } ? highlight.ForcedButton : session.Player.Button;
        var buttons = highlight?.Buttons ?? [];
        return new DvdMenuState
        {
            SessionId = session.Id,
            Number = session.Number,
            Type = DvdMenuStateType.Menu,
            ScreenId = screenId,
            Width = DvdMenuRenderer.Width,
            Height = GetMenuHeight(session),
            AspectRatio = isWide ? 16.0 / 9 : 4.0 / 3,
            SelectedButton = selected > 0 && selected <= buttons.Count ? selected : Math.Min(1, buttons.Count),
            Buttons = buttons
                .Select(b => new DvdMenuButton
                {
                    Left = b.Left,
                    Top = b.Top,
                    Width = b.Right - b.Left + 1,
                    Height = b.Bottom - b.Top + 1,
                    PressOnSelect = b.ActivatesOnSelect,
                    ButtonUp = b.ButtonUp,
                    ButtonDown = b.ButtonDown,
                    ButtonLeft = b.ButtonLeft,
                    ButtonRight = b.ButtonRight
                })
                .ToList()
        };
    }

    private async Task<DvdMenuState?> ShowTitle(DvdMenuSession session, DvdStop stop, CancellationToken cancellationToken)
    {
        DvdTitleInfo? title;
        DvdTitleInfo? main;
        using (var image = OpenImage(session.Path))
        {
            title = DvdImageReader.ReadTitle(session.Disc, stop.TitleNumber, null, image);
            if (title?.CellStarts.ContainsKey(stop.ProgramChainNumber) != true)
            {
                // The disc went on to something that isn't among the title's chapters.
                title = DvdImageReader.ReadTitle(session.Disc, stop.TitleNumber, stop.ProgramChainNumber, image);
            }

            main = DvdImageReader.ReadMainTitle(session.Disc, image);
        }

        if (title is null)
        {
            return null;
        }

        // The main title is what the item itself plays, so its progress and chapters keep working.
        var isMovie = main is not null && IsMovie(title, main);
        var source = isMovie ? null : await GetTitleSource(session, title, cancellationToken).ConfigureAwait(false);
        var played = isMovie ? main! : title;
        var streams = source?.MediaStreams ?? session.MovieStreams;
        var version = _mediaEncoder.EncoderVersion;
        session.Shown = stop;
        session.Screen = null;
        session.ScreenId = null;
        session.Title = title;
        session.TitleSource = source;
        return new DvdMenuState
        {
            SessionId = session.Id,
            Number = session.Number,
            Type = DvdMenuStateType.Title,
            TitleNumber = title.TitleNumber,
            RunTimeTicks = title.Duration.Ticks,
            StartPositionTicks = (stop.ResumePosition ?? title.GetCellStart(stop.ProgramChainNumber, stop.CellNumber)).Ticks,
            MediaSourceId = source?.Id ?? session.VideoId.ToString("N", CultureInfo.InvariantCulture),
            AudioStreamIndex = GetStreamIndex(title, played, streams, version, false, session.Player.AudioTrack),
            SubtitleStreamIndex = session.Player.SubtitleTrack is -1 ? -1 : GetStreamIndex(title, played, streams, version, true, session.Player.SubtitleTrack)
        };
    }

    private async Task<MediaSourceInfo> GetTitleSource(DvdMenuSession session, DvdTitleInfo title, CancellationToken cancellationToken)
    {
        var name = title.ProgramChainNumber is { } programChain
            ? string.Create(CultureInfo.InvariantCulture, $"{title.TitleNumber}-{programChain}")
            : title.TitleNumber.ToString(CultureInfo.InvariantCulture);
        var id = $"{session.VideoId:N}-dvd-title-{name}"
            .GetMD5()
            .ToString("N", CultureInfo.InvariantCulture);
        if (session.TitleSource is { } current && string.Equals(current.Id, id, StringComparison.Ordinal))
        {
            return current;
        }

        var source = new MediaSourceInfo
        {
            Id = id,
            Name = $"Title {name}",
            Path = session.Path,
            Protocol = MediaProtocol.File,
            Container = "iso",
            VideoType = VideoType.Iso,
            IsoType = IsoType.Dvd,
            DvdTitleNumber = title.TitleNumber,
            DvdProgramChainNumber = title.ProgramChainNumber
        };

        var info = await _mediaEncoder.GetMediaInfo(
            new MediaInfoRequest { MediaSource = source, MediaType = DlnaProfileType.Video },
            cancellationToken).ConfigureAwait(false);
        source.MediaStreams = info.MediaStreams;
        source.Bitrate = info.Bitrate;
        source.RunTimeTicks = title.Duration.Ticks;

        // An app that opened the image itself would play the main title instead.
        source.SupportsDirectPlay = false;
        source.SupportsDirectStream = false;
        return source;
    }

    private async Task<byte[]?> ExtractPicture(string path, DvdByteRange range, CancellationToken cancellationToken)
    {
        var input = DvdConcatScript.GetUrl(path, range).EscapeProcessArgument();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _mediaEncoder.EncoderPath,
                Arguments = $"-v error -i \"{input}\" -map 0:v:0 -frames:v 1 -c:v mjpeg -q:v 2 -f image2pipe pipe:1",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                ErrorDialog = false
            }
        };

        process.Start();
        try
        {
            using var picture = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(picture, cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (picture.Length > 0)
            {
                return picture.ToArray();
            }
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }

        _logger.LogWarning("Could not read the menu picture of DVD image {Path}", path);
        return null;
    }
}
