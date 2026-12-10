// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Forms;

/// <summary>Adding fields to the pages of a document (ISO 32000-1, 12.7.3, 12.7.4).</summary>
public sealed partial class PdfForm
{
    private const int MultilineFlag = 1 << 12;
    private const int NoToggleToOffFlag = 1 << 14;
    private const int RadioFlag = 1 << 15;
    private const int PushButtonFlag = 1 << 16;
    private const int ComboFlag = 1 << 17;
    private const int EditFlag = 1 << 18;
    private const int MultiSelectFlag = 1 << 21;
    private const string TextAppearance = "/Helv 0 Tf 0 g";

    /// <summary>
    /// Adds a text field to a page: a white box with a black border showing its value in Helvetica, sized to fit (12
    /// points at most; 12 points on several lines). The form is created when the document has none, with Helvetica
    /// (<c>/Helv</c>) and ZapfDingbats (<c>/ZaDb</c>) in its resources. Everything is checked before anything changes. In a
    /// form that also has XFA, readers that use the XFA form do not show the new field.
    /// </summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's full name, that no field of the form has; a dotted name such as <c>client.nom</c> puts the field under its parent fields, made when the form has none.</param>
    /// <param name="rectangle">Where the field is on the page, in default user space.</param>
    /// <param name="value">The value; null for none.</param>
    /// <param name="multiline">Whether the field takes several lines.</param>
    /// <param name="maxLength">The most characters the field takes; null for no limit.</param>
    /// <param name="font">The font the appearance is drawn with, for characters Helvetica cannot show; see <see cref="PdfFormField.SetValue"/>.</param>
    /// <returns>The new field, to fill with another font through <see cref="PdfFormField.SetValue"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range, or <paramref name="maxLength"/> is negative.</exception>
    /// <exception cref="ArgumentException">
    /// The name or one of its dotted parts is empty, or the name is taken (by a field, its parent or its kid); the rectangle is empty or not finite; or the value is too long, or has a
    /// character neither Helvetica nor <paramref name="font"/> shows.
    /// </exception>
    public PdfFormField AddTextField(int pageIndex, string name, PdfRectangle rectangle, string? value = null, bool multiline = false, int? maxLength = null, PdfDrawingFont? font = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength ?? 0, nameof(maxLength));
        var field = Field("Tx", multiline ? MultilineFlag : 0, TextAppearance);
        if (maxLength is { } max)
        {
            field["MaxLen"] = new PdfNumber(max);
        }

        return Create(pageIndex, name, field, [rectangle], created => Fill(created, value, font));
    }

    /// <summary>Adds a check box to a page, its on state <c>Yes</c>; see <see cref="AddTextField"/>.</summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's full name, that no field of the form has; a dotted name such as <c>client.nom</c> puts the field under its parent fields, made when the form has none.</param>
    /// <param name="rectangle">Where the box is on the page.</param>
    /// <param name="isChecked">Whether it is checked.</param>
    /// <returns>The new field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">The name or one of its dotted parts is empty, or the name is taken (by a field, its parent or its kid); or the rectangle is empty or not finite.</exception>
    public PdfFormField AddCheckBox(int pageIndex, string name, PdfRectangle rectangle, bool isChecked = false)
    {
        var field = Field("Btn", 0, "/ZaDb 0 Tf 0 g");
        return Create(pageIndex, name, field, [rectangle], created =>
        {
            SetButtonAppearance(created.Widgets[0], "Yes", round: false, "4");
            created.SetChecked(isChecked);
        });
    }

    /// <summary>
    /// Adds a group of radio buttons to a page, one widget for each button, at most one on; see <see cref="AddTextField"/>.
    /// </summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's full name, that no field of the form has; a dotted name such as <c>client.nom</c> puts the field under its parent fields, made when the form has none.</param>
    /// <param name="buttons">Each button's value (its on state, neither empty nor <c>Off</c>, one per button) and place.</param>
    /// <param name="selected">The value of the button that is on; null for none.</param>
    /// <returns>The new field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="buttons"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">
    /// The name or one of its dotted parts is empty, or the name is taken (by a field, its parent or its kid); there is no button, a value is empty, <c>Off</c>, given twice or has a
    /// character above U+00FF (a name holds bytes); a
    /// rectangle is empty or not finite; or <paramref name="selected"/> is not a button's value.
    /// </exception>
    public PdfFormField AddRadioGroup(int pageIndex, string name, IReadOnlyList<(string Value, PdfRectangle Rectangle)> buttons, string? selected = null)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        var values = buttons.Select(button => button.Value).ToList();
        if (values.Count == 0 || values.Any(value => string.IsNullOrEmpty(value) || value == "Off" || value.Any(c => c > 0xFF)) || values.Distinct().Count() != values.Count)
        {
            throw new ArgumentException("A radio group has buttons, each with its own value, neither empty nor Off, of characters up to U+00FF.", nameof(buttons));
        }

        var field = Field("Btn", RadioFlag | NoToggleToOffFlag, "/ZaDb 0 Tf 0 g");
        return Create(pageIndex, name, field, [.. buttons.Select(button => button.Rectangle)], created =>
        {
            for (var i = 0; i < values.Count; i++)
            {
                SetButtonAppearance(created.Widgets[i], values[i], round: true, "l");
            }

            created.SetValue(selected ?? "Off");
        }, merged: false);
    }

    /// <summary>
    /// Adds a push button to a page: a gray box with a border and <paramref name="caption"/> centred in Helvetica, that
    /// opens <paramref name="uri"/> when clicked, or does nothing when it is null. A push button has no value. See
    /// <see cref="AddTextField"/>.
    /// </summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's full name, that no field of the form has; a dotted name such as <c>client.nom</c> puts the field under its parent fields, made when the form has none.</param>
    /// <param name="rectangle">Where the button is on the page.</param>
    /// <param name="caption">The text on the button, in characters Helvetica shows.</param>
    /// <param name="uri">The web address opened when the button is clicked; null for none.</param>
    /// <returns>The new field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="caption"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">
    /// The name or one of its dotted parts is empty, or the name is taken (by a field, its parent or its kid); the
    /// rectangle is empty or not finite; or the caption has a character Helvetica cannot show.
    /// </exception>
    public PdfFormField AddPushButton(int pageIndex, string name, PdfRectangle rectangle, string caption, string? uri = null) =>
        PushButton(pageIndex, name, rectangle, caption, uri is null ? null : new PdfDictionary
        {
            ["S"] = new PdfName("URI"),
            ["URI"] = new PdfString(System.Text.Encoding.ASCII.GetBytes(uri.Normalize(System.Text.NormalizationForm.FormC).Replace(" ", "%20", StringComparison.Ordinal))),
        });

    /// <summary>
    /// Adds a push button that clears the form when clicked: every field goes back to its default value (ISO 32000-1,
    /// 12.7.5.3); see <see cref="AddPushButton"/>.
    /// </summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's full name, that no field of the form has.</param>
    /// <param name="rectangle">Where the button is on the page.</param>
    /// <param name="caption">The text on the button, in characters Helvetica shows.</param>
    /// <returns>The new field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="caption"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">See <see cref="AddPushButton"/>.</exception>
    public PdfFormField AddResetButton(int pageIndex, string name, PdfRectangle rectangle, string caption) =>
        PushButton(pageIndex, name, rectangle, caption, new PdfDictionary { ["S"] = new PdfName("ResetForm") });

    /// <summary>Adds a combo box (a drop-down list) to a page; see <see cref="AddTextField"/>.</summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's full name, that no field of the form has; a dotted name such as <c>client.nom</c> puts the field under its parent fields, made when the form has none.</param>
    /// <param name="rectangle">Where the field is on the page.</param>
    /// <param name="options">The options, at least one, each its own export value.</param>
    /// <param name="value">The value, one of the options unless the box is editable; null for none.</param>
    /// <param name="editable">Whether readers let any text be typed in.</param>
    /// <param name="font">The font the appearance is drawn with; see <see cref="AddTextField"/>.</param>
    /// <returns>The new field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">
    /// The name or one of its dotted parts is empty, or the name is taken (by a field, its parent or its kid); there is no option, or one is null or given twice; the rectangle is empty
    /// or not finite; or the value is not an option, or an option or the value has a character Helvetica cannot show and
    /// no <paramref name="font"/> shows it.
    /// </exception>
    public PdfFormField AddComboBox(int pageIndex, string name, PdfRectangle rectangle, IReadOnlyList<string> options, string? value = null, bool editable = false, PdfDrawingFont? font = null) =>
        Create(pageIndex, name, Choice(options, ComboFlag | (editable ? EditFlag : 0)), [rectangle], created => Fill(created, value, font));

    /// <summary>Adds a list box to a page, its options listed from the top; see <see cref="AddComboBox"/>.</summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's full name, that no field of the form has; a dotted name such as <c>client.nom</c> puts the field under its parent fields, made when the form has none.</param>
    /// <param name="rectangle">Where the field is on the page.</param>
    /// <param name="options">The options, at least one, each its own export value.</param>
    /// <param name="value">The selected option; null for none.</param>
    /// <param name="font">The font the appearance is drawn with; see <see cref="AddTextField"/>.</param>
    /// <returns>The new field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">See <see cref="AddComboBox"/>.</exception>
    public PdfFormField AddListBox(int pageIndex, string name, PdfRectangle rectangle, IReadOnlyList<string> options, string? value = null, PdfDrawingFont? font = null) =>
        Create(pageIndex, name, Choice(options, 0), [rectangle], created => Fill(created, value, font));

    /// <summary>Adds a list box where several options can be selected (<c>/Ff</c> MultiSelect), <paramref name="values"/> selected.</summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's name; see <see cref="AddTextField"/>.</param>
    /// <param name="rectangle">Where the field is on the page.</param>
    /// <param name="options">The options, at least one, each its own export value.</param>
    /// <param name="values">The selected options, possibly none.</param>
    /// <param name="font">The font the appearance is drawn with; see <see cref="AddTextField"/>.</param>
    /// <returns>The new field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/>, <paramref name="options"/> or <paramref name="values"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">See <see cref="AddComboBox"/>; or a value is not an option, or is given twice.</exception>
    public PdfFormField AddListBox(int pageIndex, string name, PdfRectangle rectangle, IReadOnlyList<string> options, IReadOnlyList<string> values, PdfDrawingFont? font = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        return Create(pageIndex, name, Choice(options, MultiSelectFlag), [rectangle], created => created.SetValues(values, font));
    }

    private static PdfDictionary Field(string type, int flags, string appearance)
    {
        var field = new PdfDictionary { ["FT"] = new PdfName(type), ["DA"] = new PdfString(appearance) };
        if (flags != 0)
        {
            field["Ff"] = new PdfNumber(flags);
        }

        return field;
    }

    private static PdfDictionary Choice(IReadOnlyList<string> options, int flags)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0 || options.Any(option => option is null) || options.Distinct().Count() != options.Count)
        {
            throw new ArgumentException("A choice field has options, none of them null or given twice.", nameof(options));
        }

        var field = Field("Ch", flags, TextAppearance);
        field["Opt"] = new PdfArray(options.Select(option => (PdfObject)new PdfString(option)));
        return field;
    }

    private static void Fill(PdfFormField field, string? value, PdfDrawingFont? font)
    {
        if (value is null)
        {
            field.DrawEmpty(font);
        }
        else
        {
            field.SetValue(value, font);
        }
    }

    private PdfFormField PushButton(int pageIndex, string name, PdfRectangle rectangle, string caption, PdfDictionary? action)
    {
        ArgumentNullException.ThrowIfNull(caption);
        PdfStandardFont.Helvetica.MeasureText(caption, 1); // Throws with the character Helvetica cannot show.
        _document.RequireAllowed(true, "a push button's caption is drawn in Helvetica, a standard font, which is not embedded", nameof(caption));
        return Create(pageIndex, name, Field("Btn", PushButtonFlag, TextAppearance), [rectangle], created =>
        {
            var widget = (PdfDictionary)_document.Resolve(created.Widgets[0]);
            var look = (PdfDictionary)widget["MK"]!;
            look["BG"] = new PdfArray([new PdfNumber(0.85)]);
            look["CA"] = new PdfString(caption);
            widget["H"] = new PdfName("P"); // Drawn pushed in while clicked.
            if (action is not null)
            {
                widget["A"] = action;
            }

            var rect = FieldAppearance.Rectangle(_document, widget)!.Value;
            ButtonAppearance.SetPush(_document, widget, caption, rect.Width, rect.Height);
        });
    }

    private void SetButtonAppearance(PdfReference widget, string onState, bool round, string caption)
    {
        var annotation = (PdfDictionary)_document.Resolve(widget);
        ((PdfDictionary)annotation["MK"]!)["CA"] = new PdfString(caption); // The ZapfDingbats character readers draw.
        var rect = FieldAppearance.Rectangle(_document, annotation)!.Value;
        ButtonAppearance.Set(_document, annotation, onState, round, rect.Width, rect.Height);
    }

    /// <summary>
    /// Makes the widgets of <paramref name="field"/>, lets <paramref name="fill"/> set its value and appearances, then
    /// adds it to the form and its widgets to the page: nothing is reachable from the document until all has worked.
    /// </summary>
    private PdfFormField Create(int pageIndex, string name, PdfDictionary field, IReadOnlyList<PdfRectangle> rectangles, Action<PdfFormField> fill, bool merged = true, bool invisible = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        var parts = name.Split('.');
        if (parts.Any(part => part.Length == 0))
        {
            throw new ArgumentException("A field name is not empty, and each of its dotted parts neither: a dot joins a parent's name to its kid's.", nameof(name));
        }

        var pageNumbers = _document.PageObjectNumbers();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)pageIndex, (uint)pageNumbers.Length, nameof(pageIndex));
        rectangles = [.. rectangles.Select(r => new PdfRectangle(Math.Min(r.Left, r.Right), Math.Min(r.Bottom, r.Top), Math.Max(r.Left, r.Right), Math.Max(r.Bottom, r.Top)))];
        if (!invisible && rectangles.Any(r => !(double.IsFinite(r.Left) && double.IsFinite(r.Bottom) && r.Width is > 0 and < 14400 && r.Height is > 0 and < 14400)))
        {
            throw new ArgumentException("A widget's rectangle has a finite size above 0.", nameof(rectangles));
        }

        var prefixes = Enumerable.Range(1, parts.Length - 1).Select(n => string.Join('.', parts[..n])).ToHashSet(StringComparer.Ordinal);
        if (Fields.Any(existing => existing.Name == name || existing.Name.StartsWith(name + ".", StringComparison.Ordinal) || prefixes.Contains(existing.Name)))
        {
            throw new ArgumentException($"The form already has a field named {name}.", nameof(name));
        }

        var pageReference = new PdfReference(pageNumbers[pageIndex], 0);
        var acroForm = AcroForm ?? new PdfDictionary { ["DA"] = new PdfString(TextAppearance) };
        field["T"] = new PdfString(parts[^1]);
        var fieldReference = _document.AddObject(field);
        List<PdfReference> widgets;
        if (merged)
        {
            AddWidgetEntries(field, pageReference, rectangles[0]);
            if (invisible)
            {
                field["F"] = new PdfNumber(132); // Printed and locked: an empty rectangle that nobody edits.
                field.Remove("MK");
                field.Remove("BS");
            }

            widgets = [fieldReference];
        }
        else
        {
            widgets = [.. rectangles.Select(rectangle =>
            {
                var widget = new PdfDictionary { ["Parent"] = fieldReference };
                AddWidgetEntries(widget, pageReference, rectangle);
                return _document.AddObject(widget);
            })];
            field["Kids"] = new PdfArray(widgets);
        }

        var created = new PdfFormField(_document, acroForm, [field], name, widgets);
        fill(created); // Throws on a bad value, while the field is still unreachable.

        // Everything that reads (and may throw) before the first change to an object the document reaches.
        var pageDictionary = Page(pageNumbers[pageIndex]);
        var annots = _document.Resolve(pageDictionary["Annots"]) as PdfArray;
        _ = _document.Resolve(acroForm["DR"]) is PdfDictionary dr ? _document.Resolve(dr["Font"]) : null;
        _ = _document.Resolve(acroForm["Fields"]);
        if (annots is null)
        {
            pageDictionary["Annots"] = annots = [];
        }

        AttachForm(acroForm);
        AttachField((PdfArray)_document.Resolve(acroForm["Fields"]), parts, field, fieldReference);

        foreach (var widget in widgets)
        {
            annots.Add(widget);
        }

        return created;
    }

    /// <summary>
    /// Lists the field under its parents, <c>client</c> then <c>nom</c> for <c>client.nom</c>: those the form has are
    /// taken, the others made, each a field without a widget that holds its kids.
    /// </summary>
    private void AttachField(PdfArray fields, string[] parts, PdfDictionary field, PdfReference fieldReference)
    {
        var kids = fields;
        PdfReference? parent = null;
        foreach (var part in parts[..^1])
        {
            var found = kids.OfType<PdfReference>().FirstOrDefault(kid =>
                _document.Resolve(kid) is PdfDictionary node && _document.Resolve(node["T"]) is PdfString t && t.Text == part);
            if (found is null)
            {
                var node = new PdfDictionary { ["T"] = new PdfString(part), ["Kids"] = new PdfArray() };
                if (parent is not null)
                {
                    node["Parent"] = parent;
                }

                found = _document.AddObject(node);
                kids.Add(found);
            }

            var dictionary = (PdfDictionary)_document.Resolve(found);
            if (_document.Resolve(dictionary["Kids"]) is not PdfArray next)
            {
                dictionary["Kids"] = next = new PdfArray();
            }

            parent = found;
            kids = next;
        }

        if (parent is not null)
        {
            field["Parent"] = parent;
        }

        kids.Add(fieldReference);
    }

    private static void AddWidgetEntries(PdfDictionary widget, PdfReference page, PdfRectangle r)
    {
        widget["Type"] = new PdfName("Annot");
        widget["Subtype"] = new PdfName("Widget");
        widget["Rect"] = new PdfArray([new PdfNumber(r.Left), new PdfNumber(r.Bottom), new PdfNumber(r.Right), new PdfNumber(r.Top)]);
        widget["F"] = new PdfNumber(4); // Printed.
        widget["P"] = page;
        widget["MK"] = new PdfDictionary { ["BC"] = new PdfArray([new PdfNumber(0)]), ["BG"] = new PdfArray([new PdfNumber(1)]) };
        widget["BS"] = new PdfDictionary { ["W"] = new PdfNumber(1), ["S"] = new PdfName("S") };
    }

    /// <summary>Puts the form in the catalog if it is new, with <c>/Fields</c> and the fonts the created fields name in <c>/DR</c>.</summary>
    private void AttachForm(PdfDictionary acroForm)
    {
        if (AcroForm is null)
        {
            _document.Catalog["AcroForm"] = _document.AddObject(acroForm);
        }

        if (_document.Resolve(acroForm["Fields"]) is not PdfArray)
        {
            acroForm["Fields"] = new PdfArray();
        }

        if (_document.Resolve(acroForm["DR"]) is not PdfDictionary resources)
        {
            acroForm["DR"] = resources = [];
        }

        if (_document.Resolve(resources["Font"]) is not PdfDictionary fonts)
        {
            resources["Font"] = fonts = [];
        }

        if (!fonts.ContainsKey("Helv"))
        {
            fonts["Helv"] = _document.AddObject(StandardFont("Helvetica", winAnsi: true));
        }

        if (!fonts.ContainsKey("ZaDb"))
        {
            fonts["ZaDb"] = _document.AddObject(StandardFont("ZapfDingbats", winAnsi: false));
        }
    }

    private static PdfDictionary StandardFont(string name, bool winAnsi)
    {
        var font = new PdfDictionary { ["Type"] = new PdfName("Font"), ["Subtype"] = new PdfName("Type1"), ["BaseFont"] = new PdfName(name) };
        if (winAnsi)
        {
            font["Encoding"] = new PdfName("WinAnsiEncoding");
        }

        return font;
    }
}
