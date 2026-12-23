using System;
using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Blu-ray menu controller.
/// </summary>
[Route("")]
[Authorize]
[Tags("Video")]
public class BlurayMenuController : BaseJellyfinApiController
{
    private readonly ILibraryManager _libraryManager;
    private readonly IBlurayMenuManager _blurayMenuManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlurayMenuController"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="blurayMenuManager">Instance of the <see cref="IBlurayMenuManager"/> interface.</param>
    public BlurayMenuController(ILibraryManager libraryManager, IBlurayMenuManager blurayMenuManager)
    {
        _libraryManager = libraryManager;
        _blurayMenuManager = blurayMenuManager;
    }

    /// <summary>
    /// Gets whether this server can run Blu-ray menus.
    /// </summary>
    /// <response code="200">Support returned.</response>
    /// <returns><c>true</c> if it can.</returns>
    [HttpGet("BlurayMenus/Support")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<bool> GetBlurayMenuSupport() => _blurayMenuManager.IsSupported;

    /// <summary>
    /// Starts the menu of a Blu-ray image.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="language">Optional. The language to show the menu in, if the disc has it.</param>
    /// <response code="200">Menu started.</response>
    /// <response code="404">Item not found, or its menu can't be started.</response>
    /// <response code="503">Other users have as many menus open as the server can run.</response>
    /// <returns>The menu session.</returns>
    [HttpPost("Videos/{itemId}/BlurayMenu")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public ActionResult<BlurayMenuSessionInfo> OpenBlurayMenu([FromRoute, Required] Guid itemId, [FromQuery] string? language)
    {
        if (_libraryManager.GetItemById<Video>(itemId, User.GetUserId()) is not { } video)
        {
            return NotFound();
        }

        if (_blurayMenuManager.Open(video, User.GetUserId(), language, out var isBusy) is { } sessionId)
        {
            return new BlurayMenuSessionInfo { SessionId = sessionId };
        }

        return isBusy ? StatusCode(StatusCodes.Status503ServiceUnavailable) : NotFound();
    }

    /// <summary>
    /// Gets what a Blu-ray menu shows, as a stream of messages that goes on until the menu ends.
    /// </summary>
    /// <param name="sessionId">The menu session id.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <response code="200">Updates returned.</response>
    /// <response code="404">Menu session not found.</response>
    /// <returns>A <see cref="Task"/> that ends with the updates.</returns>
    [HttpGet("BlurayMenus/{sessionId}/Updates")]
    [Produces(MediaTypeNames.Application.Octet)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task GetBlurayMenuUpdates([FromRoute, Required] string sessionId, CancellationToken cancellationToken)
    {
        // The menu has to react right away, so neither the server nor a proxy such as nginx may wait for more.
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.Headers["X-Accel-Buffering"] = "no";
        Response.ContentType = MediaTypeNames.Application.Octet;
        Response.Headers.CacheControl = "no-store";
        if (!await _blurayMenuManager.StreamUpdates(sessionId, User.GetUserId(), Response.Body, cancellationToken).ConfigureAwait(false))
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
        }
    }

    /// <summary>
    /// Presses a key in a Blu-ray menu.
    /// </summary>
    /// <param name="sessionId">The menu session id.</param>
    /// <param name="key">The key.</param>
    /// <response code="204">Key pressed.</response>
    /// <response code="404">Menu session not found.</response>
    /// <returns>A <see cref="NoContentResult"/>, or a <see cref="NotFoundResult"/>.</returns>
    [HttpPost("BlurayMenus/{sessionId}/Keys/{key}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult PressBlurayMenuKey([FromRoute, Required] string sessionId, [FromRoute, Required] BlurayMenuKey key)
        => _blurayMenuManager.PressKey(sessionId, User.GetUserId(), key) ? NoContent() : NotFound();

    /// <summary>
    /// Reports that a title a Blu-ray menu started has played to its end.
    /// </summary>
    /// <param name="sessionId">The menu session id.</param>
    /// <param name="number">Optional. The title's number, so that a request that arrives twice counts once.</param>
    /// <response code="204">Menu continued.</response>
    /// <response code="404">Menu session not found.</response>
    /// <returns>A <see cref="NoContentResult"/>, or a <see cref="NotFoundResult"/>.</returns>
    [HttpPost("BlurayMenus/{sessionId}/TitleEnded")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult EndBlurayTitle([FromRoute, Required] string sessionId, [FromQuery] int? number)
        => _blurayMenuManager.EndTitle(sessionId, User.GetUserId(), number) ? NoContent() : NotFound();

    /// <summary>
    /// Leaves the title a Blu-ray menu started for the menu.
    /// </summary>
    /// <param name="sessionId">The menu session id.</param>
    /// <param name="number">Optional. The title's number, so that a request that arrives twice counts once.</param>
    /// <param name="positionTicks">Optional. Where the viewer left the title, in ticks, for menus that can resume it.</param>
    /// <response code="204">Menu called.</response>
    /// <response code="404">Menu session not found.</response>
    /// <returns>A <see cref="NoContentResult"/>, or a <see cref="NotFoundResult"/>.</returns>
    [HttpPost("BlurayMenus/{sessionId}/Menu")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult CallBlurayMenu([FromRoute, Required] string sessionId, [FromQuery] int? number, [FromQuery] long? positionTicks)
        => _blurayMenuManager.CallMenu(sessionId, User.GetUserId(), number, positionTicks is { } ticks ? TimeSpan.FromTicks(ticks) : null) ? NoContent() : NotFound();

    /// <summary>
    /// Ends a Blu-ray menu.
    /// </summary>
    /// <param name="sessionId">The menu session id.</param>
    /// <response code="204">Menu ended.</response>
    /// <returns>A <see cref="NoContentResult"/>.</returns>
    [HttpDelete("BlurayMenus/{sessionId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult CloseBlurayMenu([FromRoute, Required] string sessionId)
    {
        _blurayMenuManager.Close(sessionId, User.GetUserId());
        return NoContent();
    }
}
