using System;
using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// DVD menu controller.
/// </summary>
[Route("")]
[Authorize]
[Tags("Video")]
public class DvdMenuController : BaseJellyfinApiController
{
    private readonly ILibraryManager _libraryManager;
    private readonly IDvdMenuManager _dvdMenuManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="DvdMenuController"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="dvdMenuManager">Instance of the <see cref="IDvdMenuManager"/> interface.</param>
    public DvdMenuController(ILibraryManager libraryManager, IDvdMenuManager dvdMenuManager)
    {
        _libraryManager = libraryManager;
        _dvdMenuManager = dvdMenuManager;
    }

    /// <summary>
    /// Starts a DVD image the way a DVD player does.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="skipToMenu">Whether to go straight to the disc's menu, skipping what plays before it.</param>
    /// <param name="language">Optional. The language to show the menus in, if the disc has it.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <response code="200">Disc started.</response>
    /// <response code="404">Item not found, or not a readable DVD image.</response>
    /// <returns>What the disc shows first.</returns>
    [HttpPost("Videos/{itemId}/DvdMenu")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DvdMenuState>> OpenDvdMenu(
        [FromRoute, Required] Guid itemId,
        [FromQuery] bool skipToMenu,
        [FromQuery] string? language,
        CancellationToken cancellationToken)
    {
        var video = _libraryManager.GetItemById<Video>(itemId, User.GetUserId());
        return video is null
            ? NotFound()
            : ToResult(await _dvdMenuManager.Open(video, User.GetUserId(), skipToMenu, language, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Presses a button of a DVD menu.
    /// </summary>
    /// <param name="sessionId">The DVD session id.</param>
    /// <param name="button">The number of the button, counted from 1.</param>
    /// <param name="number">Optional. The number of the state that this is about, so that a request that arrives twice counts once.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <response code="200">Button pressed.</response>
    /// <response code="404">DVD session not found.</response>
    /// <returns>What the disc shows next.</returns>
    [HttpPost("DvdMenus/{sessionId}/Buttons/{button}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DvdMenuState>> PressDvdMenuButton(
        [FromRoute, Required] string sessionId,
        [FromRoute, Required] int button,
        [FromQuery] int? number,
        CancellationToken cancellationToken)
        => ToResult(await _dvdMenuManager.Press(sessionId, User.GetUserId(), number, button, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Reports that a DVD title has played to its end.
    /// </summary>
    /// <param name="sessionId">The DVD session id.</param>
    /// <param name="number">Optional. The number of the state that this is about, so that a request that arrives twice counts once.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <response code="200">Disc continued.</response>
    /// <response code="404">DVD session not found.</response>
    /// <returns>What the disc shows next.</returns>
    [HttpPost("DvdMenus/{sessionId}/TitleEnded")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DvdMenuState>> EndDvdTitle(
        [FromRoute, Required] string sessionId,
        [FromQuery] int? number,
        CancellationToken cancellationToken)
        => ToResult(await _dvdMenuManager.EndTitle(sessionId, User.GetUserId(), number, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Leaves the playing DVD title for the disc's menu.
    /// </summary>
    /// <param name="sessionId">The DVD session id.</param>
    /// <param name="number">Optional. The number of the state that this is about, so that a request that arrives twice counts once.</param>
    /// <param name="positionTicks">The position in the title, which the menu may offer to resume at.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <response code="200">Menu called.</response>
    /// <response code="404">DVD session not found.</response>
    /// <returns>What the disc shows next.</returns>
    [HttpPost("DvdMenus/{sessionId}/Menu")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DvdMenuState>> CallDvdMenu(
        [FromRoute, Required] string sessionId,
        [FromQuery] int? number,
        [FromQuery] long positionTicks,
        CancellationToken cancellationToken)
        => ToResult(await _dvdMenuManager.CallMenu(sessionId, User.GetUserId(), number, TimeSpan.FromTicks(positionTicks), cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Gets the background picture of a DVD menu.
    /// </summary>
    /// <param name="sessionId">The DVD session id.</param>
    /// <param name="screenId">The menu screen id.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <response code="200">Picture returned.</response>
    /// <response code="404">DVD session not found, or no longer at that screen.</response>
    /// <returns>The picture.</returns>
    [HttpGet("DvdMenus/{sessionId}/Screens/{screenId}/Background")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetDvdMenuBackground(
        [FromRoute, Required] string sessionId,
        [FromRoute, Required] string screenId,
        CancellationToken cancellationToken)
    {
        var picture = await _dvdMenuManager.GetBackground(sessionId, User.GetUserId(), screenId, cancellationToken).ConfigureAwait(false);
        return picture is null ? NotFound() : File(picture, MediaTypeNames.Image.Jpeg);
    }

    /// <summary>
    /// Gets the graphics of a DVD menu, to lay over its background picture.
    /// </summary>
    /// <param name="sessionId">The DVD session id.</param>
    /// <param name="screenId">The menu screen id.</param>
    /// <param name="button">The number of the selected button, counted from 1, or 0 for none.</param>
    /// <param name="pressed">Whether the button is being pressed.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <response code="200">Graphics returned.</response>
    /// <response code="404">DVD session not found, or no longer at that screen.</response>
    /// <returns>The graphics.</returns>
    [HttpGet("DvdMenus/{sessionId}/Screens/{screenId}/Overlay")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesImageFile]
    public async Task<ActionResult> GetDvdMenuOverlay(
        [FromRoute, Required] string sessionId,
        [FromRoute, Required] string screenId,
        [FromQuery] int button,
        [FromQuery] bool pressed,
        CancellationToken cancellationToken)
    {
        var graphics = await _dvdMenuManager.GetOverlay(sessionId, User.GetUserId(), screenId, button, pressed, cancellationToken).ConfigureAwait(false);
        return graphics is null ? NotFound() : File(graphics, MediaTypeNames.Image.Png);
    }

    /// <summary>
    /// Ends a DVD session.
    /// </summary>
    /// <param name="sessionId">The DVD session id.</param>
    /// <response code="204">DVD session ended.</response>
    /// <returns>A <see cref="NoContentResult"/>.</returns>
    [HttpDelete("DvdMenus/{sessionId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult CloseDvdMenu([FromRoute, Required] string sessionId)
    {
        _dvdMenuManager.Close(sessionId, User.GetUserId());
        return NoContent();
    }

    private ActionResult<DvdMenuState> ToResult(DvdMenuState? state)
        => state is null ? NotFound() : state;
}
