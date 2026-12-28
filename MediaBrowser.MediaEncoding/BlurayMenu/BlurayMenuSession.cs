using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.MediaEncoding.BlurayMenu;

/// <summary>
/// One viewer's Blu-ray menu.
/// </summary>
internal sealed class BlurayMenuSession : IDisposable
{
    /// <summary>
    /// The size of a message's type and length.
    /// </summary>
    public const int HeaderSize = 5;

    // The menu waits until the app has a picture before it sends the next, so this many mean that something is wrong.
    private const int MaxWaitingUpdates = 100;
    private const long MaxWaitingBytes = 64 * 1024 * 1024;

    // Proxies close connections that stay silent.
    private static readonly TimeSpan _keepAliveInterval = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan _reconnectTime = TimeSpan.FromSeconds(30);

    // Titles play without the menu, so the viewer can pause one and let the device sleep.
    private static readonly TimeSpan _titleReconnectTime = TimeSpan.FromHours(12);

    private readonly Lock _lock = new();

    // The process may not read what it gets. Only those who send something may have to wait for that.
    private readonly Lock _sendLock = new();
    private Channel<byte[]>? _updates;
    private DateTime? _idleSince = DateTime.UtcNow;
    private byte[]? _shown;
    private int _version;
    private int? _leftVersion;
    private bool _isTitle;
    private long _waitingBytes;
    private volatile bool _isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlurayMenuSession"/> class.
    /// </summary>
    /// <param name="id">The session's id.</param>
    /// <param name="userId">The user.</param>
    /// <param name="videoId">The Blu-ray image's item id.</param>
    /// <param name="path">The path of the image.</param>
    /// <param name="folder">The folder the process works in.</param>
    /// <param name="process">The process that runs the menu.</param>
    /// <param name="movie">The disc's movie.</param>
    /// <param name="movieStreams">The tracks of the movie.</param>
    public BlurayMenuSession(
        string id,
        Guid userId,
        Guid videoId,
        string path,
        string folder,
        AppContainerProcess process,
        Task<BlurayDiscInfo> movie,
        IReadOnlyList<MediaStream> movieStreams)
    {
        Id = id;
        UserId = userId;
        VideoId = videoId;
        Path = path;
        Folder = folder;
        Process = process;
        Movie = movie;
        MovieStreams = movieStreams;
    }

    public string Id { get; }

    public Guid UserId { get; }

    public Guid VideoId { get; }

    public string Path { get; }

    public string Folder { get; }

    public AppContainerProcess Process { get; }

    public DateTime StartTime { get; } = DateTime.UtcNow;

    /// <summary>
    /// Gets since when no app has been connected, or <c>null</c> if one is.
    /// </summary>
    public DateTime? IdleSince
    {
        get
        {
            lock (_lock)
            {
                return _idleSince;
            }
        }
    }

    /// <summary>
    /// Gets the disc's movie, which takes a moment to look up.
    /// </summary>
    public Task<BlurayDiscInfo> Movie { get; }

    public IReadOnlyList<MediaStream> MovieStreams { get; }

    /// <summary>
    /// Gets the playlists that were shown, so that the menu doesn't read the disc each time it goes back to one.
    /// </summary>
    public ConcurrentDictionary<int, BlurayDiscInfo> Playlists { get; } = new();

    /// <summary>
    /// Gets the media sources of the playlists that were shown.
    /// </summary>
    public ConcurrentDictionary<int, MediaSourceInfo> Sources { get; } = new();

    /// <summary>
    /// Gets the media source of the playlist that is showing, if it isn't the movie.
    /// </summary>
    public MediaSourceInfo? Source { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the disc is playing a decoy of the movie, whose positions differ from the
    /// movie's.
    /// </summary>
    public bool IsDecoy { get; private set; }

    /// <summary>
    /// Sends the process a command.
    /// </summary>
    /// <param name="command">The command.</param>
    public void Send(string command)
    {
        lock (_sendLock)
        {
            if (_isDisposed)
            {
                return;
            }

            try
            {
                Process.Input.Write(Encoding.ASCII.GetBytes(command + "\n"));
                Process.Input.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // It ended.
            }
        }
    }

    /// <summary>
    /// Checks whether the app has been gone for so long that it won't come back.
    /// </summary>
    /// <param name="now">The time.</param>
    /// <returns><c>true</c> if nobody needs the menu anymore.</returns>
    public bool IsAbandoned(DateTime now)
    {
        lock (_lock)
        {
            return now - _idleSince >= (_isTitle ? _titleReconnectTime : _reconnectTime);
        }
    }

    /// <summary>
    /// Notes that the menu went on to another playlist.
    /// </summary>
    /// <returns>The playlist's version, which counts up.</returns>
    public int StartPlaylist() => Interlocked.Increment(ref _version);

    /// <summary>
    /// Has the menu go on from a playlist, once. An app that got no answer asks again, maybe before the next playlist
    /// has started.
    /// </summary>
    /// <param name="version">The playlist's version, or <c>null</c> for whichever is showing.</param>
    /// <param name="command">The command that makes the menu go on.</param>
    public void Leave(int? version, string command)
    {
        lock (_lock)
        {
            if (version.HasValue && (version != _version || version == _leftVersion))
            {
                return;
            }

            _leftVersion = _version;
            _isTitle = false;
            if (_idleSince.HasValue)
            {
                // An app that was gone during the title is about to connect again.
                _idleSince = DateTime.UtcNow;
            }
        }

        Send(command);
    }

    /// <summary>
    /// Has the app show a playlist, unless the menu went on to yet another one meanwhile.
    /// </summary>
    /// <param name="version">The playlist's version.</param>
    /// <param name="source">The media source, or <c>null</c> for the movie.</param>
    /// <param name="update">What to tell the app, as JSON.</param>
    /// <param name="isTitle">Whether the menu has to wait until the app has played it.</param>
    /// <param name="isDecoy">Whether it is a decoy, which the app shows the movie for.</param>
    public void ShowPlaylist(int version, MediaSourceInfo? source, byte[] update, bool isTitle, bool isDecoy)
    {
        lock (_lock)
        {
            if (version != _version)
            {
                return;
            }

            Source = source;
            IsDecoy = isDecoy;
            _isTitle = isTitle;
            _shown = CreateMessage('V', update);
            Publish(_shown);
        }

        if (isTitle)
        {
            Send("pause");
        }
    }

    /// <summary>
    /// Tells the app that a playlist can't be shown, unless the menu went on to another one meanwhile.
    /// </summary>
    /// <param name="version">The playlist's version.</param>
    /// <param name="reason">The reason.</param>
    public void ShowError(int version, string reason)
    {
        lock (_lock)
        {
            if (version == _version)
            {
                _isTitle = false;
                _shown = CreateMessage('E', Encoding.UTF8.GetBytes(reason));
                Publish(_shown);
            }
        }
    }

    /// <summary>
    /// Passes a message on to the app, if it is connected.
    /// </summary>
    /// <param name="message">The message, with its type and length.</param>
    public void Publish(byte[] message)
    {
        lock (_lock)
        {
            if (_updates is not { } updates)
            {
                return;
            }

            _waitingBytes += message.Length;
            if (updates.Reader.Count > MaxWaitingUpdates || _waitingBytes > MaxWaitingBytes || !updates.Writer.TryWrite(message))
            {
                updates.Writer.TryComplete();
            }
        }
    }

    /// <summary>
    /// Sends the app everything that changes until it disconnects or the menu ends. Only one app at a time gets
    /// updates: another one takes over.
    /// </summary>
    /// <param name="output">Where to send the updates.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that ends with the updates.</returns>
    public async Task StreamUpdates(Stream output, CancellationToken cancellationToken)
    {
        var updates = Channel.CreateUnbounded<byte[]>();
        lock (_lock)
        {
            if (_isDisposed)
            {
                return;
            }

            _updates?.Writer.TryComplete();
            _updates = updates;
            _idleSince = null;
            _waitingBytes = _shown?.Length ?? 0;
            if (_shown is not null)
            {
                updates.Writer.TryWrite(_shown);
            }
        }

        // Start with the whole picture.
        Send("refresh");
        try
        {
            // Have the app get the response's headers right away.
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            var nextUpdate = updates.Reader.WaitToReadAsync(cancellationToken).AsTask();
            var hasPicture = false;
            while (true)
            {
                if (await Task.WhenAny(nextUpdate, Task.Delay(_keepAliveInterval, cancellationToken)).ConfigureAwait(false) != nextUpdate)
                {
                    await output.WriteAsync(CreateMessage('K', []), cancellationToken).ConfigureAwait(false);
                }
                else if (!await nextUpdate.ConfigureAwait(false))
                {
                    return;
                }
                else
                {
                    while (updates.Reader.TryRead(out var update))
                    {
                        lock (_lock)
                        {
                            _waitingBytes -= _updates == updates ? update.Length : 0;
                        }

                        hasPicture |= update[0] == (byte)'O';
                        await output.WriteAsync(update, cancellationToken).ConfigureAwait(false);
                    }

                    nextUpdate = updates.Reader.WaitToReadAsync(cancellationToken).AsTask();
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (hasPicture && updates.Reader.Count == 0)
                {
                    // The app has taken the picture, so the menu can send what has changed since.
                    hasPicture = false;
                    Send("next");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The app disconnected.
        }
        finally
        {
            lock (_lock)
            {
                if (_updates == updates)
                {
                    _updates = null;
                    _idleSince = DateTime.UtcNow;
                }
            }
        }
    }

    /// <summary>
    /// Ends the menu.
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _updates?.Writer.TryComplete();
        }

        Process.Dispose();
    }

    private static byte[] CreateMessage(char type, byte[] content)
    {
        var message = new byte[HeaderSize + content.Length];
        message[0] = (byte)type;
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(1), content.Length);
        content.CopyTo(message, HeaderSize);
        return message;
    }
}
