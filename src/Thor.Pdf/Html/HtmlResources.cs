// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using System.Text.RegularExpressions;

namespace Thor.Pdf.Html;

/// <summary>
/// The files a document links to (style sheets), read from a base directory and never from outside it, nor from the
/// network: a URL with a scheme other than <c>file:</c> is not read.
/// </summary>
internal sealed partial class HtmlResources
{
    /// <summary>How deep <c>@import</c> may nest: deeper sheets, and cycles, are not read.</summary>
    public const int MaxImportDepth = 16;

    // So that a sheet importing itself, or many imports of a few files, cannot make the conversion slow.
    private const int MaxReads = 256;

    private const long MaxBytes = 16 << 20;

    // A font for many scripts can be large.
    private const long MaxFontBytes = 32 << 20;

    // All the sheets and fonts of a document together.
    private const long MaxTotalBytes = 128 << 20;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string? _root;
    private int _reads;
    private long _bytes;

    /// <summary>The resources under <paramref name="baseDirectory"/>; none when it is null.</summary>
    /// <exception cref="ArgumentException"><paramref name="baseDirectory"/> is not a valid path.</exception>
    public HtmlResources(string? baseDirectory)
    {
        if (baseDirectory is null)
        {
            return;
        }

        var full = Path.GetFullPath(baseDirectory);
        // A root (C:\ or /) already ends with its separator.
        _root = Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
    }

    /// <summary>
    /// The full path of the file <paramref name="url"/> names, relative to <paramref name="directory"/> (the base
    /// directory when null) or, starting with <c>/</c>, to the base directory; null when it is outside the base
    /// directory, not a local file, or there is no base directory.
    /// </summary>
    public string? Resolve(string url, string? directory)
    {
        if (_root is null)
        {
            return null;
        }

        url = url.Trim();
        var cut = url.IndexOfAny(['?', '#']);
        url = cut >= 0 ? url[..cut] : url;
        string path;
        if (url.Length == 0 || url.StartsWith("//", StringComparison.Ordinal) || url.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        if (url[0] is '/' or '\\')
        {
            path = Path.Combine(_root, Uri.UnescapeDataString(url).TrimStart('/', '\\'));
        }
        else if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile)
            {
                return null;
            }

            path = uri.LocalPath;
        }
        else if (url.IndexOf(':', StringComparison.Ordinal) is var colon and > 1 && !url[..colon].Contains('/', StringComparison.Ordinal))
        {
            return null; // http:, data: and other schemes; a one-letter one is a Windows drive.
        }
        else
        {
            path = Path.Combine(directory ?? _root, Uri.UnescapeDataString(url));
        }

        try
        {
            var full = Path.GetFullPath(path);
            return full.StartsWith(_root, PathComparison) ? full : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>The text of the style sheet <paramref name="url"/> names and its directory; null when it cannot be read.</summary>
    public (string Text, string Directory)? ReadStyleSheet(string url, string? directory) =>
        Read(url, directory, MaxBytes) is var (data, file) ? (DecodeCss(data), file.DirectoryName!) : null;

    /// <summary>The bytes of the font file <paramref name="url"/> names, and its full path; null when it cannot be read.</summary>
    public (byte[] Data, string Path)? ReadFont(string url, string? directory) =>
        Read(url, directory, MaxFontBytes) is var (data, file) ? (data, file.FullName) : null;

    /// <summary>
    /// The bytes of the image <paramref name="url"/> names: a file under the base directory, or a <c>data:</c> URL,
    /// which needs no base directory: in base 64, or percent-encoded text such as an SVG drawing, read as UTF-8; null
    /// when it cannot be read.
    /// </summary>
    public byte[]? ReadImage(string url)
    {
        url = url.Trim();
        if (!url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return Read(url, null, MaxFontBytes) is var (data, _) ? data : null;
        }

        var comma = url.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return null;
        }

        if (!url.AsSpan(5, comma - 5).Trim().EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8.GetBytes(Uri.UnescapeDataString(url[(comma + 1)..]));
        }

        var payload = Uri.UnescapeDataString(url[(comma + 1)..]).Where(c => !char.IsWhiteSpace(c)).ToArray();
        var bytes = new byte[payload.Length * 3 / 4 + 3];
        return Convert.TryFromBase64Chars(payload, bytes, out var written) ? bytes[..written] : null;
    }

    private (byte[] Data, FileInfo File)? Read(string url, string? directory, long maxBytes)
    {
        if (++_reads > MaxReads || Resolve(url, directory) is not { } path)
        {
            return null;
        }

        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > maxBytes || _bytes + file.Length > MaxTotalBytes || PassesALink(file))
            {
                return null;
            }

            _bytes += file.Length;
            return (File.ReadAllBytes(path), file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Whether the file, or a directory between it and the base directory, is a symbolic link or junction, which could lead out of it.</summary>
    private bool PassesALink(FileInfo file)
    {
        for (FileSystemInfo? entry = file; entry is not null && entry.FullName.Length >= _root!.Length; entry = entry is FileInfo f ? f.Directory : ((DirectoryInfo)entry).Parent)
        {
            // LinkTarget, not the reparse point attribute: OneDrive's files on demand are reparse points too.
            if (entry.LinkTarget is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The text of an HTML file: in the encoding of its byte order mark, else of the <c>meta</c> declaring a charset in
    /// its first 1024 bytes, else UTF-8 (HTML 13.2.3).
    /// </summary>
    // shortcut: only UTF-8, UTF-16 and windows-1252 (with its aliases latin1, ascii…) are read; any other label reads as UTF-8.
    public static string DecodeHtml(byte[] data) =>
        Decode(data, MetaCharset().Match(Encoding.Latin1.GetString(data, 0, Math.Min(data.Length, 1024))) is { Success: true } meta
            ? meta.Groups[1].Value : null);

    /// <summary>The text of a CSS file: in the encoding of its byte order mark, else of its <c>@charset</c>, else UTF-8 (CSS Syntax 3, 3.2).</summary>
    public static string DecodeCss(byte[] data)
    {
        var head = Encoding.Latin1.GetString(data, 0, Math.Min(data.Length, 1024));
        string? label = null;
        if (head.StartsWith("@charset \"", StringComparison.Ordinal) && head.IndexOf("\";", 10, StringComparison.Ordinal) is var end and > 10)
        {
            label = head[10..end];
        }

        return Decode(data, label);
    }

    private static string Decode(byte[] data, string? label)
    {
        if (data is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        }

        if (data is [0xFE, 0xFF, ..] or [0xFF, 0xFE, ..])
        {
            return (data[0] == 0xFE ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(data, 2, data.Length - 2);
        }

        // A declared UTF-16 is UTF-8: the declaration could not have been read otherwise.
        return CssValues.Lower(label?.Trim() ?? string.Empty) switch
        {
            "windows-1252" or "cp1252" or "x-cp1252" or "iso-8859-1" or "iso8859-1" or "iso_8859-1" or "latin1" or "l1"
                or "ascii" or "us-ascii" or "ansi_x3.4-1968" or "cp819" or "ibm819" => Windows1252(data),
            _ => Encoding.UTF8.GetString(data),
        };
    }

    private static string Windows1252(byte[] data) =>
        string.Create(data.Length, data, (chars, bytes) =>
        {
            for (var i = 0; i < bytes.Length; i++)
            {
                chars[i] = bytes[i] is >= 0x80 and <= 0x9F ? HtmlEntities.Windows1252Character(bytes[i]) : (char)bytes[i];
            }
        });

    // shortcut: a looser prescan than the standard's (13.2.3.2): the first meta whose attributes name a charset wins.
    [GeneratedRegex("""<meta[\s/][^>]*?charset\s*=\s*["']?\s*([^\s"';>/]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MetaCharset();
}
