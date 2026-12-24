using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BDInfo.IO;
using DiscUtils.Udf;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// A folder inside a Blu-ray disc image (.iso), read through its UDF file system.
/// Lets BDInfo scan the disc's playlists without mounting or extracting the image.
/// </summary>
public class BdInfoUdfDirectoryInfo : IDirectoryInfo
{
    // Folders of Blu-ray discs are up to eight levels deep. Those of a damaged image can contain themselves.
    private const int MaxDepth = 8;

    // More than the folders of any Blu-ray disc. If several contain themselves, there are many times more on each level.
    private const int MaxFolders = 1000;

    private readonly UdfReader _reader;
    private readonly string _imagePath;
    private readonly string _innerPath;
    private readonly int _depth;

    // How many more folders to look at, for all folders of the image together.
    private readonly StrongBox<int> _remainingFolders;

    /// <summary>
    /// Initializes a new instance of the <see cref="BdInfoUdfDirectoryInfo" /> class.
    /// </summary>
    /// <param name="reader">The UDF reader for the disc image.</param>
    /// <param name="imagePath">The path of the disc image on disk.</param>
    /// <param name="innerPath">The folder's path inside the image; empty for the root.</param>
    public BdInfoUdfDirectoryInfo(UdfReader reader, string imagePath, string innerPath)
        : this(reader, imagePath, innerPath, 0, new StrongBox<int>(MaxFolders))
    {
    }

    private BdInfoUdfDirectoryInfo(UdfReader reader, string imagePath, string innerPath, int depth, StrongBox<int> remainingFolders)
    {
        _reader = reader;
        _imagePath = imagePath;
        _innerPath = innerPath.Trim('\\', '/');
        _depth = depth;
        _remainingFolders = remainingFolders;
    }

    /// <summary>
    /// Gets the name. For the root this is the image's file name.
    /// </summary>
    public string Name => _innerPath.Length == 0 ? Path.GetFileName(_imagePath) : BdInfoUdfFileInfo.GetName(_innerPath);

    /// <summary>
    /// Gets the full name: the image path followed by the path inside the image.
    /// It is a label only; it can't be opened from disk.
    /// </summary>
    public string FullName => _innerPath.Length == 0 ? _imagePath : Path.Join(_imagePath, _innerPath);

    /// <summary>
    /// Gets the parent folder inside the image, or <c>null</c> for the root.
    /// </summary>
    public IDirectoryInfo? Parent
    {
        get
        {
            if (_innerPath.Length == 0)
            {
                return null;
            }

            return new BdInfoUdfDirectoryInfo(_reader, _imagePath, _innerPath[..^Name.Length], Math.Max(_depth - 1, 0), _remainingFolders);
        }
    }

    private static bool IsHidden(string path) => BdInfoUdfFileInfo.GetName(path).StartsWith('.', StringComparison.Ordinal);

    /// <inheritdoc />
    public IDirectoryInfo[] GetDirectories()
    {
        // The path doesn't tell the depth, since a folder of a damaged image can also be without a name.
        if (_depth >= MaxDepth || _remainingFolders.Value == 0)
        {
            return [];
        }

        var folders = _reader.GetDirectories(_innerPath)
            .Where(d => !IsHidden(d))
            .Take(_remainingFolders.Value)
            .Select(d => new BdInfoUdfDirectoryInfo(_reader, _imagePath, d, _depth + 1, _remainingFolders))
            .ToArray();
        _remainingFolders.Value -= folders.Length;
        return folders;
    }

    /// <inheritdoc />
    public IFileInfo[] GetFiles()
    {
        return ToFileInfos(_reader.GetFiles(_innerPath));
    }

    /// <summary>
    /// Gets the files whose names end a certain way.
    /// </summary>
    /// <param name="searchPattern">The end of the file name, such as <c>.mpls</c>. BDInfo doesn't use wildcards.</param>
    /// <returns>The files.</returns>
    public IFileInfo[] GetFiles(string searchPattern)
    {
        return GetFiles(searchPattern, SearchOption.TopDirectoryOnly);
    }

    /// <summary>
    /// Gets the files whose names end a certain way.
    /// </summary>
    /// <param name="searchPattern">The end of the file name, such as <c>.mpls</c>. BDInfo doesn't use wildcards.</param>
    /// <param name="searchOption">Whether to look in subfolders too.</param>
    /// <returns>The files.</returns>
    public IFileInfo[] GetFiles(string searchPattern, SearchOption searchOption)
    {
        var files = GetFiles().Where(f => f.Name.EndsWith(searchPattern, StringComparison.OrdinalIgnoreCase));
        if (searchOption == SearchOption.AllDirectories)
        {
            files = files.Concat(GetDirectories().SelectMany(d => d.GetFiles(searchPattern, searchOption)));
        }

        return files.ToArray();
    }

    private IFileInfo[] ToFileInfos(string[] paths)
    {
        return paths
            .Where(f => !IsHidden(f))
            .Select(f => (IFileInfo)new BdInfoUdfFileInfo(_reader, _imagePath, f))
            .ToArray();
    }
}
