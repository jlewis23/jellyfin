using System;
using System.IO;
using System.IO.Pipelines;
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

    [Fact]
    public async Task StreamUpdates_Picture_AsksForTheNextOnceItIsSent()
    {
        // As on a slow connection, the next message has to wait until the app has the last one.
        var updates = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
        var commands = new Pipe();
        var session = CreateSession(Guid.NewGuid(), commands.Writer.AsStream());
        using var cancellation = new CancellationTokenSource();
        var connection = session.StreamUpdates(updates.Writer.AsStream(), cancellation.Token);
        Assert.Equal("refresh\n", await Read(commands.Reader));

        session.Publish("O\u0003\0\0\0one"u8.ToArray());
        session.Publish("O\u0003\0\0\0two"u8.ToArray());
        session.Publish("V\u0005\0\0\0video"u8.ToArray());
        Assert.Equal("O\u0003\0\0\0one", await Read(updates.Reader));
        Assert.Equal("O\u0003\0\0\0two", await Read(updates.Reader));
        var last = await updates.Reader.ReadAsync(TestContext.Current.CancellationToken);
        Assert.False(commands.Reader.TryRead(out _));

        updates.Reader.AdvanceTo(last.Buffer.End);
        Assert.Equal("next\n", await Read(commands.Reader));

        await cancellation.CancelAsync();
        await connection;
    }

    [Fact]
    public async Task Send_ProcessDoesNotRead_OnlyBlocksSender()
    {
        // It has room for one byte.
        var commands = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
        var session = CreateSession(Guid.NewGuid(), commands.Writer.AsStream());
        session.StartPlaylist();
        var sending = Task.Run(() => session.Leave(null, "menu"), TestContext.Current.CancellationToken);
        Assert.NotSame(sending, await Task.WhenAny(sending, Task.Delay(200, TestContext.Current.CancellationToken)));

        var others = Task.Run(
            () =>
            {
                session.Publish("V\u0005\0\0\0video"u8.ToArray());
                Assert.NotNull(session.IdleSince);
                session.Dispose();
            },
            TestContext.Current.CancellationToken);
        await others.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await commands.Reader.CompleteAsync();
        await sending;
    }

    [Fact]
    public async Task Publish_AppTakesNothing_EndsConnectionBeforeMemoryDoes()
    {
        var updates = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
        var session = CreateSession(Guid.NewGuid());
        var connection = session.StreamUpdates(updates.Writer.AsStream(), TestContext.Current.CancellationToken);
        var message = new byte[30 * 1024 * 1024];
        for (var i = 0; i < 5; i++)
        {
            session.Publish(message);
        }

        // It still gets what fits.
        using var received = new MemoryStream();
        var receiving = updates.Reader.CopyToAsync(received, TestContext.Current.CancellationToken);
        await connection.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await updates.Writer.CompleteAsync();
        await receiving;
        Assert.Equal(2 * message.Length, received.Length);
    }

    [Fact]
    public async Task IsAbandoned_AppIsGone_AllowsLongerDuringTitles()
    {
        var session = CreateSession(Guid.NewGuid());
        Assert.True(IsAbandonedAfter(TimeSpan.FromMinutes(1)));

        session.ShowPlaylist(session.StartPlaylist(), null, [], true, false);
        Assert.False(IsAbandonedAfter(TimeSpan.FromHours(11)));
        Assert.True(IsAbandonedAfter(TimeSpan.FromHours(13)));

        // Once the title is over, the app has as long as in any menu.
        var idleSince = session.IdleSince;
        await Task.Delay(20, TestContext.Current.CancellationToken);
        session.Leave(null, "end");
        Assert.True(session.IdleSince > idleSince);
        Assert.False(IsAbandonedAfter(TimeSpan.FromSeconds(20)));
        Assert.True(IsAbandonedAfter(TimeSpan.FromMinutes(1)));

        session.ShowPlaylist(session.StartPlaylist(), null, [], true, false);
        session.ShowPlaylist(session.StartPlaylist(), null, [], false, false);
        Assert.True(IsAbandonedAfter(TimeSpan.FromMinutes(1)));

        session.ShowPlaylist(session.StartPlaylist(), null, [], true, false);
        session.ShowError(session.StartPlaylist(), "why");
        Assert.True(IsAbandonedAfter(TimeSpan.FromMinutes(1)));

        bool IsAbandonedAfter(TimeSpan time) => session.IsAbandoned(session.IdleSince!.Value + time);
    }

    [Fact]
    public async Task IsAbandoned_AppIsConnected_IsFalse()
    {
        var session = CreateSession(Guid.NewGuid());
        using var cancellation = new CancellationTokenSource();
        var connection = session.StreamUpdates(Stream.Null, cancellation.Token);
        session.Leave(null, "menu");

        Assert.Null(session.IdleSince);
        Assert.False(session.IsAbandoned(DateTime.UtcNow + TimeSpan.FromDays(1)));

        await cancellation.CancelAsync();
        await connection;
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

    private static async Task<string> Read(PipeReader reader)
    {
        var result = await reader.ReadAsync(TestContext.Current.CancellationToken);
        var text = Encoding.Latin1.GetString(result.Buffer);
        reader.AdvanceTo(result.Buffer.End);
        return text;
    }
}
