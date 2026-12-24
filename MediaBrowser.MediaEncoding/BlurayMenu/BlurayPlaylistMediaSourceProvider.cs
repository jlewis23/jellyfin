using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.MediaEncoding.BlurayMenu;

/// <summary>
/// Makes the playlists that a Blu-ray menu starts playable. A Blu-ray image plays its movie otherwise.
/// </summary>
public class BlurayPlaylistMediaSourceProvider : IMediaSourceProvider
{
    private readonly IBlurayMenuManager _blurayMenuManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlurayPlaylistMediaSourceProvider"/> class.
    /// </summary>
    /// <param name="blurayMenuManager">The Blu-ray menu manager.</param>
    public BlurayPlaylistMediaSourceProvider(IBlurayMenuManager blurayMenuManager)
    {
        _blurayMenuManager = blurayMenuManager;
    }

    /// <inheritdoc />
    public Task<IEnumerable<MediaSourceInfo>> GetMediaSources(BaseItem item, CancellationToken cancellationToken)
        => Task.FromResult<IEnumerable<MediaSourceInfo>>(
            item is Video { IsoType: IsoType.BluRay } ? _blurayMenuManager.GetOpenPlaylists(item.Id) : []);

    /// <inheritdoc />
    public Task<ILiveStream> OpenMediaSource(string openToken, List<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
        => throw new NotSupportedException();
}
