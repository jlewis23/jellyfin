using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Makes the titles that a DVD menu starts playable. A DVD image plays its main title otherwise.
/// </summary>
public class DvdTitleMediaSourceProvider : IMediaSourceProvider
{
    private readonly IDvdMenuManager _dvdMenuManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="DvdTitleMediaSourceProvider"/> class.
    /// </summary>
    /// <param name="dvdMenuManager">The DVD menu manager.</param>
    public DvdTitleMediaSourceProvider(IDvdMenuManager dvdMenuManager)
    {
        _dvdMenuManager = dvdMenuManager;
    }

    /// <inheritdoc />
    public Task<IEnumerable<MediaSourceInfo>> GetMediaSources(BaseItem item, CancellationToken cancellationToken)
        => Task.FromResult<IEnumerable<MediaSourceInfo>>(
            item is Video { IsoType: IsoType.Dvd } ? _dvdMenuManager.GetOpenTitles(item.Id) : []);

    /// <inheritdoc />
    public Task<ILiveStream> OpenMediaSource(string openToken, List<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
        => throw new NotSupportedException();
}
