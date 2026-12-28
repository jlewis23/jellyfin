using System;
using System.Collections.Generic;
using System.Threading;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// One viewer's DVD player, with a disc in it.
/// </summary>
internal sealed class DvdMenuSession
{
    public required string Id { get; init; }

    public required Guid UserId { get; init; }

    public required Guid VideoId { get; init; }

    public required string Path { get; init; }

    public required DvdDisc Disc { get; init; }

    public required DvdVirtualMachine Player { get; init; }

    /// <summary>
    /// Gets the lock that keeps the viewer's requests one at a time.
    /// </summary>
    public SemaphoreSlim Lock { get; } = new(1, 1);

    public DateTime LastUsed { get; set; }

    /// <summary>
    /// Gets the tracks of the movie, which the item plays.
    /// </summary>
    public required IReadOnlyList<MediaStream> MovieStreams { get; init; }

    /// <summary>
    /// Gets or sets how often the disc has gone on.
    /// </summary>
    public int Number { get; set; }

    /// <summary>
    /// Gets or sets what the disc shows, or <c>null</c> if that has yet to be worked out.
    /// </summary>
    public DvdMenuState? State { get; set; }

    /// <summary>
    /// Gets or sets the stop that the screen or title below belongs to.
    /// </summary>
    public DvdStop Shown { get; set; } = DvdStop.Stopped;

    public string? ScreenId { get; set; }

    public DvdMenuScreen? Screen { get; set; }

    /// <summary>
    /// Gets or sets the background picture, once asked for.
    /// </summary>
    public byte[]? Background { get; set; }

    public DvdTitleInfo? Title { get; set; }

    /// <summary>
    /// Gets or sets the media source of the title, if it isn't the disc's main one.
    /// </summary>
    public MediaSourceInfo? TitleSource { get; set; }
}
