using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.Controller.MediaEncoding;

/// <summary>
/// Runs the menus of Blu-ray images (.iso) the way a Blu-ray player does.
/// </summary>
/// <remarks>
/// Methods that take a session return <c>false</c> if it has ended or belongs to another user.
/// </remarks>
public interface IBlurayMenuManager
{
    /// <summary>
    /// Gets a value indicating whether this server can run Blu-ray menus.
    /// </summary>
    bool IsSupported { get; }

    /// <summary>
    /// Starts a disc's menu.
    /// </summary>
    /// <param name="video">The Blu-ray image.</param>
    /// <param name="userId">The user.</param>
    /// <param name="language">The language to show the menu in, or <c>null</c> for the one the user prefers.</param>
    /// <param name="isBusy">Whether it can't be started because other users' menus take up the server.</param>
    /// <returns>The session's id, or <c>null</c> if the menu can't be started.</returns>
    string? Open(Video video, Guid userId, string? language, out bool isBusy);

    /// <summary>
    /// Writes what the menu shows, until the app disconnects or the menu ends.
    /// </summary>
    /// <remarks>
    /// Each message is a letter, the content's length as a 32-bit little-endian number, and the content.
    /// <c>S</c> gives the width and height of the menu's graphics, which start out transparent, and <c>O</c> the left
    /// and top edge of an area that changed and its new picture as PNG, all as 16-bit numbers. <c>V</c> gives the
    /// video to show, a <see cref="BlurayMenuVideo"/> as JSON. <c>E</c> says why the menu stopped, or why it can't show
    /// a video. <c>K</c> means nothing, and keeps the connection open. An app that lost its connection can call this
    /// again within half a minute, or within 12 hours while it plays a title.
    /// </remarks>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="output">Where to write to.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether there was such a session.</returns>
    Task<bool> StreamUpdates(string sessionId, Guid userId, Stream output, CancellationToken cancellationToken);

    /// <summary>
    /// Presses a key of the remote control.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="key">The key.</param>
    /// <returns>Whether there was such a session.</returns>
    bool PressKey(string sessionId, Guid userId, BlurayMenuKey key);

    /// <summary>
    /// Continues after a title has played to its end.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="number">The title's number, so that a request that arrives twice counts once.</param>
    /// <returns>Whether there was such a session.</returns>
    bool EndTitle(string sessionId, Guid userId, int? number);

    /// <summary>
    /// Leaves the playing title for the menu.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="number">The title's number, so that a request that arrives twice counts once.</param>
    /// <param name="position">Where the viewer left the title, for menus that can resume it.</param>
    /// <returns>Whether there was such a session.</returns>
    bool CallMenu(string sessionId, Guid userId, int? number, TimeSpan? position);

    /// <summary>
    /// Ends a menu.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    void Close(string sessionId, Guid userId);

    /// <summary>
    /// Gets the playlists that menus are showing.
    /// </summary>
    /// <param name="videoId">The Blu-ray image's item id.</param>
    /// <returns>The playlists' media sources.</returns>
    IReadOnlyList<MediaSourceInfo> GetOpenPlaylists(Guid videoId);
}
