using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.Controller.MediaEncoding;

/// <summary>
/// Runs the menus of DVD images (.iso) the way a DVD player does.
/// </summary>
/// <remarks>
/// Methods that take a session return <c>null</c> if it has ended or belongs to another user.
/// </remarks>
public interface IDvdMenuManager
{
    /// <summary>
    /// Inserts a disc.
    /// </summary>
    /// <param name="video">The DVD image.</param>
    /// <param name="userId">The user.</param>
    /// <param name="skipToMenu">Whether to go straight to the disc's menu, skipping what plays before it.</param>
    /// <param name="language">The language to show the menus in, or <c>null</c> for the one the user prefers.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The first thing the disc shows, or <c>null</c> if it isn't a readable DVD image.</returns>
    Task<DvdMenuState?> Open(Video video, Guid userId, bool skipToMenu, string? language, CancellationToken cancellationToken);

    /// <summary>
    /// Presses a button of the current menu.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="number">The number of the menu's state, or <c>null</c> for whichever is showing. The disc only goes on once from each.</param>
    /// <param name="button">The number of the button, counted from 1.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What to show next.</returns>
    Task<DvdMenuState?> Press(string sessionId, Guid userId, int? number, int button, CancellationToken cancellationToken);

    /// <summary>
    /// Continues after a title has played to its end.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="number">The number of the title's state, or <c>null</c> for whichever is showing. The disc only goes on once from each.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What to show next.</returns>
    Task<DvdMenuState?> EndTitle(string sessionId, Guid userId, int? number, CancellationToken cancellationToken);

    /// <summary>
    /// Leaves the playing title for the disc's menu.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="number">The number of the title's state, or <c>null</c> for whichever is showing. The disc only goes on once from each.</param>
    /// <param name="position">The position in the title, which the menu may offer to resume at.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What to show next.</returns>
    Task<DvdMenuState?> CallMenu(string sessionId, Guid userId, int? number, TimeSpan position, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the background picture of the current menu as a JPEG.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="screenId">The menu screen the picture is for.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The picture, or <c>null</c> if that screen is no longer showing.</returns>
    Task<byte[]?> GetBackground(string sessionId, Guid userId, string screenId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the graphics of the current menu as a transparent PNG to lay over the background.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    /// <param name="screenId">The menu screen the graphics are for.</param>
    /// <param name="button">The number of the selected button, counted from 1, or 0 for none.</param>
    /// <param name="isPressed">Whether the button is being pressed.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The graphics, or <c>null</c> if that screen is no longer showing.</returns>
    Task<byte[]?> GetOverlay(string sessionId, Guid userId, string screenId, int button, bool isPressed, CancellationToken cancellationToken);

    /// <summary>
    /// Ejects a disc.
    /// </summary>
    /// <param name="sessionId">The session.</param>
    /// <param name="userId">The user.</param>
    void Close(string sessionId, Guid userId);

    /// <summary>
    /// Gets the titles that menus have opened for playing.
    /// </summary>
    /// <param name="videoId">The DVD image's item id.</param>
    /// <returns>The titles' media sources.</returns>
    IReadOnlyList<MediaSourceInfo> GetOpenTitles(Guid videoId);
}
