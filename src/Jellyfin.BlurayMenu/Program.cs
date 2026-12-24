using System;
using System.Globalization;

namespace Jellyfin.BlurayMenu;

/// <summary>
/// Runs the menu of one Blu-ray image for the Jellyfin server, which starts this program in an app container.
/// </summary>
/// <remarks>
/// Blu-ray menus are programs that come with the disc, so they must not run with the server's own rights.
/// The arguments are the inherited handles of the image, of what to read commands from and of what to write messages
/// to, a folder to work in, the path of libbluray, and the <see cref="PlayerSettings"/>. The standard input and output are
/// no use for this: Java writes to the output, and waiting for input keeps some libraries from loading.
/// </remarks>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 10
            || !long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var image)
            || !long.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var input)
            || !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var output))
        {
            Console.Error.WriteLine("This program is started by the Jellyfin server.");
            return 1;
        }

        if (!Sandbox.IsActive())
        {
            Console.Error.WriteLine("Refusing to run a disc's menu outside of an app container.");
            return 2;
        }

        LibBluray.Load(args[4]);
        using var host = new MenuHost((nint)image, (nint)input, (nint)output, args[3], new PlayerSettings(args[5], args[6], args[7], args[8], args[9]));
        return host.Run();
    }
}
