// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Fonts;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;
using Thor.Pdf.Text;
using Thor.Pdf.Writing;
using Cos = Thor.Pdf.Objects;

namespace Thor.Pdf.Redaction;

/// <summary>
/// Rewrites a content stream without what lies under the redaction areas (ISO 32000-1, 8 and 9). Glyphs are dropped
/// from their strings, which move by as much so that the other glyphs stay in place; subpaths are dropped, and a
/// filled rectangle is cut around the areas; images lose their pixels under the areas, or go whole when they cannot be
/// decoded, as inline images always do; form XObjects are rewritten as copies. Operations that lose nothing are copied
/// byte for byte. Marked content that held what went loses its /ActualText, /Alt and /E.
/// </summary>
internal sealed partial class ContentRedactor
{
    private const int MaxStateDepth = 1024;
    private static readonly ReadOnlyMemory<byte> Newline = "\n"u8.ToArray();

    private readonly RedactionContext _context;
    private readonly int _depth;
    private readonly List<ReadOnlyMemory<byte>> _output = [];
    private readonly Stack<RedactionState> _stack = new();
    private readonly Stack<MarkedSpan> _marked = new();
    private readonly Dictionary<(string Category, string Name), int> _uses = [];
    private byte[] _content = [];
    private RedactionState _state;
    private Matrix _textMatrix = Matrix.Identity;
    private Matrix _lineMatrix = Matrix.Identity;
    private int _skippedSaves;

    public ContentRedactor(RedactionContext context, PdfDictionary resources, RedactionState state, int depth)
    {
        _context = context;
        Resources = new ResourceEditor(context.Document, resources);
        _state = state;
        _depth = depth;
    }

    /// <summary>Whether anything was removed.</summary>
    public bool Changed { get; private set; }

    public ResourceEditor Resources { get; }

    /// <summary>Whether the rewritten content uses the resource <paramref name="name"/> of <paramref name="category"/>.</summary>
    public bool Uses(string category, string name) => _uses.GetValueOrDefault((category, name)) > 0;

    /// <summary>Rewrites <paramref name="content"/>.</summary>
    /// <exception cref="PdfException">A font cannot be read, or a limit of the document's options is passed.</exception>
    public byte[] Run(byte[] content)
    {
        _content = content;
        var reader = new ContentStreamReader(content) { ReportInlineImages = true };
        while (reader.Read())
        {
            var original = content.AsMemory(reader.OperationStart, reader.OperationEnd - reader.OperationStart);
            if (!ApplyPathOperator(reader.Operator, reader.Operands, original))
            {
                FlushPath();
                Apply(reader, original);
            }
        }

        FlushPath();
        var result = new byte[_output.Sum(part => part.Length)];
        var at = 0;
        foreach (var part in _output)
        {
            part.Span.CopyTo(result.AsSpan(at));
            at += part.Length;
        }

        return result;
    }

    private void Apply(ContentStreamReader reader, ReadOnlyMemory<byte> original)
    {
        var o = reader.Operands;
        switch (reader.Operator)
        {
            case "Tj" or "'" or "\"" or "TJ":
                ShowText(reader, original);
                return;
            case "Do" when o.Length > 0 && o[0].Object is Cos.PdfName name:
                DrawXObject(name.Value, original);
                return;
            case "BI":
                // shortcut: an inline image under an area goes whole; they are small, decode them if one ever matters.
                if (_context.Hits(RedactionContext.Bounds(_state.Ctm, 0, 0, 1, 1)))
                {
                    MarkRemoved();
                }
                else
                {
                    Copy(original);
                }

                return;
            case "BMC" or "BDC":
                var tag = reader.Operator == "BDC" && o.Length > 1 ? o[0].Object as Cos.PdfName : null;
                var named = tag is null ? null : o[1].Object as Cos.PdfName;
                if (named is not null)
                {
                    Use("Properties", named.Value);
                }

                _marked.Push(new MarkedSpan(_output.Count, tag, tag is null ? null : o[1].Object as Cos.PdfDictionary, named?.Value));
                Copy(original);
                return;
            case "EMC":
                EndMarkedContent();
                Copy(original);
                return;
            default:
                ApplyState(reader.Operator, o);
                Copy(original);
                return;
        }
    }

    /// <summary>Graphics state, text state and text positioning (ISO 32000-1, 8.4.4, 9.3 and 9.4.2).</summary>
    private void ApplyState(string op, ReadOnlySpan<ContentOperand> o)
    {
        switch (op)
        {
            case "q":
                if (_stack.Count < MaxStateDepth)
                {
                    _stack.Push(_state);
                }
                else
                {
                    _skippedSaves++;
                }

                break;
            case "Q":
                if (_skippedSaves > 0)
                {
                    _skippedSaves--;
                }
                else if (_stack.Count > 0)
                {
                    _state = _stack.Pop();
                }

                break;
            case "cm" when o.Length >= 6:
                _state = _state with { Ctm = MatrixFrom(o).Multiply(_state.Ctm) };
                break;
            case "w":
                _state = _state with { LineWidth = Math.Abs(Number(o, 0)) };
                break;
            case "gs" when o.Length > 0 && o[0].Object is Cos.PdfName stateName:
                ApplyExtGState(stateName.Value);
                break;
            case "Tc":
                _state = _state with { CharSpacing = Number(o, 0) };
                break;
            case "Tw":
                _state = _state with { WordSpacing = Number(o, 0) };
                break;
            case "Tz":
                _state = _state with { HorizontalScaling = Number(o, 0) / 100 };
                break;
            case "TL":
                _state = _state with { Leading = Number(o, 0) };
                break;
            case "Ts":
                _state = _state with { Rise = Number(o, 0) };
                break;
            case "Tf" when o.Length >= 2:
                var fontName = (o[0].Object as Cos.PdfName)?.Value ?? string.Empty;
                var fonts = _context.Document.Resolve(Resources.Original["Font"]) as PdfDictionary;
                _state = _state with { Font = _context.Font(fontName, fonts?[fontName]), FontSize = Number(o, 1) };
                break;
            case "BT":
                _textMatrix = _lineMatrix = Matrix.Identity;
                break;
            case "Td":
                MoveLine(Number(o, 0), Number(o, 1));
                break;
            case "TD":
                _state = _state with { Leading = -Number(o, 1) };
                MoveLine(Number(o, 0), Number(o, 1));
                break;
            case "Tm" when o.Length >= 6:
                _textMatrix = _lineMatrix = MatrixFrom(o);
                break;
            case "T*":
                MoveLine(0, -_state.Leading);
                break;
        }
    }

    private void ApplyExtGState(string name)
    {
        var states = _context.Document.Resolve(Resources.Original["ExtGState"]) as PdfDictionary;
        if (_context.Document.Resolve(states?[name]) is not PdfDictionary state)
        {
            return;
        }

        if (_context.Document.Resolve(state["LW"]) is PdfNumber width)
        {
            _state = _state with { LineWidth = Math.Abs(width.Value) };
        }

        if (_context.Document.Resolve(state["Font"]) is PdfArray { Count: 2 } font && _context.Document.Resolve(font[1]) is PdfNumber size)
        {
            _state = _state with { Font = _context.Font(name, font[0]), FontSize = size.Value };
        }
    }

    private void MoveLine(double tx, double ty)
    {
        _lineMatrix = Matrix.Translation(tx, ty).Multiply(_lineMatrix);
        _textMatrix = _lineMatrix;
    }

    /// <summary>Something under an area was left out: the marked content around it no longer describes what it shows.</summary>
    private void MarkRemoved()
    {
        Changed = true;
        foreach (var span in _marked)
        {
            span.Removed = true;
        }
    }

    private void EndMarkedContent()
    {
        if (!_marked.TryPop(out var span) || !span.Removed || span.Tag is not { } tag)
        {
            return;
        }

        // Replacement text of the redacted content would read it back: the properties keep everything else (/MCID).
        if (span.Properties is { } properties && properties.Entries.Keys.Any(IsReplacementText))
        {
            var kept = properties.Entries.Where(entry => !IsReplacementText(entry.Key))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            _output[span.OutputIndex] = (byte[])[.. PdfObjectWriter.ToBytes(tag), (byte)' ', .. PdfObjectWriter.ToBytes(new Cos.PdfDictionary(kept)), .. " BDC"u8];
        }
        else if (span.PropertiesName is { } name
            && _context.Document.Resolve(Resources.Get("Properties", name)) is PdfDictionary named && named.Keys.Any(IsReplacementText))
        {
            var copy = new PdfDictionary();
            foreach (var (key, value) in named)
            {
                if (!IsReplacementText(key))
                {
                    copy[key] = value;
                }
            }

            var added = Resources.Replace("Properties", name, copy)!;
            _uses[("Properties", name)]--;
            Use("Properties", added);
            _output[span.OutputIndex] = (byte[])[.. PdfObjectWriter.ToBytes(tag), .. Encoding.ASCII.GetBytes(" /" + added + " BDC")];
        }
    }

    private static bool IsReplacementText(string key) => key is "ActualText" or "Alt" or "E";

    private void Use(string category, string name) => _uses[(category, name)] = _uses.GetValueOrDefault((category, name)) + 1;

    private void Copy(ReadOnlyMemory<byte> original)
    {
        _output.Add(original);
        _output.Add(Newline);
    }

    private void Write(string operators)
    {
        _output.Add(Encoding.ASCII.GetBytes(operators));
        _output.Add(Newline);
    }

    private static string Format(double value) => PdfObjectWriter.FormatNumber(new Cos.PdfNumber(value == 0 ? 0 : value, isInteger: true));

    private static Matrix MatrixFrom(ReadOnlySpan<ContentOperand> operands) =>
        new(Number(operands, 0), Number(operands, 1), Number(operands, 2), Number(operands, 3), Number(operands, 4), Number(operands, 5));

    private static double Number(ReadOnlySpan<ContentOperand> operands, int index) =>
        index < operands.Length && operands[index].IsNumber && double.IsFinite(operands[index].Number) ? operands[index].Number : 0;

    /// <summary>An open marked-content sequence: where its operator was written, and its tag and properties when given inline.</summary>
    private sealed class MarkedSpan(int outputIndex, Cos.PdfName? tag, Cos.PdfDictionary? properties, string? propertiesName)
    {
        public int OutputIndex { get; } = outputIndex;

        public Cos.PdfName? Tag { get; } = tag;

        public Cos.PdfDictionary? Properties { get; } = properties;

        /// <summary>The name of the properties in the resources' /Properties, when they are given by name.</summary>
        public string? PropertiesName { get; } = propertiesName;

        public bool Removed { get; set; }
    }
}

/// <summary>The parts of the graphics state redaction needs: placement of glyphs, images and paths.</summary>
internal sealed record RedactionState(
    Matrix Ctm,
    PdfFont? Font,
    double FontSize,
    double CharSpacing,
    double WordSpacing,
    double HorizontalScaling,
    double Leading,
    double Rise,
    double LineWidth)
{
    public static RedactionState Initial { get; } = new(Matrix.Identity, null, 0, 0, 0, 1, 0, 0, 1);
}
