using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.MediaEncoding.BlurayMenu;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BlurayMenu;

public class BlurayMenuSessionTests
{
    [Fact]
    public async Task StreamUpdates_ConnectedAgain_RepeatsWhatIsShown()
    {
        var session = CreateSession(Guid.NewGuid());
        session.ShowPlaylist(session.StartPlaylist(), null, "video"u8.ToArray(), false, false);

        Assert.Equal("V\u0005\0\0\0video", await Connect(session));
        Assert.Equal("V\u0005\0\0\0video", await Connect(session));
    }

    [Fact]
    public async Task ShowError_IsRepeatedToo()
    {
        var session = CreateSession(Guid.NewGuid());
        session.ShowPlaylist(session.StartPlaylist(), null, "video"u8.ToArray(), false, false);

        session.ShowError(session.StartPlaylist(), "why");

        Assert.Equal("E\u0003\0\0\0why", await Connect(session));
    }

    [Fact]
    public async Task ShowError_MenuWentOn_IsLeftOut()
    {
        var session = CreateSession(Guid.NewGuid());
        var failed = session.StartPlaylist();
        session.ShowPlaylist(session.StartPlaylist(), null, "video"u8.ToArray(), false, false);

        session.ShowError(failed, "why");

        Assert.Equal("V\u0005\0\0\0video", await Connect(session));
    }

    [Fact]
    public void Leave_AskedAgain_CountsOnce()
    {
        using var input = new MemoryStream();
        var session = CreateSession(Guid.NewGuid(), input);
        var first = session.StartPlaylist();

        // An app that got no answer may ask again before the next playlist starts, or after.
        session.Leave(first, "end");
        session.Leave(first, "end");
        var second = session.StartPlaylist();
        session.Leave(first, "end");
        session.Leave(second, "menu");
        session.Leave(second, "menu");

        Assert.Equal("end\nmenu\n", Encoding.ASCII.GetString(input.ToArray()));
    }

    [Fact]
    public void Leave_AppDoesNotSayFromWhere_LeavesWhatIsShowing()
    {
        using var input = new MemoryStream();
        var session = CreateSession(Guid.NewGuid(), input);
        session.StartPlaylist();
        session.Leave(null, "end");
        session.StartPlaylist();
        session.Leave(null, "end");

        Assert.Equal("end\nend\n", Encoding.ASCII.GetString(input.ToArray()));
    }

    [Fact]
    public async Task IdleSince_OnlySetWhileDisconnected()
    {
        var session = CreateSession(Guid.NewGuid());
        Assert.NotNull(session.IdleSince);

        using var cancellation = new CancellationTokenSource();
        var connection = session.StreamUpdates(Stream.Null, cancellation.Token);
        Assert.Null(session.IdleSince);

        await cancellation.CancelAsync();
        await connection;
        Assert.NotNull(session.IdleSince);
    }

    /// <summary>
    /// Creates a session whose process does nothing.
    /// </summary>
    /// <param name="userId">The viewer.</param>
    /// <param name="input">Where the process's commands go.</param>
    /// <returns>The session.</returns>
    internal static BlurayMenuSession CreateSession(Guid userId, Stream? input = null)
    {
        var process = new AppContainerProcess(new SafeFileHandle(), new SafeFileHandle(), input ?? Stream.Null, Stream.Null, Stream.Null);
        return new BlurayMenuSession("id", userId, Guid.Empty, string.Empty, string.Empty, process, Task.FromResult(new BlurayDiscInfo()), []);
    }

    // Gets what an app is sent as soon as it connects.
    private static async Task<string> Connect(BlurayMenuSession session)
    {
        using var output = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        var connection = session.StreamUpdates(output, cancellation.Token);
        await cancellation.CancelAsync();
        await connection;
        return Encoding.Latin1.GetString(output.ToArray());
    }
}
