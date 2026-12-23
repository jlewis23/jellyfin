using System;
using System.Collections.Generic;

namespace MediaBrowser.Model.MediaInfo;

/// <summary>
/// A clip that a playlist of a Blu-ray image (.iso) plays.
/// </summary>
/// <param name="Ranges">The bytes of the image that hold the clip, each as a start and an exclusive end.</param>
/// <param name="Duration">How long the playlist plays the clip.</param>
/// <param name="InPoint">The timestamp in the clip to start at, or <c>null</c> for its start.</param>
/// <param name="OutPoint">The timestamp in the clip to stop at, or <c>null</c> for its end.</param>
public sealed record BlurayImageClip(
    IReadOnlyList<(long Start, long End)> Ranges,
    TimeSpan Duration,
    TimeSpan? InPoint,
    TimeSpan? OutPoint)
{
    /// <summary>
    /// Gets the packet ids of the clip's streams, in the clip's order. The clips of a playlist can have different ones.
    /// </summary>
    public IReadOnlyList<int> StreamPids { get; init; } = [];
}
