using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.BdInfo;
using MediaBrowser.MediaEncoding.DiscMenu;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.MediaEncoding.BlurayMenu;

/// <summary>
/// Runs the menus of Blu-ray images, each in a process of its own.
/// </summary>
/// <remarks>
/// This needs Java 12 to 23, and libbluray in the <c>libbluray</c> folder of the program data: the library and the ones
/// it needs in <c>bin</c>, and its Java part in <c>java</c>. The menus are programs from the disc, so they run in a
/// Windows app container, without network access or access to other files. Other systems aren't supported yet.
/// <para>
/// This needs more testing. So far it has only run the Java menus of three discs. Simple menus, which don't use Java,
/// haven't been tried at all, and neither have discs without a menu or running the server as a Windows service.
/// </para>
/// </remarks>
public sealed partial class BlurayMenuManager : IBlurayMenuManager, IDisposable
{
    private const string ContainerName = "Jellyfin.BlurayMenu";
    private const string LibraryName = "libbluray-4.dll";
    private const int MaxSessions = 4;
    private const int MaxMessageSize = 64 * 1024 * 1024;

    private const int MaxErrorLength = 4096;
    private const int SubtitlesOff = 0xFFFF;

    // Menus take up to half of this. The disc's program mustn't use up the server's memory.
    private const long MaxMemory = 1L << 30;

    // Java's option to allow a security manager came with version 12, and version 24 no longer starts with it.
    private const int MinJavaVersion = 12;
    private const int MaxJavaVersion = 23;

    // Decoy playlists of a movie are about as long as the real one.
    private const double MinDecoyLength = 0.9;

    // Videos shorter than this, such as warnings, play as part of the menu.
    private static readonly TimeSpan _minTitleLength = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan _abandonedCheckInterval = TimeSpan.FromSeconds(5);

    // Apps take a moment to connect to a menu that they started.
    private static readonly TimeSpan _connectTime = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, BlurayMenuSession> _sessions = new(StringComparer.Ordinal);
    private readonly Lock _startLock = new();
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IBlurayExaminer _blurayExaminer;
    private readonly IUserManager _userManager;
    private readonly ILocalizationManager _localizationManager;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly ILogger<BlurayMenuManager> _logger;
    private readonly string _libraryFolder;
    private readonly string _workFolder;
    private readonly CancellationTokenRegistration _stopRegistration;
    private bool _isJavaReported;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlurayMenuManager"/> class.
    /// </summary>
    /// <param name="mediaEncoder">The media encoder.</param>
    /// <param name="blurayExaminer">The Blu-ray examiner.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="localizationManager">The localization manager.</param>
    /// <param name="configurationManager">The server configuration manager.</param>
    /// <param name="applicationPaths">The application paths.</param>
    /// <param name="applicationLifetime">The application lifetime.</param>
    /// <param name="logger">The logger.</param>
    public BlurayMenuManager(
        IMediaEncoder mediaEncoder,
        IBlurayExaminer blurayExaminer,
        IUserManager userManager,
        ILocalizationManager localizationManager,
        IServerConfigurationManager configurationManager,
        IApplicationPaths applicationPaths,
        IHostApplicationLifetime applicationLifetime,
        ILogger<BlurayMenuManager> logger)
    {
        _mediaEncoder = mediaEncoder;
        _blurayExaminer = blurayExaminer;
        _userManager = userManager;
        _localizationManager = localizationManager;
        _configurationManager = configurationManager;
        _logger = logger;
        _libraryFolder = Path.Join(applicationPaths.ProgramDataPath, "libbluray");
        _workFolder = Path.Join(applicationPaths.CachePath, "bluray-menu");

        // The server waits for open connections before it stops.
        _stopRegistration = applicationLifetime.ApplicationStopping.Register(CloseAll);

        // The last run may have ended before its menus were cleaned up.
        if (Directory.Exists(_workFolder))
        {
            foreach (var folder in Directory.GetDirectories(_workFolder))
            {
                DeleteFolder(folder);
            }
        }
    }

    private static string ProgramPath => Path.Join(AppContext.BaseDirectory, "Jellyfin.BlurayMenu.exe");

    private static string? JavaHome => Environment.GetEnvironmentVariable("JAVA_HOME")?.TrimEnd('\\');

    /// <inheritdoc />
    public bool IsSupported
    {
        get
        {
            // Without libbluray, nobody expects this server to have menus.
            if (!OperatingSystem.IsWindows() || !File.Exists(ProgramPath) || !File.Exists(Path.Join(_libraryFolder, "bin", LibraryName)))
            {
                return false;
            }

            var version = GetJavaVersion();
            if (version is >= MinJavaVersion and <= MaxJavaVersion)
            {
                return true;
            }

            if (!_isJavaReported)
            {
                _isJavaReported = true;
                _logger.LogWarning(
                    "Blu-ray menus need Java {MinVersion} to {MaxVersion}. JAVA_HOME is {JavaHome}, which has version {Version}",
                    MinJavaVersion,
                    MaxJavaVersion,
                    JavaHome,
                    version);
            }

            return false;
        }
    }

    /// <inheritdoc />
    public string? Open(Video video, Guid userId, string? language, out bool isBusy)
    {
        ArgumentNullException.ThrowIfNull(video);

        isBusy = false;
        if (!OperatingSystem.IsWindows() || !IsSupported || video.IsoType != IsoType.BluRay || !File.Exists(video.Path))
        {
            return null;
        }

        var path = video.Path;
        var streams = video.GetMediaStreams();
        var settings = DiscPlayerSettings.Create(
            language,
            video,
            userId,
            _userManager,
            _configurationManager.Configuration,
            _localizationManager);
        var id = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var folder = Path.Join(_workFolder, id);
        BlurayMenuSession session;

        // Only one at a time, so that all of them count. Windows can't set up the app container for several menus at the
        // same time either.
        lock (_startLock)
        {
            if (!MakeRoom(userId))
            {
                _logger.LogWarning("Can't start the menu of Blu-ray image {Path}, since other viewers are using {Count} menus", path, MaxSessions);
                isBusy = true;
                return null;
            }

            try
            {
                var process = StartProcess(path, folder, settings);
                session = new BlurayMenuSession(id, userId, video.Id, path, folder, process, Task.Run(() => _blurayExaminer.GetDiscInfo(path)), streams);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not start the menu of Blu-ray image {Path}", path);
                DeleteFolder(folder);
                return null;
            }

            _sessions[id] = session;
        }

        _ = Task.Run(() => ReadMessages(session));
        _ = Task.Run(() => ReadErrors(session));
        _ = CloseWhenAbandoned(session);
        return id;
    }

    /// <inheritdoc />
    public async Task<bool> StreamUpdates(string sessionId, Guid userId, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (GetSession(sessionId, userId) is not { } session)
        {
            return false;
        }

        await session.StreamUpdates(output, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public bool PressKey(string sessionId, Guid userId, BlurayMenuKey key)
        => Send(sessionId, userId, string.Create(CultureInfo.InvariantCulture, $"key {(int)key}"));

    /// <inheritdoc />
    public bool EndTitle(string sessionId, Guid userId, int? number)
        => Leave(sessionId, userId, number, "end");

    /// <inheritdoc />
    public bool CallMenu(string sessionId, Guid userId, int? number, TimeSpan? position)
        => Leave(
            sessionId,
            userId,
            number,
            position >= TimeSpan.Zero && GetSession(sessionId, userId) is { IsDecoy: false }
                ? string.Create(CultureInfo.InvariantCulture, $"menu {(long)position.Value.TotalMilliseconds}")
                : "menu");

    /// <inheritdoc />
    public void Close(string sessionId, Guid userId)
    {
        if (GetSession(sessionId, userId) is { } session)
        {
            Close(session);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<MediaSourceInfo> GetOpenPlaylists(Guid videoId)
        => _sessions.Values
            .Where(s => s.VideoId.Equals(videoId))
            .Select(s => s.Source)
            .OfType<MediaSourceInfo>()
            .DistinctBy(s => s.Id)
            .ToList();

    /// <inheritdoc />
    public void Dispose()
    {
        _stopRegistration.Dispose();
        CloseAll();
    }

    /// <summary>
    /// Checks whether a playlist is the movie, or a decoy that plays the movie's clips in another order.
    /// </summary>
    /// <param name="playlist">The playlist.</param>
    /// <param name="movie">The movie's playlist.</param>
    /// <returns><c>true</c> if it is.</returns>
    internal static bool IsMovie(BlurayDiscInfo playlist, BlurayDiscInfo movie)
    {
        if (string.Equals(playlist.PlaylistName, movie.PlaylistName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (movie.ClipNames.Count < 2 || playlist.HasLoops || playlist.RunTimeTicks < movie.RunTimeTicks * MinDecoyLength)
        {
            return false;
        }

        if (!movie.ClipNames.All(playlist.ClipNames.Contains))
        {
            // Other clips are another cut of it.
            return false;
        }

        // In another order, they are a decoy. But if nothing told the movie from its decoys, the disc knows better.
        return movie.IsRecognizedAmongDecoys || playlist.ClipNames.Where(movie.ClipNames.Contains).SequenceEqual(movie.ClipNames);
    }

    /// <summary>
    /// Checks whether a playlist is a decoy of the movie, rather than the movie itself or a copy of it. Discs can list
    /// their movie more than once, for example for each language.
    /// </summary>
    /// <param name="playlist">The playlist, which <see cref="IsMovie"/> is true for.</param>
    /// <param name="movie">The movie's playlist.</param>
    /// <returns><c>true</c> if it plays the clips in another order.</returns>
    internal static bool IsDecoy(BlurayDiscInfo playlist, BlurayDiscInfo movie)
        => !string.Equals(playlist.PlaylistName, movie.PlaylistName, StringComparison.OrdinalIgnoreCase)
            && !playlist.ClipNames.SequenceEqual(movie.ClipNames);

    /// <summary>
    /// Finds a track that the disc chose among those that ffmpeg found.
    /// </summary>
    /// <param name="numbered">The playlist that the disc numbers its tracks by.</param>
    /// <param name="played">The playlist that ffmpeg plays.</param>
    /// <param name="streams">The tracks that ffmpeg found.</param>
    /// <param name="type">The kind of track.</param>
    /// <param name="number">The track's number among those of its kind, from 1.</param>
    /// <returns>The track's index, or <c>null</c> if it isn't there.</returns>
    internal static int? GetStreamIndex(BlurayDiscInfo numbered, BlurayDiscInfo played, IEnumerable<MediaStream> streams, MediaStreamType type, int number)
    {
        var tracks = streams.Where(s => s.Type == type && !s.IsExternal).OrderBy(s => s.Index).ToList();
        var pids = GetPids(played, type);
        var numberedPids = GetPids(numbered, type);
        var index = pids.IndexOf(numbered.PlaylistPids.Where(numberedPids.Contains).ElementAtOrDefault(number - 1));
        return index >= 0 && pids.Count == tracks.Count ? tracks[index].Index : null;
    }

    /// <summary>
    /// Finds a menu to end when there are too many.
    /// </summary>
    /// <param name="sessions">The menus.</param>
    /// <param name="userId">The user who wants to start another one.</param>
    /// <param name="now">The time.</param>
    /// <returns>The menu that nobody has watched for the longest time, or else the user's oldest, or <c>null</c> if all belong to others.</returns>
    internal static BlurayMenuSession? FindExpendable(IReadOnlyCollection<BlurayMenuSession> sessions, Guid userId, DateTime now)
        => sessions.Where(s => now - s.IdleSince >= _connectTime).MinBy(s => s.IdleSince)
            ?? sessions.Where(s => s.UserId.Equals(userId)).MinBy(s => s.StartTime);

    /// <summary>
    /// Finds Java's version in the release file that comes with it.
    /// </summary>
    /// <param name="release">The file's contents.</param>
    /// <returns>The major version, or <c>null</c> if it isn't there.</returns>
    internal static int? ParseJavaVersion(string release)
        => int.TryParse(JavaVersionRegex().Match(release).Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null;

    // Up to version 8, they were called 1.8 and so on.
    [GeneratedRegex("^JAVA_VERSION=\"(?:1\\.)?([0-9]+)", RegexOptions.Multiline)]
    private static partial Regex JavaVersionRegex();

    private static int? GetJavaVersion()
    {
        if (JavaHome is not { Length: > 0 } java || !File.Exists(Path.Join(java, "bin", "server", "jvm.dll")))
        {
            return null;
        }

        try
        {
            return ParseJavaVersion(File.ReadAllText(Path.Join(java, "release")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<int> GetPids(BlurayDiscInfo playlist, MediaStreamType type)
        => playlist.MediaStreams.Zip(playlist.StreamPids).Where(s => s.First.Type == type).Select(s => s.Second).ToList();

    private bool MakeRoom(Guid userId)
    {
        while (_sessions.Count >= MaxSessions)
        {
            if (FindExpendable(_sessions.Values.ToList(), userId, DateTime.UtcNow) is not { } session)
            {
                return false;
            }

            Close(session);
        }

        return true;
    }

    private BlurayMenuSession? GetSession(string sessionId, Guid userId)
        => _sessions.TryGetValue(sessionId, out var session) && session.UserId.Equals(userId) ? session : null;

    private bool Leave(string sessionId, Guid userId, int? number, string command)
    {
        if (GetSession(sessionId, userId) is not { } session)
        {
            return false;
        }

        session.Leave(number, command);
        return true;
    }

    private bool Send(string sessionId, Guid userId, string command)
    {
        if (GetSession(sessionId, userId) is not { } session)
        {
            return false;
        }

        session.Send(command);
        return true;
    }

    [SupportedOSPlatform("windows")]
    private AppContainerProcess StartProcess(string path, string folder, DiscPlayerSettings settings)
    {
        // Unless the server brings its own .NET, the program needs the one that the server uses.
        var runtime = Path.GetFullPath(Path.Join(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        var hasRuntime = File.Exists(Path.Join(runtime, "dotnet.exe"));

        var container = AppContainerProcess.GetContainer(ContainerName);
        AppContainerProcess.GrantAccess(Directory.CreateDirectory(folder), container, FileSystemRights.Modify);
        foreach (var readable in new[] { _libraryFolder, AppContext.BaseDirectory, JavaHome!, hasRuntime ? runtime : null })
        {
            if (readable is not null)
            {
                AppContainerProcess.GrantAccess(new DirectoryInfo(readable), container, FileSystemRights.ReadAndExecute);
            }
        }

        var environment = new Dictionary<string, string>
        {
            ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["PATH"] = Environment.SystemDirectory,
            ["TEMP"] = folder,
            ["TMP"] = folder,
            ["USERPROFILE"] = folder,
            ["APPDATA"] = folder,
            ["LOCALAPPDATA"] = folder,
            ["DOTNET_EnableDiagnostics"] = "0",
            ["JAVA_HOME"] = JavaHome!,
            ["LIBBLURAY_CP"] = Path.Join(_libraryFolder, "java") + Path.DirectorySeparatorChar,

            // libbluray gets at the disc's files through Java's security manager, which newer versions leave out. It
            // only lets the menu write to this temporary folder, not to the one app containers get by default.
            ["JAVA_TOOL_OPTIONS"] = "-Xmx512m -XX:-UsePerfData -Djava.security.manager=allow \"-Djava.io.tmpdir=" + folder + "\""
        };

        if (hasRuntime)
        {
            environment["DOTNET_ROOT"] = runtime;
        }

        // For finding out why a disc's menu doesn't work; see libbluray's log_control.h.
        if (Environment.GetEnvironmentVariable("BD_DEBUG_MASK") is { Length: > 0 } debugMask)
        {
            environment["BD_DEBUG_MASK"] = debugMask;
        }

        // The menu can stay open for hours. Nobody should have to wait for that to rename the image, or to delete it.
        using var image = File.OpenHandle(path, share: FileShare.Read | FileShare.Delete);
        return AppContainerProcess.Start(
            container,
            ProgramPath,
            (file, input, output) =>
            [
                file.ToString(CultureInfo.InvariantCulture),
                input.ToString(CultureInfo.InvariantCulture),
                output.ToString(CultureInfo.InvariantCulture),
                folder,
                Path.Join(_libraryFolder, "bin", LibraryName),
                settings.MenuLanguage.ThreeLetterCode,
                settings.AudioLanguage.ThreeLetterCode,
                settings.SubtitleLanguage.ThreeLetterCode,
                settings.Country,
                settings.BlurayRegion.ToString()
            ],
            environment,
            folder,
            image,
            MaxMemory);
    }

    // See MenuHost for the messages.
    private async Task ReadMessages(BlurayMenuSession session)
    {
        var header = new byte[BlurayMenuSession.HeaderSize];
        try
        {
            while (true)
            {
                await session.Process.Output.ReadExactlyAsync(header).ConfigureAwait(false);
                var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
                if (length is < 0 or > MaxMessageSize)
                {
                    throw new InvalidDataException("The menu sent something else than a message.");
                }

                var message = new byte[header.Length + length];
                header.CopyTo(message, 0);
                await session.Process.Output.ReadExactlyAsync(message.AsMemory(header.Length)).ConfigureAwait(false);
                switch ((char)header[0])
                {
                    case 'S' or 'O':
                        session.Publish(message);
                        break;
                    case 'P' when length == 17:
                        var version = session.StartPlaylist();
                        _ = Task.Run(() => ShowPlaylist(session, version, message.AsMemory(header.Length)));
                        break;
                    case 'E':
                        _logger.LogWarning("The menu of Blu-ray image {Path} failed: {Reason}", session.Path, Encoding.UTF8.GetString(message.AsSpan(header.Length)));
                        session.Publish(message);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidDataException)
        {
            // The process ended, or was ended.
            await Task.Delay(TimeSpan.FromSeconds(0.5)).ConfigureAwait(false);
            _logger.LogDebug(ex, "Menu {Session} ended with exit code {ExitCode:X}", session.Id, session.Process.GetExitCode());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not show the menu of Blu-ray image {Path}", session.Path);
        }

        Close(session);
    }

    private async Task ReadErrors(BlurayMenuSession session)
    {
        try
        {
            // The disc's program can write here as well. Its lines may never end.
            var buffer = new char[MaxErrorLength];
            using var reader = new StreamReader(session.Process.Errors);
            int length;
            while ((length = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                foreach (var line in new string(buffer, 0, length).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    _logger.LogDebug("Menu {Session}: {Message}", session.Id, line);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The process was ended.
        }
    }

    private async Task ShowPlaylist(BlurayMenuSession session, int version, ReadOnlyMemory<byte> message)
    {
        var number = BinaryPrimitives.ReadInt32LittleEndian(message.Span);
        var title = BinaryPrimitives.ReadInt32LittleEndian(message.Span[4..]);
        var position = TimeSpan.FromMilliseconds(BinaryPrimitives.ReadUInt32LittleEndian(message.Span[8..]));
        var hasGraphics = message.Span[12] != 0;
        int audio = BinaryPrimitives.ReadUInt16LittleEndian(message.Span[13..]);
        int subtitles = BinaryPrimitives.ReadUInt16LittleEndian(message.Span[15..]);
        try
        {
            var playlist = session.Playlists.GetOrAdd(number, n => _blurayExaminer.GetPlaylistInfo(session.Path, n));
            var movie = await GetMovie(session).ConfigureAwait(false);
            var isMovie = movie is not null && IsMovie(playlist, movie);
            var isDecoy = isMovie && IsDecoy(playlist, movie!);
            if (isDecoy)
            {
                // Its position means nothing in the movie.
                position = TimeSpan.Zero;
            }
            else if (!isMovie)
            {
                position = BlurayMenuLoop.GetPosition(playlist, position);
            }

            var source = isMovie ? null : await GetSource(session, number, playlist).ConfigureAwait(false);
            var streams = source?.MediaStreams ?? session.MovieStreams;

            // Decoys can list their tracks in another order, but the disc means the movie's.
            var numbered = isDecoy ? movie! : playlist;
            var played = isMovie ? movie! : playlist;
            var runTimeTicks = played.RunTimeTicks ?? 0;

            // Title 0 is the menu. Anything else plays by itself, unless the disc shows graphics over it.
            var isTitle = isMovie || (title != 0 && !hasGraphics && !playlist.HasLoops && runTimeTicks >= _minTitleLength.Ticks);
            _logger.LogDebug(
                "Menu {Session}: playlist {Playlist} in title {Title} at {Position}, movie {IsMovie}, separate {IsTitle}",
                session.Id,
                number,
                title,
                position,
                isMovie,
                isTitle);
            var update = JsonSerializer.SerializeToUtf8Bytes(new BlurayMenuVideo
            {
                Number = version,
                MediaSourceId = source?.Id ?? session.VideoId.ToString("N", CultureInfo.InvariantCulture),
                RunTimeTicks = runTimeTicks,
                StartPositionTicks = position.Ticks,
                LoopPositionTicks = isMovie ? null : runTimeTicks - BlurayMenuLoop.GetLength(playlist)?.Ticks,
                AudioStreamIndex = GetStreamIndex(numbered, played, streams, MediaStreamType.Audio, audio),
                SubtitleStreamIndex = subtitles == SubtitlesOff ? -1 : GetStreamIndex(numbered, played, streams, MediaStreamType.Subtitle, subtitles),
                IsTitle = isTitle
            });
            session.ShowPlaylist(version, source, update, isTitle, isDecoy);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not show playlist {Playlist} of Blu-ray image {Path}", number, session.Path);
            session.ShowError(version, "The disc's video can't be read.");
        }
    }

    // If it can't be found, the disc can still play it like any other title.
    private async Task<BlurayDiscInfo?> GetMovie(BlurayMenuSession session)
    {
        try
        {
            return await session.Movie.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not find the movie of Blu-ray image {Path}", session.Path);
            return null;
        }
    }

    private async Task<MediaSourceInfo> GetSource(BlurayMenuSession session, int number, BlurayDiscInfo playlist)
    {
        if (session.Sources.TryGetValue(number, out var known))
        {
            return known;
        }

        var source = new MediaSourceInfo
        {
            Id = string.Create(CultureInfo.InvariantCulture, $"{session.VideoId:N}-bluray-playlist-{number}").GetMD5().ToString("N", CultureInfo.InvariantCulture),
            Name = string.Create(CultureInfo.InvariantCulture, $"Playlist {number}"),
            Path = session.Path,
            Protocol = MediaProtocol.File,
            Container = "iso",
            VideoType = VideoType.Iso,
            IsoType = IsoType.BluRay,
            BlurayPlaylistNumber = number
        };
        var info = await _mediaEncoder.GetMediaInfo(
            new MediaInfoRequest { MediaSource = source, MediaType = DlnaProfileType.Video },
            CancellationToken.None).ConfigureAwait(false);
        foreach (var type in new[] { MediaStreamType.Audio, MediaStreamType.Subtitle })
        {
            BlurayStreamLanguages.Copy(info.MediaStreams, playlist.MediaStreams, type);
        }

        source.MediaStreams = info.MediaStreams;
        source.Bitrate = info.Bitrate;
        source.RunTimeTicks = playlist.RunTimeTicks;

        // An app that opened the image itself would play the movie instead.
        source.SupportsDirectPlay = false;
        source.SupportsDirectStream = false;
        session.Sources[number] = source;
        return source;
    }

    private void CloseAll()
    {
        foreach (var session in _sessions.Values)
        {
            Close(session);
        }
    }

    private async Task CloseWhenAbandoned(BlurayMenuSession session)
    {
        while (_sessions.ContainsKey(session.Id) && !session.IsAbandoned(DateTime.UtcNow))
        {
            await Task.Delay(_abandonedCheckInterval).ConfigureAwait(false);
        }

        Close(session);
    }

    private void Close(BlurayMenuSession session)
    {
        if (_sessions.TryRemove(session.Id, out _))
        {
            session.Dispose();
            DeleteFolder(session.Folder);
        }
    }

    private void DeleteFolder(string folder)
    {
        // Windows may need a moment to let go of an ended process's files.
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 5 && Directory.Exists(folder); attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogDebug(ex, "Could not delete {Folder}", folder);
                }
            }
        });
    }
}
