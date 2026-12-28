using System;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using MediaBrowser.MediaEncoding.BlurayMenu;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BlurayMenu;

[SupportedOSPlatform("windows")]
public class AppContainerProcessTests
{
    private const string Container = "S-1-15-2-1-2-3-4-5-6-7";
    private const string OtherContainer = "S-1-15-2-7-6-5-4-3-2-1";
    private const string AllContainers = "S-1-15-2-1";
    private const string Everyone = "S-1-1-0";

    [Theory]
    [InlineData(Container, FileSystemRights.ReadAndExecute, PropagationFlags.None, true)]
    [InlineData(Container, FileSystemRights.FullControl, PropagationFlags.None, true)]
    [InlineData(AllContainers, FileSystemRights.ReadAndExecute, PropagationFlags.None, true)]
    [InlineData(AllContainers, FileSystemRights.ReadAndExecute, PropagationFlags.InheritOnly, false)]
    [InlineData(Container, FileSystemRights.Read, PropagationFlags.None, false)]
    [InlineData(OtherContainer, FileSystemRights.ReadAndExecute, PropagationFlags.None, false)]
    [InlineData(Everyone, FileSystemRights.FullControl, PropagationFlags.None, false)]
    public void IsGranted_NeedsARuleForContainers(string identity, FileSystemRights rights, PropagationFlags propagation, bool expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows access rules.");

        var security = new DirectorySecurity();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(identity),
            rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            propagation,
            AccessControlType.Allow));

        Assert.Equal(expected, AppContainerProcess.IsGranted(security, new SecurityIdentifier(Container), FileSystemRights.ReadAndExecute));
    }
}
