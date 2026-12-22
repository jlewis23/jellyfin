using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Jellyfin.BlurayMenu;

/// <summary>
/// The parts of libbluray's interface that menus need.
/// </summary>
internal static unsafe partial class LibBluray
{
    public const uint SettingRegion = 20;
    public const uint SettingAudioLanguage = 16;
    public const uint SettingSubtitleLanguage = 17;
    public const uint SettingMenuLanguage = 18;
    public const uint SettingCountry = 19;
    public const uint SettingRestrictionLevel = 0x102;
    public const uint SettingPersistentRoot = 0x200;
    public const uint SettingCacheRoot = 0x201;
    public const uint SettingJavaHome = 0x202;

    public const uint EventError = 1;
    public const uint EventEncrypted = 3;
    public const uint EventTitle = 5;
    public const uint EventPlaylist = 6;
    public const uint EventAudioStream = 11;
    public const uint EventSubtitleStream = 13;
    public const uint EventSubtitles = 17;
    public const uint EventSeek = 24;

    public const byte OverlayInit = 0;
    public const byte OverlayClose = 1;
    public const byte OverlayClear = 2;
    public const byte OverlayDraw = 3;
    public const byte OverlayWipe = 4;
    public const byte OverlayHide = 5;
    public const byte OverlayFlush = 6;

    private const string Library = "libbluray";

    /// <summary>
    /// Loads the library.
    /// </summary>
    /// <param name="path">The path of the library, which has the ones it needs next to it.</param>
    public static void Load(string path)
        => NativeLibrary.SetDllImportResolver(
            typeof(LibBluray).Assembly,
            (name, _, _) => name == Library ? NativeLibrary.Load(path) : 0);

    [LibraryImport(Library, EntryPoint = "bd_init")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint Init();

    [LibraryImport(Library, EntryPoint = "bd_open_stream")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int OpenStream(nint bd, nint handle, delegate* unmanaged[Cdecl]<nint, byte*, int, int, int> readBlocks);

    [LibraryImport(Library, EntryPoint = "bd_set_player_setting")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int SetPlayerSetting(nint bd, uint setting, uint value);

    [LibraryImport(Library, EntryPoint = "bd_set_player_setting_str", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int SetPlayerSettingText(nint bd, uint setting, string value);

    [LibraryImport(Library, EntryPoint = "bd_register_argb_overlay_proc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void RegisterArgbOverlayProc(nint bd, nint handle, delegate* unmanaged[Cdecl]<nint, ArgbOverlay*, void> callback, nint buffer);

    [LibraryImport(Library, EntryPoint = "bd_register_overlay_proc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void RegisterOverlayProc(nint bd, nint handle, delegate* unmanaged[Cdecl]<nint, Overlay*, void> callback);

    [LibraryImport(Library, EntryPoint = "bd_play")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int Play(nint bd);

    [LibraryImport(Library, EntryPoint = "bd_menu_call")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int MenuCall(nint bd, long pts);

    [LibraryImport(Library, EntryPoint = "bd_read_ext")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int ReadExt(nint bd, byte* buffer, int length, Event* bdEvent);

    [LibraryImport(Library, EntryPoint = "bd_get_event")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int GetEvent(nint bd, Event* bdEvent);

    [LibraryImport(Library, EntryPoint = "bd_tell_time")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ulong TellTime(nint bd);

    [LibraryImport(Library, EntryPoint = "bd_seek_time")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial long SeekTime(nint bd, ulong time);

    [LibraryImport(Library, EntryPoint = "bd_get_playlist_info")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial TitleInfo* GetPlaylistInfo(nint bd, uint playlist, uint angle);

    [LibraryImport(Library, EntryPoint = "bd_free_title_info")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FreeTitleInfo(TitleInfo* info);

    [LibraryImport(Library, EntryPoint = "bd_user_input")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int UserInput(nint bd, long pts, uint key);

    [LibraryImport(Library, EntryPoint = "bd_set_debug_handler")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void SetDebugHandler(delegate* unmanaged[Cdecl]<byte*, void> handler);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Event
    {
        public uint Type;
        public uint Value;
    }

    /// <summary>The start of BLURAY_TITLE_INFO; the rest isn't needed.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TitleInfo
    {
        public uint Index;
        public uint Playlist;
        public ulong Duration;
        public uint ClipCount;
        public byte AngleCount;
        public uint ChapterCount;
        public uint MarkCount;
        public ClipInfo* Clips;
    }

    /// <summary>The start of BLURAY_CLIP_INFO.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ClipInfo
    {
        public uint PacketCount;
        public byte StillMode;
        public ushort StillTime;
        public byte VideoStreamCount;
        public byte AudioStreamCount;
        public byte SubtitleStreamCount;
        public byte MenuStreamCount;
        public byte SecondaryAudioStreamCount;
        public byte SecondaryVideoStreamCount;
        public byte DolbyVisionStreamCount;
        public StreamInfo* VideoStreams;
        public StreamInfo* AudioStreams;
        public StreamInfo* SubtitleStreams;
    }

    /// <summary>BLURAY_STREAM_INFO.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct StreamInfo
    {
        public byte CodingType;
        public byte Format;
        public byte Rate;
        public byte CharacterCode;
        public fixed byte Language[4];
        public ushort Pid;
        public byte Aspect;
        public byte SubpathId;
        public byte DynamicRangeType;
        public byte ColorSpace;
        public byte CopyRestrictionFlag;
        public byte HdrPlusFlag;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ArgbOverlay
    {
        public long Pts;
        public byte Plane;
        public byte Command;
        public ushort X;
        public ushort Y;
        public ushort Width;
        public ushort Height;
        public ushort Stride;
        public uint* Pixels;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Overlay
    {
        public long Pts;
        public byte Plane;
        public byte Command;
        public byte PaletteUpdate;
        public ushort X;
        public ushort Y;
        public ushort Width;
        public ushort Height;
        public PaletteEntry* Palette;
        public RunLength* Image;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaletteEntry
    {
        public byte Y;
        public byte Cr;
        public byte Cb;
        public byte Opacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RunLength
    {
        public ushort Length;
        public ushort Color;
    }
}
