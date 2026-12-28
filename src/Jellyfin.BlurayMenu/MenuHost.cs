using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MediaBrowser.MediaEncoding.Dvd;
using Microsoft.Win32.SafeHandles;
using static Jellyfin.BlurayMenu.LibBluray;

namespace Jellyfin.BlurayMenu;

/// <summary>
/// Plays a disc through libbluray, which runs its menus. The video itself is only read to keep time: the server
/// is told which playlist to show, and gets the menu's graphics as pictures.
/// </summary>
/// <remarks>
/// Commands come in as lines of text. Messages go out as a type byte, a length and that many bytes:
/// <list type="bullet">
/// <item><c>S</c>: the graphics' width and height, two bytes each. They start out transparent.</item>
/// <item><c>O</c>: the left and top edge of a changed area, two bytes each, and its picture as PNG.</item>
/// <item><c>P</c>: a playlist started. Its number and title, four bytes each, its position in milliseconds in four
/// bytes, a byte that says whether the menu shows graphics over it, and the numbers of the sound and subtitles that the
/// disc chose, two bytes each. They count from 1, in the order of the playlist, and are 0xFFFF for subtitles that are
/// off.</item>
/// <item><c>E</c>: the disc can't go on, with the reason as text.</item>
/// </list>
/// All numbers are little-endian.
/// </remarks>
#pragma warning disable CA2216 // The disc is never closed: its program could block that, so the process gets killed
internal sealed unsafe class MenuHost : IDisposable
#pragma warning restore CA2216
{
    private const int BlockSize = 2048;
    private const int ReadSize = 6144 * 16;
    private const double TicksPerSecond = 90000;
    private const uint FirstPlayTitle = 0xFFFF;

    private const ushort SubtitlesOff = 0xFFFF;

    private const uint KeyPressed = 0x80000000;
    private const uint KeyTyped = 0x40000000;
    private const uint KeyReleased = 0x20000000;

    // The graphics are sent at most this often, however fast the menu animates.
    private static readonly TimeSpan _overlayInterval = TimeSpan.FromMilliseconds(50);

    // Right after a playlist starts, a menu has yet to jump to its position and draw over it.
    private static readonly TimeSpan _playlistDelay = TimeSpan.FromMilliseconds(300);

    // Discs that play nothing new for this long carry on with what they show.
    private static readonly TimeSpan _maxOpeningTime = TimeSpan.FromSeconds(10);

    // By now a menu shows its graphics, and what a disc shows while it loads is gone.
    private static readonly TimeSpan _openingClipDelay = TimeSpan.FromSeconds(1);

    // Anything longer than logos, warnings and trailers is what the disc is about.
    private static readonly TimeSpan _maxOpeningClipLength = TimeSpan.FromMinutes(5);

    private static MenuHost _instance = null!;

    private readonly FileStream _image;
    private readonly string _workFolder;
    private readonly PlayerSettings _settings;
    private readonly FileStream _input;
    private readonly FileStream _output;
    private readonly ConcurrentQueue<string> _commands = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Lock _overlayLock = new();
    private readonly OverlayPlane?[] _planes = new OverlayPlane?[2];
    private readonly Dictionary<uint, ulong?> _durations = [];
    private readonly HashSet<uint> _skippedPlaylists = [];

    private nint _bd;
    private (int Width, int Height) _sentSize;

    // Whether the app has yet to hear about the size, which also clears its picture.
    private bool _isSizeDue;
    private Area _drawnArea;
    private Area _changedArea;
    private TimeSpan _lastOverlayTime;

    // Whether the app has yet to get the last picture. Changes add up until then, so that it can't fall behind.
    private bool _isPictureUnderway;

    private bool _hasMenu;
    private bool _isOpening = true;
    private bool _isMenuCalled;
    private TimeSpan _openingTime;
    private bool _isPaused;
    private bool _isLeavingPlaylist;
    private bool _isQuitting;
    private uint _title = FirstPlayTitle;
    private uint? _playlist;
    private TimeSpan? _newPlaylistTime;

    private uint _audioStream;
    private uint _subtitleStream;
    private bool _hasSubtitles;

    // When the picture that a clip has ended with makes way for what comes next.
    private TimeSpan? _stillEnd;

    // When the video that was read last should play: libbluray's time, and the clock's.
    private double _videoStart;
    private TimeSpan? _clockStart;

    /// <summary>
    /// Initializes a new instance of the <see cref="MenuHost"/> class.
    /// </summary>
    /// <param name="image">The handle of the disc image.</param>
    /// <param name="input">The handle to read commands from.</param>
    /// <param name="output">The handle to write messages to.</param>
    /// <param name="workFolder">The folder to work in.</param>
    /// <param name="settings">What discs can ask their player about.</param>
    public MenuHost(nint image, nint input, nint output, string workFolder, PlayerSettings settings)
    {
        _image = new FileStream(new SafeFileHandle(image, false), FileAccess.Read, 0);
        _input = new FileStream(new SafeFileHandle(input, true), FileAccess.Read, 1);
        _output = new FileStream(new SafeFileHandle(output, true), FileAccess.Write, 1);
        _workFolder = workFolder;
        _settings = settings;
        _instance = this;
    }

    /// <summary>
    /// Runs the menu until the server ends it.
    /// </summary>
    /// <returns>The exit code.</returns>
    public int Run()
    {
        LibBluray.SetDebugHandler(&OnLog);
        _bd = LibBluray.Init();
        _ = LibBluray.SetPlayerSettingText(_bd, SettingPersistentRoot, Path.Join(_workFolder, "persistent"));
        _ = LibBluray.SetPlayerSettingText(_bd, SettingCacheRoot, Path.Join(_workFolder, "cache"));
        _ = LibBluray.SetPlayerSettingText(_bd, SettingJavaHome, Environment.GetEnvironmentVariable("JAVA_HOME") ?? string.Empty);
        _ = LibBluray.SetPlayerSettingText(_bd, SettingMenuLanguage, _settings.MenuLanguage);
        _ = LibBluray.SetPlayerSettingText(_bd, SettingAudioLanguage, _settings.AudioLanguage);
        _ = LibBluray.SetPlayerSettingText(_bd, SettingSubtitleLanguage, _settings.SubtitleLanguage);
        _ = LibBluray.SetPlayerSettingText(_bd, SettingCountry, _settings.Country);
        _ = LibBluray.SetPlayerSetting(_bd, SettingRegion, _settings.Region switch { "B" => 2, "C" => 4, _ => 1 });

        // Discs may block the menu key during logos and trailers, and while a title plays that Jellyfin's own player
        // has already left.
        _ = LibBluray.SetPlayerSetting(_bd, SettingRestrictionLevel, 0);
        if (LibBluray.OpenStream(_bd, 0, &OnReadBlocks) == 0)
        {
            return Fail("The disc can't be read.");
        }

        _hasMenu = LibBluray.GetDiscInfo(_bd)->HasTopMenu != 0;

        // Java menus draw pixels, simple ones pictures with a palette.
        LibBluray.RegisterArgbOverlayProc(_bd, 0, &OnArgbOverlay, 0);
        LibBluray.RegisterOverlayProc(_bd, 0, &OnOverlay);
        Event bdEvent;
        while (LibBluray.GetEvent(_bd, &bdEvent) != 0)
        {
            // These describe the player's settings.
        }

        if (LibBluray.Play(_bd) == 0)
        {
            return Fail("The disc's menu can't be started.");
        }

        new Thread(ReadCommands) { IsBackground = true, Name = "Commands" }.Start();
        var buffer = (byte*)NativeMemory.Alloc(ReadSize);
        while (!_isQuitting)
        {
            while (_commands.TryDequeue(out var command))
            {
                Execute(command);
            }

            while (LibBluray.GetEvent(_bd, &bdEvent) != 0)
            {
                OnEvent(bdEvent);
            }

            var didRead = !_isPaused && IsVideoDue() && LibBluray.ReadExt(_bd, buffer, ReadSize, &bdEvent) > 0;
            if (!_isPaused && bdEvent.Type != 0)
            {
                OnEvent(bdEvent);
                bdEvent = default;
            }

            OpenMenu();
            SendPlaylist();
            SendOverlay();
            if (didRead)
            {
                _stillEnd = null;
            }
            else
            {
                Thread.Sleep(5);
            }
        }

        // The disc's program could keep the process from ending.
        Process.GetCurrentProcess().Kill();
        return 0;
    }

    public void Dispose()
    {
        _image.Dispose();
        _input.Dispose();
        _output.Dispose();
    }

    private void ReadCommands()
    {
        using var reader = new StreamReader(_input);
        while (reader.ReadLine() is { } command)
        {
            _commands.Enqueue(command);
        }

        // The server is gone.
        _commands.Enqueue("quit");
    }

    private void Execute(string command)
    {
        var parts = command.Split(' ');
        switch (parts[0])
        {
            case "key" when parts.Length == 2 && uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var key):
                // Some menus only draw, so nothing has told yet that this one is open. What it plays now is what the
                // viewer chose, and not one of the logos before it.
                _isOpening &= !HasGraphics();
                _ = LibBluray.UserInput(_bd, -1, key | KeyPressed);
                _ = LibBluray.UserInput(_bd, -1, key | KeyTyped);
                _ = LibBluray.UserInput(_bd, -1, key | KeyReleased);
                break;
            case "pause":
                _isPaused = true;
                break;
            case "menu":
                Resume();
                if (parts.Length == 2 && ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds))
                {
                    // Discs can resume the title from where the viewer left it.
                    Leave(milliseconds * (ulong)(TicksPerSecond / 1000));
                }

                CallMenu();
                break;
            case "end":
                Resume();
                SeekToEnd();
                break;
            case "refresh":
                lock (_overlayLock)
                {
                    _isSizeDue = true;
                    _changedArea = new Area(0, 0, int.MaxValue, int.MaxValue);
                }

                _isPictureUnderway = false;
                break;
            case "next":
                _isPictureUnderway = false;
                break;
            case "quit":
                _isQuitting = true;
                break;
        }
    }

    private void Resume()
    {
        _isPaused = false;
        _clockStart = null;
    }

    private void SeekToEnd()
    {
        if (_playlist is { } playlist && GetDuration(playlist) is { } end)
        {
            Leave(end - Math.Min(end, (ulong)(TicksPerSecond / 2)));
        }
    }

    private ulong? GetDuration(uint playlist)
    {
        if (!_durations.TryGetValue(playlist, out var duration))
        {
            var info = LibBluray.GetPlaylistInfo(_bd, playlist, 0);
            if (info is not null)
            {
                duration = info->Duration;
                LibBluray.FreeTitleInfo(info);
            }

            _durations[playlist] = duration;
        }

        return duration;
    }

    // The app has played the title up to there already, so it needn't hear of this.
    private void Leave(ulong time)
    {
        _isLeavingPlaylist = true;
        _ = LibBluray.SeekTime(_bd, time);
    }

    // Reads no faster than the video plays, since menus go by its position.
    private bool IsVideoDue()
    {
        var video = LibBluray.TellTime(_bd) / TicksPerSecond;
        var now = _clock.Elapsed;
        if (_clockStart is not { } start)
        {
            _clockStart = now;
            _videoStart = video;
            return true;
        }

        return video - _videoStart <= (now - start).TotalSeconds + 0.5;
    }

    private void OnEvent(Event bdEvent)
    {
        switch (bdEvent.Type)
        {
            case EventTitle:
                _title = bdEvent.Value;
                if (_isOpening)
                {
                    // What played belongs to the title before.
                    _playlist = null;
                    _newPlaylistTime = null;
                }

                break;
            case EventPlaylist:
                _playlist = bdEvent.Value;
                _openingTime = _clock.Elapsed;
                _isLeavingPlaylist = false;
                _newPlaylistTime = _clock.Elapsed;
                _clockStart = null;
                _stillEnd = null;
                break;
            case EventEndOfTitle:
                // The disc's program can start the same playlist over from here.
                _isLeavingPlaylist = false;
                break;
            case EventAudioStream:
                _audioStream = bdEvent.Value;
                break;
            case EventSubtitleStream:
                _subtitleStream = bdEvent.Value;
                break;
            case EventSubtitles:
                _hasSubtitles = bdEvent.Value != 0;
                break;
            case EventSeek:
                if (!_isLeavingPlaylist)
                {
                    _newPlaylistTime ??= _clock.Elapsed;
                }

                _clockStart = null;
                _stillEnd = null;
                break;
            case EventStillTime when bdEvent.Value > 0:
                HoldStill(TimeSpan.FromSeconds(bdEvent.Value));
                break;
            case EventError:
                Fail("The disc's menu stopped working.");
                break;
            case EventEncrypted:
                Fail("The disc is encrypted.");
                break;
        }
    }

    // Some clips, such as warnings, end with a picture that stays for a while. libbluray says so again each time it is asked
    // for more. A still without a time is for the disc's program to end.
    private void HoldStill(TimeSpan time)
    {
        _stillEnd ??= _clock.Elapsed + time;
        if (_isLeavingPlaylist || _clock.Elapsed >= _stillEnd)
        {
            _stillEnd = null;
            _clockStart = null;
            _ = LibBluray.ReadSkipStill(_bd);
        }
    }

    // Goes to the menu as soon as the disc plays something, which skips the logos and trailers before it. The menu is
    // title 0, or part of a title that the disc goes to from there. Such a title can start with logos of its own.
    private void OpenMenu()
    {
        if (!_isOpening)
        {
            return;
        }

        if (_playlist is not { } playlist)
        {
            // Nothing plays yet. Slow computers can take long to start the disc's program.
        }
        else if (_clock.Elapsed - _openingTime > _maxOpeningTime)
        {
            _isOpening = false;
            _newPlaylistTime ??= _clock.Elapsed;
            _clockStart = null;
        }
        else if (_newPlaylistTime is not { } time)
        {
            // What plays was skipped, so wait for the next.
        }
        else if (_title == 0)
        {
            // Some discs only pass through here on their way to the menu. Until they have, there can be a late event about
            // the clip that played before.
            _isOpening = _clock.Elapsed - time < _playlistDelay;
        }
        else if (!_isMenuCalled)
        {
            CallMenu();
        }
        else if (!IsOpeningClip(playlist))
        {
            _isOpening = false;
        }
        else if (_clock.Elapsed - time > _openingClipDelay)
        {
            if (HasGraphics())
            {
                _isOpening = false;
            }
            else
            {
                _skippedPlaylists.Add(playlist);
                _newPlaylistTime = null;
                SeekToEnd();
            }
        }
    }

    // One that comes back after it was skipped is a menu that repeats itself.
    private bool IsOpeningClip(uint playlist)
        => !_skippedPlaylists.Contains(playlist) && GetDuration(playlist) < _maxOpeningClipLength.TotalSeconds * TicksPerSecond;

    private void CallMenu()
    {
        _isMenuCalled = true;
        _isOpening = _hasMenu && LibBluray.MenuCall(_bd, -1) != 0;
        _openingTime = _clock.Elapsed;
        _skippedPlaylists.Clear();
        if (!_isOpening)
        {
            // Without a menu the disc plays on, which the app needs to hear after leaving a title.
            _newPlaylistTime = _clock.Elapsed;
        }
    }

    private bool HasGraphics()
    {
        lock (_overlayLock)
        {
            return _planes[0]?.HasVisiblePixels() == true || _planes[1]?.HasVisiblePixels() == true;
        }
    }

    private void SendPlaylist()
    {
        if (_isOpening || _playlist is not { } playlist || _newPlaylistTime is not { } time || _clockStart is null)
        {
            return;
        }

        // A menu can also be part of a title, and take longer to load. Without its graphics it would pass for a movie.
        if (_clock.Elapsed - time < (_title == 0 || HasGraphics() ? _playlistDelay : _openingClipDelay))
        {
            return;
        }

        _newPlaylistTime = null;
        var message = new byte[17];
        BinaryPrimitives.WriteUInt32LittleEndian(message, playlist);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), _title);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(8), (uint)(_videoStart * 1000));
        message[12] = HasGraphics() ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(13), (ushort)_audioStream);
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(15), _hasSubtitles ? (ushort)_subtitleStream : SubtitlesOff);
        Send('P', message);
    }

    private void SendOverlay()
    {
        var now = _clock.Elapsed;
        var isHidden = _isOpening && now - _openingTime <= _maxOpeningTime;
        if (isHidden || _isPictureUnderway || now - _lastOverlayTime < _overlayInterval)
        {
            return;
        }

        byte[]? size = null;
        byte[]? rows = null;
        Area area;
        lock (_overlayLock)
        {
            if (_changedArea.IsEmpty)
            {
                return;
            }

            var top = _planes[1] ?? _planes[0];
            var (width, height) = top is null ? _sentSize : (top.Width, top.Height);
            area = _changedArea.Clip(width, height);
            _changedArea = default;
            if (width == 0)
            {
                return;
            }

            if (_isSizeDue || _sentSize != (width, height))
            {
                _isSizeDue = false;
                _sentSize = (width, height);
                area = new Area(0, 0, width, height);
                size = new byte[4];
                BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)width);
                BinaryPrimitives.WriteUInt16LittleEndian(size.AsSpan(2), (ushort)height);
            }

            if (!area.IsEmpty)
            {
                rows = Compose(area);
            }
        }

        _lastOverlayTime = now;
        if (size is not null)
        {
            Send('S', size);
        }

        if (rows is not null)
        {
            var picture = PngWriter.Encode(rows, area.Width, area.Height);
            var message = new byte[4 + picture.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(message, (ushort)area.Left);
            BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(2), (ushort)area.Top);
            picture.CopyTo(message, 4);
            Send('O', message);
            _isPictureUnderway = true;
        }
    }

    // Puts the menu over the subtitles, as rows of PNG pixels.
    private byte[] Compose(Area area)
    {
        var stride = 1 + (area.Width * 4);
        var rows = new byte[stride * area.Height];
        for (var y = 0; y < area.Height; y++)
        {
            for (var x = 0; x < area.Width; x++)
            {
                var pixel = GetPixel(_planes[1], area.Left + x, area.Top + y);
                if (pixel >> 24 == 0)
                {
                    pixel = GetPixel(_planes[0], area.Left + x, area.Top + y);
                }

                BinaryPrimitives.WriteUInt32BigEndian(rows.AsSpan((y * stride) + 1 + (x * 4)), (pixel << 8) | (pixel >> 24));
            }
        }

        return rows;
    }

    private static uint GetPixel(OverlayPlane? plane, int x, int y)
        => plane is null || x >= plane.Width || y >= plane.Height ? 0 : plane.Pixels[(y * plane.Width) + x];

    private int Fail(string reason)
    {
        Send('E', Encoding.UTF8.GetBytes(reason));
        _isQuitting = true;
        return 3;
    }

    private void Send(char type, ReadOnlySpan<byte> message)
    {
        Span<byte> header = stackalloc byte[5];
        header[0] = (byte)type;
        BinaryPrimitives.WriteInt32LittleEndian(header[1..], message.Length);
        try
        {
            _output.Write(header);
            _output.Write(message);
            _output.Flush();
        }
        catch (IOException)
        {
            _isQuitting = true;
        }
    }

    // Changes to the graphics count once the disc says they are complete.
    private void Draw(byte plane, byte command, Area area, Action<OverlayPlane> draw)
    {
        if (plane >= _planes.Length)
        {
            // The third plane lies behind the video.
            return;
        }

        lock (_overlayLock)
        {
            switch (command)
            {
                case OverlayInit:
                    _planes[plane] = new OverlayPlane(area.Width, area.Height);
                    _changedArea = new Area(0, 0, area.Width, area.Height);
                    break;
                case OverlayClose:
                    Close(plane);
                    break;
                case OverlayClear or OverlayHide when _planes[plane] is { } cleared:
                    cleared.Clear(new Area(0, 0, cleared.Width, cleared.Height));
                    _drawnArea = new Area(0, 0, cleared.Width, cleared.Height);
                    break;
                case OverlayWipe when _planes[plane] is { } wiped:
                    wiped.Clear(area);
                    _drawnArea = _drawnArea.Union(area);
                    break;
                case OverlayDraw when _planes[plane] is { } drawn:
                    draw(drawn);
                    _drawnArea = _drawnArea.Union(area);
                    break;
                case OverlayFlush:
                    _changedArea = _changedArea.Union(_drawnArea);
                    _drawnArea = default;
                    break;
            }
        }
    }

    private void Close(int plane)
    {
        if (_planes[plane] is { } closed)
        {
            _planes[plane] = null;
            _changedArea = _changedArea.Union(new Area(0, 0, closed.Width, closed.Height));
        }
    }

    private void CloseAll()
    {
        lock (_overlayLock)
        {
            Close(0);
            Close(1);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnReadBlocks(nint handle, byte* buffer, int firstBlock, int count)
    {
        try
        {
            var length = RandomAccess.Read(_instance._image.SafeFileHandle, new Span<byte>(buffer, count * BlockSize), firstBlock * (long)BlockSize);
            return length / BlockSize;
        }
        catch (IOException)
        {
            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLog(byte* message)
        => Console.Error.WriteLine(Marshal.PtrToStringUTF8((nint)message)?.TrimEnd());

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnArgbOverlay(nint handle, ArgbOverlay* overlay)
    {
        if (overlay is null)
        {
            _instance.CloseAll();
            return;
        }

        var o = *overlay;
        _instance.Draw(o.Plane, o.Command, new Area(o.X, o.Y, o.X + o.Width, o.Y + o.Height), plane =>
        {
            for (var y = 0; y < o.Height; y++)
            {
                plane.DrawRow(o.X, o.Y + y, new ReadOnlySpan<uint>(o.Pixels + (y * o.Stride), o.Width));
            }
        });
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnOverlay(nint handle, Overlay* overlay)
    {
        if (overlay is null)
        {
            _instance.CloseAll();
            return;
        }

        var o = *overlay;
        _instance.Draw(o.Plane, o.Command, new Area(o.X, o.Y, o.X + o.Width, o.Y + o.Height), plane =>
        {
            if (o.Image is null || o.Palette is null)
            {
                return;
            }

            var row = new uint[o.Width];
            var run = o.Image;
            for (var y = 0; y < o.Height; y++)
            {
                for (var x = 0; x < o.Width; run++)
                {
                    // An empty run ends the picture early.
                    if (run->Length == 0)
                    {
                        return;
                    }

                    var length = Math.Min(run->Length, o.Width - x);
                    row.AsSpan(x, length).Fill(ToArgb(o.Palette[run->Color & 0xFF]));
                    x += length;
                }

                plane.DrawRow(o.X, o.Y + y, row);
            }
        });
    }

    // Blu-ray colours are BT.709 video colours.
    private static uint ToArgb(PaletteEntry color)
    {
        static uint Channel(double value) => (uint)Math.Clamp(Math.Round(value), 0, 255);

        var y = 1.164 * (color.Y - 16);
        var cr = color.Cr - 128;
        var cb = color.Cb - 128;
        return ((uint)color.Opacity << 24)
            | (Channel(y + (1.793 * cr)) << 16)
            | (Channel(y - (0.533 * cr) - (0.213 * cb)) << 8)
            | Channel(y + (2.112 * cb));
    }
}
