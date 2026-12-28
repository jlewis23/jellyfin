using System;
using System.Runtime.InteropServices;

namespace Jellyfin.BlurayMenu;

/// <summary>
/// Checks the limits this program runs under.
/// </summary>
internal static partial class Sandbox
{
    private const nint CurrentProcessToken = -4;
    private const int TokenIsAppContainer = 29;
    private const int TokenCapabilities = 30;

    /// <summary>
    /// Checks that this process is in an app container without any capabilities, so without network access.
    /// </summary>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsActive()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var value = new byte[4096];
        return GetTokenInformation(CurrentProcessToken, TokenIsAppContainer, value, value.Length, out _)
            && BitConverter.ToInt32(value) != 0
            && GetTokenInformation(CurrentProcessToken, TokenCapabilities, value, value.Length, out _)
            && BitConverter.ToInt32(value) == 0;
    }

    [LibraryImport("advapi32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(nint token, int informationClass, [Out] byte[] information, int length, out int returnLength);
}
