// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Fonts;
using Thor.Pdf.Geometry;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Text;

/// <summary>
/// Runs the text-related operators of a content stream and records every glyph with its position in user space
/// (ISO 32000-1, 9.4). Graphics that do not affect text are ignored. One instance per page; not thread-safe. Dispose
/// it once the glyphs are laid out, to give their buffer back to the pool.
/// </summary>
/// <summary>An image XObject drawn by a page: its stream, object number (-1 when direct), resource name and matrix.</summary>
internal readonly record struct PlacedImage(PdfStream Image, int Number, string Name, Matrix Ctm);

internal sealed partial class TextInterpreter : IDisposable
{
    private const int MaxStateDepth = 1024;
    private const int MaxWarnings = 100;

    private readonly PdfFileReader _reader;
    private readonly FontCache _fonts;
    private readonly int _maxFormDepth;
    private readonly PageBudget _budget;
    private readonly GlyphBuffer _glyphs = new();
    private readonly List<string> _fontNames = [];
    private readonly Dictionary<PdfFont, int> _fontIndices = [];
    private readonly List<string> _warnings = [];
    private readonly Stack<TextGraphicsState> _stack = new();
    private readonly Stack<MarkedContent> _marked = new();
    private readonly HashSet<int> _activeForms = [];
    private readonly Dictionary<int, byte[]> _formContent = [];
    private readonly List<CharCode> _codes = [];
    private TextGraphicsState _state = TextGraphicsState.Initial(Matrix.Identity);
    private Matrix _textMatrix = Matrix.Identity;
    private Matrix _lineMatrix = Matrix.Identity;
    private int _skippedSaves;
    private int _order;
    private PdfFont? _lastFont;
    private int _lastFontIndex;
    private int _glyphInString;
    private bool _linearReusable;
    private LinearMetrics _linear;

    /// <summary>The image XObjects the content draws, in drawing order, with the matrix each is drawn under.</summary>
    public List<PlacedImage> Images { get; } = [];

    public TextInterpreter(PdfFileReader reader, FontCache fonts, int maxFormDepth, PageBudget budget)
    {
        _reader = reader;
        _fonts = fonts;
        _maxFormDepth = maxFormDepth;
        _budget = budget;
    }

    /// <summary>The glyphs emitted so far, in drawing order. Valid until the interpreter is disposed.</summary>
    public ReadOnlySpan<EmittedGlyph> Glyphs => _glyphs.Items;

    /// <summary>The base names of the fonts the glyphs use, indexed by <see cref="EmittedGlyph.FontIndex"/>.</summary>
    public IReadOnlyList<string> FontNames => _fontNames;

    public IReadOnlyList<string> Warnings => _warnings;

    public void Run(byte[] content, PdfDictionary resources)
    {
        // A content byte draws at most one glyph, outside forms.
        _glyphs.Reserve(content.Length);
        Execute(content, resources, 0);
    }

    public void Dispose() => _glyphs.Dispose();

    private void Execute(byte[] content, PdfDictionary resources, int depth)
    {
        // Each content stream gets its own reader: a form drawn by Do runs while the reader of its caller is in use.
        var reader = new ContentStreamReader(content);
        while (reader.Read())
        {
            _budget.CountOperation();
            var op = reader.Operator;
            var operands = reader.Operands;
            if (!ApplyStateOperator(op, operands) && !ApplyTextOperator(op, operands, reader, resources))
            {
                ApplyResourceOperator(op, operands, resources, depth);
            }
        }
    }

    /// <summary>Graphics state and text state operators (ISO 32000-1, 8.4.4 and 9.3).</summary>
    private bool ApplyStateOperator(string op, ReadOnlySpan<ContentOperand> o)
    {
        switch (op)
        {
            case "q":
                SaveState();
                return true;
            case "Q":
                RestoreState();
                return true;
            case "cm" when o.Length >= 6:
                _state = _state with { Ctm = MatrixFrom(o).Multiply(_state.Ctm) };
                return true;
            case "Tc":
                _state = _state with { CharSpacing = Number(o, 0) };
                return true;
            case "Tw":
                _state = _state with { WordSpacing = Number(o, 0) };
                return true;
            case "Tz":
                _state = _state with { HorizontalScaling = Number(o, 0) / 100 };
                return true;
            case "TL":
                _state = _state with { Leading = Number(o, 0) };
                return true;
            case "Ts":
                _state = _state with { Rise = Number(o, 0) };
                return true;
            default:
                return false;
        }
    }

    /// <summary>Text object, positioning and showing operators (ISO 32000-1, 9.4).</summary>
    private bool ApplyTextOperator(string op, ReadOnlySpan<ContentOperand> o, ContentStreamReader reader, PdfDictionary resources)
    {
        switch (op)
        {
            case "BT":
                _textMatrix = _lineMatrix = Matrix.Identity;
                return true;
            case "Tf" when o.Length >= 2:
                SetFont(o[0].Object as PdfName, Number(o, 1), resources);
                return true;
            case "Td":
                MoveLine(Number(o, 0), Number(o, 1));
                return true;
            case "TD":
                _state = _state with { Leading = -Number(o, 1) };
                MoveLine(Number(o, 0), Number(o, 1));
                return true;
            case "Tm" when o.Length >= 6:
                _textMatrix = _lineMatrix = MatrixFrom(o);
                return true;
            case "T*":
                MoveLine(0, -_state.Leading);
                return true;
            case "Tj":
                if (o.Length > 0)
                {
                    Show(o[^1], reader);
                }

                return true;
            case "'":
                MoveLine(0, -_state.Leading);
                if (o.Length > 0)
                {
                    Show(o[^1], reader);
                }

                return true;
            case "\"" when o.Length >= 3:
                _state = _state with { WordSpacing = Number(o, 0), CharSpacing = Number(o, 1) };
                MoveLine(0, -_state.Leading);
                Show(o[2], reader);
                return true;
            case "TJ":
                if (o.Length > 0 && o[^1].Kind == ContentOperandKind.Array)
                {
                    ShowArray(reader.Items(o[^1]), reader);
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>Operators that use page resources: XObjects, marked content and graphics state dictionaries.</summary>
    private void ApplyResourceOperator(string op, ReadOnlySpan<ContentOperand> o, PdfDictionary resources, int depth)
    {
        switch (op)
        {
            case "Do" when o.Length > 0 && o[0].Object is PdfName name:
                DrawXObject(name.Value, resources, depth);
                break;
            case "BMC":
                _marked.Push(new MarkedContent(null, _glyphs.Count));
                break;
            case "BDC":
                _marked.Push(new MarkedContent(ReadActualText(o.Length > 1 ? o[1].Object : null, resources), _glyphs.Count));
                break;
            case "EMC":
                EndMarkedContent();
                break;
            case "gs" when o.Length > 0 && o[0].Object is PdfName stateName:
                ApplyExtGState(stateName.Value, resources);
                break;
        }
    }

    private void SaveState()
    {
        if (_stack.Count < MaxStateDepth)
        {
            _stack.Push(_state);
        }
        else
        {
            // Too deep: remember the save so that its matching Q does not pop an outer state.
            _skippedSaves++;
        }
    }

    private void RestoreState()
    {
        if (_skippedSaves > 0)
        {
            _skippedSaves--;
        }
        else if (_stack.Count > 0)
        {
            _state = _stack.Pop();
        }
    }

    private void MoveLine(double tx, double ty)
    {
        _lineMatrix = Matrix.Translation(tx, ty).Multiply(_lineMatrix);
        _textMatrix = _lineMatrix;
    }

    private void AddWarning(string warning)
    {
        if (_warnings.Count < MaxWarnings && !_warnings.Contains(warning))
        {
            _warnings.Add(warning);
        }
    }

    private static Matrix MatrixFrom(ReadOnlySpan<ContentOperand> operands) =>
        new(Number(operands, 0), Number(operands, 1), Number(operands, 2), Number(operands, 3), Number(operands, 4), Number(operands, 5));

    private static double Number(ReadOnlySpan<ContentOperand> operands, int index) =>
        index < operands.Length && operands[index].IsNumber && double.IsFinite(operands[index].Number) ? operands[index].Number : 0;
}
