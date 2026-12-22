using System.IO;
using DiscUtils.Udf;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// A file inside a Blu-ray disc image (.iso), read through its UDF file system.
/// </summary>
public class BdInfoUdfFileInfo : BDInfo.IO.IFileInfo
{
    private readonly UdfReader _reader;
    private readonly string _innerPath;
    private long? _length;

    /// <summary>
    /// Initializes a new instance of the <see cref="BdInfoUdfFileInfo" /> class.
    /// </summary>
    /// <param name="reader">The UDF reader for the disc image.</param>
    /// <param name="imagePath">The path of the disc image on disk.</param>
    /// <param name="innerPath">The file's path inside the image.</param>
    public BdInfoUdfFileInfo(UdfReader reader, string imagePath, string innerPath)
    {
        _reader = reader;
        _innerPath = innerPath.Trim('\\', '/');
        FullName = Path.Join(imagePath, _innerPath);
    }

    /// <summary>
    /// Gets the name.
    /// </summary>
    public string Name => Path.GetFileName(_innerPath);

    /// <summary>
    /// Gets the full name: the image path followed by the path inside the image.
    /// It is a label only; it can't be opened from disk.
    /// </summary>
    public string FullName { get; }

    /// <summary>
    /// Gets the extension.
    /// </summary>
    public string Extension => Path.GetExtension(_innerPath);

    /// <summary>
    /// Gets the length.
    /// </summary>
    public long Length => _length ??= _reader.GetFileLength(_innerPath);

    /// <summary>
    /// Gets a value indicating whether this is a directory. Always <c>false</c>.
    /// </summary>
    public bool IsDir => false;

    /// <summary>
    /// Opens the file inside the image for reading.
    /// </summary>
    /// <returns>A read-only <see cref="Stream" /> over the file.</returns>
    public Stream OpenRead()
    {
        return _reader.OpenFile(_innerPath, FileMode.Open, FileAccess.Read);
    }

    /// <summary>
    /// Opens the file inside the image as text.
    /// </summary>
    /// <returns>A <see cref="StreamReader" /> for the file's content.</returns>
    public StreamReader OpenText()
    {
        return new StreamReader(OpenRead());
    }
}
