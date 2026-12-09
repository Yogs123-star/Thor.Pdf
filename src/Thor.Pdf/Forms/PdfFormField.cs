// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Forms;

/// <summary>
/// A field of a document's form (ISO 32000-1, 12.7.3) that holds a value, with the widgets that show it. Attributes a
/// field takes from its parents (<c>/FT</c>, <c>/Ff</c>, <c>/V</c>, <c>/DA</c>, <c>/Q</c>, <c>/MaxLen</c>) are read
/// through them. Setting a value changes the document's objects as <see cref="PdfDocument.GetObject"/> does, and gives
/// text and choice fields new appearances drawn from it, so that every reader shows the value.
/// </summary>
public sealed class PdfFormField
{
    private const int ReadOnlyFlag = 1;
    private const int RequiredFlag = 1 << 1;
    private const int MultilineFlag = 1 << 12;
    private const int RadioFlag = 1 << 15;
    private const int PushButtonFlag = 1 << 16;
    private const int ComboFlag = 1 << 17;
    private const int EditFlag = 1 << 18;
    private const int MultiSelectFlag = 1 << 21;

    private readonly PdfDocument _document;
    private readonly PdfDictionary _acroForm;
    private readonly List<PdfDictionary> _chain; // The field, then its parents.

    internal PdfFormField(PdfDocument document, PdfDictionary acroForm, List<PdfDictionary> chain, string name, IReadOnlyList<PdfReference> widgets)
    {
        _document = document;
        _acroForm = acroForm;
        _chain = chain;
        Name = name;
        Widgets = widgets;
    }

    /// <summary>The full name: the partial names (<c>/T</c>) of the field and its parents, parents first, joined by dots.</summary>
    public string Name { get; }

    /// <summary>The widget annotations that show the field: the field itself when field and widget are one dictionary.</summary>
    public IReadOnlyList<PdfReference> Widgets { get; }

    /// <summary>What the field is.</summary>
    public PdfFieldKind Kind => (Inherited("FT") as PdfName)?.Value switch
    {
        "Tx" => PdfFieldKind.Text,
        "Btn" => (Flags & PushButtonFlag) != 0 ? PdfFieldKind.PushButton : (Flags & RadioFlag) != 0 ? PdfFieldKind.RadioButton : PdfFieldKind.CheckBox,
        "Ch" => (Flags & ComboFlag) != 0 ? PdfFieldKind.ComboBox : PdfFieldKind.ListBox,
        "Sig" => PdfFieldKind.Signature,
        _ => PdfFieldKind.Unknown,
    };

    /// <summary>
    /// The value (<c>/V</c>): the text of a text or choice field (the export value of a list option), the state of a
    /// check box or radio group (an on state of <see cref="Options"/>, or <c>Off</c>); the first value of a list box
    /// with several selected. Null when the field has none.
    /// </summary>
    public string? Value => Inherited("V") switch
    {
        PdfString text => text.Text,
        PdfName name => name.Value,
        PdfArray { Count: > 0 } values => _document.Resolve(values[0]) is PdfString first ? first.Text : null,
        _ => null,
    };

    /// <summary>
    /// Every value: those of a list box with several selected, in their order; else <see cref="Value"/> alone, or
    /// nothing when it is null.
    /// </summary>
    public IReadOnlyList<string> Values => Inherited("V") switch
    {
        PdfArray values => [.. values.Select(v => _document.Resolve(v)).OfType<PdfString>().Select(s => s.Text)],
        _ => Value is { } one ? [one] : [],
    };

    /// <summary>Whether a list box lets several options be selected (<c>/Ff</c> bit 22).</summary>
    public bool IsMultiSelect => Kind == PdfFieldKind.ListBox && (Flags & MultiSelectFlag) != 0;

    /// <summary>
    /// The values the field can take: the export values of a choice field's options (<c>/Opt</c>), the on states of a
    /// check box's or radio group's widgets (the names of their appearances other than <c>Off</c>), in widget order;
    /// empty for other fields.
    /// </summary>
    public IReadOnlyList<string> Options => Kind switch
    {
        PdfFieldKind.ComboBox or PdfFieldKind.ListBox => [.. ChoiceOptions().Select(option => option.Export)],
        PdfFieldKind.CheckBox or PdfFieldKind.RadioButton => [.. Widgets.SelectMany(OnStates).Distinct()],
        _ => [],
    };

    /// <summary>Whether readers must not let the field be changed (<c>/Ff</c> bit 1). It can still be set here.</summary>
    public bool IsReadOnly => (Flags & ReadOnlyFlag) != 0;

    /// <summary>Whether the field must have a value when the form is submitted (<c>/Ff</c> bit 2).</summary>
    public bool IsRequired => (Flags & RequiredFlag) != 0;

    /// <summary>Whether a text field takes several lines (<c>/Ff</c> bit 13).</summary>
    public bool IsMultiline => Kind == PdfFieldKind.Text && (Flags & MultilineFlag) != 0;

    /// <summary>The most characters a text field takes (<c>/MaxLen</c>); null when unlimited.</summary>
    public int? MaxLength => Inherited("MaxLen") is PdfNumber { Value: >= 0 and <= int.MaxValue } max ? (int)max.Value : null;

    /// <summary>The field's own dictionary, where its value goes.</summary>
    internal PdfDictionary Dictionary => _chain[0];

    internal int Flags => Inherited("Ff") is PdfNumber flags ? (int)(long)flags.Value : 0;

    /// <summary>
    /// Sets the value. A text field takes any text (a single-line one shows line breaks as spaces); a combo box one of
    /// its <see cref="Options"/> unless it may be edited; a list box one of its <see cref="Options"/>; a check box or
    /// radio group one of its <see cref="Options"/> or <c>Off</c>, which turns on the widgets of that state and turns off
    /// the others. Text and choice fields get new appearances, drawn with the font their <c>/DA</c> names in the form's
    /// resources when it shows every character, else with Helvetica, unless <paramref name="font"/> is given.
    /// Everything is checked before anything is changed. Read-only fields are set too: the flag binds readers.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="font">
    /// The font the appearance is drawn with, for characters the form's font cannot show; the field's <c>/DA</c> is
    /// left as it is, for readers that make their own appearance.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The field cannot take <paramref name="value"/>: too long, not an option, not a state; or neither the form's font
    /// nor Helvetica shows a character of it, and no <paramref name="font"/> was given or it cannot show it either.
    /// </exception>
    /// <exception cref="InvalidOperationException">The field is a push button, a signature or of unknown type.</exception>
    public void SetValue(string value, PdfDrawingFont? font = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        switch (Kind)
        {
            case PdfFieldKind.Text:
                if (MaxLength is { } max && value.Length > max)
                {
                    throw new ArgumentException($"The field takes at most {max} characters.", nameof(value));
                }

                Fill(new PdfString(value), value, null, font);
                break;
            case PdfFieldKind.ComboBox:
                var options = ChoiceOptions();
                var match = options.FindIndex(option => option.Export == value);
                if (match < 0 && (Flags & EditFlag) == 0)
                {
                    throw new ArgumentException($"\"{value}\" is not one of the options of {Name}.", nameof(value));
                }

                Fill(new PdfString(value), match < 0 ? value : options[match].Label, null, font);
                break;
            case PdfFieldKind.ListBox:
                var index = ChoiceOptions().FindIndex(option => option.Export == value);
                if (index < 0)
                {
                    throw new ArgumentException($"\"{value}\" is not one of the options of {Name}.", nameof(value));
                }

                Fill(new PdfString(value), value, [index], font);
                break;
            case PdfFieldKind.CheckBox or PdfFieldKind.RadioButton:
                SetState(value);
                break;
            default:
                throw new InvalidOperationException($"A field of kind {Kind} has no value to set.");
        }
    }

    /// <summary>
    /// Selects <paramref name="values"/> in a list box, several only when it <see cref="IsMultiSelect"/>; none clears it.
    /// Its appearance highlights them; see <see cref="SetValue"/> for the font.
    /// </summary>
    /// <param name="values">Options of the list box, each once.</param>
    /// <param name="font">The font the appearance is drawn with; see <see cref="SetValue"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> is null.</exception>
    /// <exception cref="ArgumentException">A value is not an option or is given twice, or several are given to a list that takes one.</exception>
    /// <exception cref="InvalidOperationException">The field is not a list box.</exception>
    public void SetValues(IReadOnlyList<string> values, PdfDrawingFont? font = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (Kind != PdfFieldKind.ListBox)
        {
            throw new InvalidOperationException($"{Name} is not a list box.");
        }

        if (values.Count > 1 && !IsMultiSelect)
        {
            throw new ArgumentException($"{Name} takes one value: it is not a multi-select list.", nameof(values));
        }

        var options = ChoiceOptions();
        var indices = new List<int>();
        foreach (var value in values)
        {
            var index = value is null ? -1 : options.FindIndex(option => option.Export == value);
            if (index < 0 || indices.Contains(index))
            {
                throw new ArgumentException($"\"{value}\" is not one of the options of {Name}, or is given twice.", nameof(values));
            }

            indices.Add(index);
        }

        indices.Sort();
        PdfObject stored = values.Count == 1 ? new PdfString(values[0]) : new PdfArray(values.Select(v => (PdfObject)new PdfString(v)));
        if (values.Count == 0)
        {
            Draw(string.Empty, null, font);
            _chain[0].Remove("V");
            _chain[0].Remove("I");
            return;
        }

        Fill(stored, values[0], indices, font);
    }

    /// <summary>Checks or unchecks a check box: sets it to its first on state, or to <c>Off</c>.</summary>
    /// <param name="value">Whether the box is checked.</param>
    /// <exception cref="InvalidOperationException">The field is not a check box, or has no on state.</exception>
    public void SetChecked(bool value)
    {
        if (Kind != PdfFieldKind.CheckBox)
        {
            throw new InvalidOperationException($"{Name} is not a check box.");
        }

        var options = Options;
        SetState(value ? options.Count > 0 ? options[0] : throw new InvalidOperationException($"{Name} has no on state.") : "Off");
    }

    /// <summary>Takes the field out of its parent's <c>/Kids</c>, or out of the form's <c>/Fields</c>; its widgets stay on their pages.</summary>
    internal void Detach()
    {
        var holder = _chain.Count > 1 ? _document.Resolve(_chain[1]["Kids"]) : _document.Resolve(_acroForm["Fields"]);
        if (holder is PdfArray kids)
        {
            for (var i = kids.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(_document.Resolve(kids[i]), _chain[0]))
                {
                    kids.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>The attribute <paramref name="key"/> of the field or of its nearest parent that has it, resolved.</summary>
    internal PdfObject? Inherited(string key)
    {
        foreach (var dictionary in _chain)
        {
            if (dictionary.ContainsKey(key))
            {
                return _document.Resolve(dictionary[key]);
            }
        }

        return null;
    }

    /// <summary>A choice field's options, as export value and label: an option given as one string is both.</summary>
    internal List<(string Export, string Label)> ChoiceOptions()
    {
        var options = new List<(string, string)>();
        if (Inherited("Opt") is PdfArray items)
        {
            foreach (var item in items.Select(_document.Resolve))
            {
                if (item is PdfString text)
                {
                    options.Add((text.Text, text.Text));
                }
                else if (item is PdfArray { Count: 2 } pair && _document.Resolve(pair[0]) is PdfString export && _document.Resolve(pair[1]) is PdfString label)
                {
                    options.Add((export.Text, label.Text));
                }
            }
        }

        return options;
    }

    private IEnumerable<string> OnStates(PdfReference widget) =>
        _document.Resolve(widget) is PdfDictionary annotation
        && _document.Resolve(annotation["AP"]) is PdfDictionary appearances
        && _document.Resolve(appearances["N"]) is PdfDictionary states
            ? states.Keys.Where(state => state != "Off")
            : [];

    private void SetState(string value)
    {
        if (value != "Off" && !Options.Contains(value))
        {
            throw new ArgumentException($"\"{value}\" is neither Off nor an on state of {Name}.", nameof(value));
        }

        var state = new PdfName(value);
        _chain[0]["V"] = state;
        foreach (var widget in Widgets)
        {
            if (_document.Resolve(widget) is PdfDictionary annotation)
            {
                annotation["AS"] = OnStates(widget).Contains(value) ? state : new PdfName("Off");
            }
        }
    }

    /// <summary>
    /// Gives a text or choice field that has a value new appearances showing it, as <see cref="SetValue"/> would, without
    /// changing the value: for flattening a form whose appearances readers were asked to make.
    /// </summary>
    internal void DrawAppearances()
    {
        if (Value is not { } value)
        {
            return;
        }

        switch (Kind)
        {
            case PdfFieldKind.Text:
                Draw(value, null, null);
                break;
            case PdfFieldKind.ComboBox:
                var options = ChoiceOptions();
                var match = options.FindIndex(option => option.Export == value);
                Draw(match < 0 ? value : options[match].Label, null, null);
                break;
            case PdfFieldKind.ListBox:
                var listed = ChoiceOptions();
                var indices = Values.Select(v => listed.FindIndex(option => option.Export == v)).Where(i => i >= 0).Order().ToList();
                Draw(value, indices.Count == 0 ? null : indices, null);
                break;
        }
    }

    /// <summary>Gives a text or choice field without a value appearances showing it empty: for a field just created.</summary>
    internal void DrawEmpty(PdfDrawingFont? font) => Draw(string.Empty, null, font);

    /// <summary>Draws every widget's appearance showing <paramref name="shown"/>, then sets the value: nothing changes if drawing fails.</summary>
    private void Fill(PdfObject value, string shown, IReadOnlyList<int>? selected, PdfDrawingFont? font)
    {
        Draw(shown, selected, font);
        _chain[0]["V"] = value;
        if (selected is { Count: > 0 })
        {
            _chain[0]["I"] = new PdfArray(selected.Select(index => (PdfObject)new PdfNumber(index)));
        }
        else
        {
            _chain[0].Remove("I");
        }
    }

    /// <summary>Draws every widget's appearance first, then sets them all, so that a failure changes nothing.</summary>
    private void Draw(string shown, IReadOnlyList<int>? selected, PdfDrawingFont? font)
    {
        var appearance = new FieldAppearance(_document, _acroForm, this, font);
        var drawn = Widgets
            .Select(widget => _document.Resolve(widget) as PdfDictionary)
            .OfType<PdfDictionary>()
            .Select(annotation => (Annotation: annotation, Form: appearance.Draw(annotation, shown, selected)))
            .ToList();
        foreach (var (annotation, form) in drawn)
        {
            if (form is not null)
            {
                annotation["AP"] = new PdfDictionary { ["N"] = form };
            }
        }
    }
}
