// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Thor.Pdf.Generators;

/// <summary>Writes C# members whose values the compiler stores as raw data in the assembly image (RVA statics).</summary>
internal sealed class SourceWriter
{
    private const int ValuesPerLine = 24;

    private readonly StringBuilder _builder = new();

    public SourceWriter Line(string text)
    {
        _builder.Append(text).AppendLine();
        return this;
    }

    /// <summary>A <c>ReadOnlySpan&lt;byte&gt;</c> property over a UTF-8 literal. The text must be printable ASCII without quotes or backslashes.</summary>
    public SourceWriter AsciiProperty(string name, string text)
    {
        _builder.Append("    public static global::System.ReadOnlySpan<byte> ").Append(name).Append(" => ")
            .Append('"').Append(text).Append('"').Append("u8;").AppendLine();
        return this;
    }

    /// <summary>A <c>ReadOnlySpan&lt;T&gt;</c> property over an array of constants, which the compiler turns into raw data.</summary>
    public SourceWriter ArrayProperty(string type, string name, IReadOnlyList<int> values)
    {
        _builder.Append("    public static global::System.ReadOnlySpan<").Append(type).Append("> ").Append(name)
            .Append(" => new ").Append(type).Append("[]").AppendLine();
        _builder.Append("    {").AppendLine();
        for (var i = 0; i < values.Count; i += ValuesPerLine)
        {
            _builder.Append("       ");
            for (var j = i; j < values.Count && j < i + ValuesPerLine; j++)
            {
                _builder.Append(' ').Append(values[j].ToString(CultureInfo.InvariantCulture)).Append(',');
            }

            _builder.AppendLine();
        }

        _builder.Append("    };").AppendLine();
        return this;
    }

    public static bool IsSafeAscii(string text)
    {
        foreach (var c in text)
        {
            if (c < 0x21 || c > 0x7E || c == '"' || c == (char)92)
            {
                return false;
            }
        }

        return true;
    }

    public override string ToString() => _builder.ToString();
}
