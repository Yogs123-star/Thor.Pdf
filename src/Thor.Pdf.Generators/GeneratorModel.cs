// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System;

namespace Thor.Pdf.Generators;

/// <summary>A problem found in a data file, with the 1-based line it was found on (0 when it concerns the whole file).</summary>
internal sealed class GeneratorError
{
    public GeneratorError(string path, int line, string message)
    {
        Path = path;
        Line = line;
        Message = message;
    }

    public string Path { get; }

    public int Line { get; }

    public string Message { get; }
}

/// <summary>A tagged additional file and its text. Value equality keeps the incremental pipeline cacheable.</summary>
internal sealed class FontDataFile : IEquatable<FontDataFile>
{
    public FontDataFile(string name, string path, string? text)
    {
        Name = name;
        Path = path;
        Text = text;
    }

    public string Name { get; }

    public string Path { get; }

    /// <summary>The file content, or null when it could not be read.</summary>
    public string? Text { get; }

    public bool Equals(FontDataFile? other) =>
        other is not null && Name == other.Name && Path == other.Path && Text == other.Text;

    public override bool Equals(object? obj) => Equals(obj as FontDataFile);

    public override int GetHashCode() =>
        (StringComparer.Ordinal.GetHashCode(Path) * 31) + (Text is null ? 0 : StringComparer.Ordinal.GetHashCode(Text));
}
