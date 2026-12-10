// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// The computed style of every element of a document (CSS Cascade 4): the default style sheet of HTML, then the
/// document's <c>style</c> elements, then each <c>style</c> attribute; the winner of each property is chosen by
/// origin and importance, then specificity, then order; what is left undeclared is inherited or initial.
/// </summary>
internal sealed class HtmlStyles
{
    // The font size of "medium", 16 CSS pixels.
    private const double MediumFontSize = 12;

    // The user agent style sheet: the rendering section of the HTML Living Standard (15.3), cut to what is read here.
    private const string UserAgentSheet = """
        html, address, blockquote, body, center, dialog, div, figure, figcaption, footer, form, header, hr, legend,
        listing, main, p, plaintext, pre, search, xmp, article, aside, h1, h2, h3, h4, h5, h6, hgroup, nav, section,
        dir, dd, dl, dt, menu, ol, ul, details, summary, fieldset, optgroup { display: block }
        area, base, basefont, datalist, head, link, meta, noembed, noframes, param, rp, script, style, template,
        title { display: none }
        li { display: list-item }
        table { display: table }
        caption { display: table-caption; text-align: center }
        colgroup { display: table-column-group }
        col { display: table-column }
        thead { display: table-header-group }
        tbody { display: table-row-group }
        tfoot { display: table-footer-group }
        tr { display: table-row }
        td, th { display: table-cell; padding: 1px; vertical-align: inherit }
        table { border-spacing: 2px; border-collapse: separate; text-indent: initial }
        thead, tbody, tfoot, tr { vertical-align: middle }
        ol { list-style-type: decimal }
        dir, menu, ul { list-style-type: disc }
        dir dir, dir menu, dir ul, menu dir, menu menu, menu ul, ol dir, ol menu, ol ul, ul dir, ul menu, ul ul { list-style-type: circle }
        dir dir dir, dir dir menu, dir dir ul, dir menu dir, dir menu menu, dir menu ul, dir ol dir, dir ol menu, dir ol ul,
        dir ul dir, dir ul menu, dir ul ul, menu dir dir, menu dir menu, menu dir ul, menu menu dir, menu menu menu,
        menu menu ul, menu ol dir, menu ol menu, menu ol ul, menu ul dir, menu ul menu, menu ul ul, ol dir dir, ol dir menu,
        ol dir ul, ol menu dir, ol menu menu, ol menu ul, ol ol dir, ol ol menu, ol ol ul, ol ul dir, ol ul menu, ol ul ul,
        ul dir dir, ul dir menu, ul dir ul, ul menu dir, ul menu menu, ul menu ul, ul ol dir, ul ol menu, ul ol ul, ul ul dir,
        ul ul menu, ul ul ul { list-style-type: square }
        th { font-weight: bold; text-align: center }
        body { margin: 8px }
        p, blockquote, figure, listing, plaintext, pre, xmp, dl, dir, menu, ol, ul { margin-top: 1em; margin-bottom: 1em }
        dir dir, dir dl, dir menu, dir ol, dir ul, dl dir, dl dl, dl menu, dl ol, dl ul, menu dir, menu dl, menu menu,
        menu ol, menu ul, ol dir, ol dl, ol menu, ol ol, ol ul, ul dir, ul dl, ul menu, ul ol, ul ul { margin-top: 0; margin-bottom: 0 }
        blockquote, figure { margin-left: 40px; margin-right: 40px }
        dd { margin-left: 40px }
        dir, menu, ol, ul { padding-left: 40px }
        h1 { margin-top: 0.67em; margin-bottom: 0.67em; font-size: 2em }
        h2 { margin-top: 0.83em; margin-bottom: 0.83em; font-size: 1.5em }
        h3 { margin-top: 1em; margin-bottom: 1em; font-size: 1.17em }
        h4 { margin-top: 1.33em; margin-bottom: 1.33em; font-size: 1em }
        h5 { margin-top: 1.67em; margin-bottom: 1.67em; font-size: 0.83em }
        h6 { margin-top: 2.33em; margin-bottom: 2.33em; font-size: 0.67em }
        h1, h2, h3, h4, h5, h6, b, strong { font-weight: bold }
        /* Not in the standard: browsers keep a heading on the page of what follows it. */
        h1, h2, h3, h4, h5, h6 { break-after: avoid }
        address, cite, dfn, em, i, var { font-style: italic }
        code, kbd, listing, plaintext, pre, samp, tt, xmp { font-family: monospace }
        listing, plaintext, pre, xmp { white-space: pre }
        u, ins { text-decoration: underline }
        s, strike, del { text-decoration: line-through }
        big { font-size: larger }
        small, sub, sup { font-size: smaller }
        center { text-align: center }
        mark { background-color: yellow; color: black }
        hr { margin: 0.5em auto; border-style: inset; border-width: 1px; color: gray }
        """;

    private static readonly List<CssRule> UserAgentRules = CssParser.ParseStyleSheet(UserAgentSheet);

    // The computed width of a border whose style is none or hidden, boxed once (computed values are never changed).
    private static readonly object ZeroWidth = 0.0;

    // [hidden], dialog:not([open]), the content of a closed details and :link, which the selectors read here cannot write; both weigh as one attribute selector would.
    private static readonly List<CssDeclaration> HiddenDeclarations = CssParser.ParseDeclarations("display: none");
    private static readonly List<CssDeclaration> LinkDeclarations =
        CssParser.ParseDeclarations("color: #0000ee; text-decoration: underline");

    private static readonly CssProperty[] ComputeOrder = ReadComputeOrder();

    // The rare properties at their initial values, which no computation changes: no em, no currentcolor.
    private static readonly object?[] InitialRare =
        [.. Enumerable.Range((int)CssProperties.FirstRare, CssProperties.Count - (int)CssProperties.FirstRare)
            .Select(p => CssProperties.InitialValue((CssProperty)p))];

    private readonly Dictionary<HtmlElement, CssComputedStyle> _styles;

    private HtmlStyles(Dictionary<HtmlElement, CssComputedStyle> styles, CssAtRules atRules)
    {
        _styles = styles;
        AtRules = atRules;
    }

    /// <summary>What the author's <c>@page</c> and <c>@font-face</c> rules declare.</summary>
    public CssAtRules AtRules { get; }

    /// <summary>The computed style of an element of the document.</summary>
    /// <param name="element">The element.</param>
    /// <returns>Its style.</returns>
    public CssComputedStyle this[HtmlElement element] => _styles[element];

    /// <summary>Computes the style of every element.</summary>
    /// <param name="document">The document.</param>
    /// <param name="resources">Where linked and imported style sheets are read from; null to read none.</param>
    /// <returns>The styles.</returns>
    public static HtmlStyles Compute(HtmlDocument document, HtmlResources? resources = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var index = new RuleIndex();
        index.Add(UserAgentRules, author: false);
        var atRules = new CssAtRules();
        List<CssRule> Sheet(string css, string? directory, int depth) =>
            CssParser.ParseStyleSheet(css, atRules, resources is null || depth >= HtmlResources.MaxImportDepth ? null
                : url => resources.ReadStyleSheet(url, directory) is { } sheet ? Sheet(sheet.Text, sheet.Directory, depth + 1) : null,
                directory);

        var elementCount = 1;
        foreach (var element in document.Root.Descendants())
        {
            elementCount++;
            if (!IsCss(element.GetAttribute("type")) || !CssParser.AppliesToPrint(element.GetAttribute("media") ?? string.Empty))
            {
                continue;
            }

            if (element.Name == "style")
            {
                index.Add(Sheet(element.TextContent, null, 0), author: true);
            }
            else if (element.Name == "link" && IsStyleSheetLink(element.GetAttribute("rel")) && resources is not null &&
                resources.ReadStyleSheet(element.GetAttribute("href") ?? string.Empty, null) is { } linked)
            {
                index.Add(Sheet(linked.Text, linked.Directory, 1), author: true);
            }
        }

        var styles = new Dictionary<HtmlElement, CssComputedStyle>(elementCount);
        var rootFontSize = MediumFontSize;
        var cascade = new Cascade();
        var hints = new List<CssDeclaration>(); // filled again for each element: Apply reads it and keeps nothing
        var computed = new object?[CssProperties.Count]; // likewise: ComputeStyle copies it out
        var customs = new Dictionary<HtmlElement, IReadOnlyDictionary<string, string>>();
        IReadOnlyDictionary<string, string> none = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in document.Root.Descendants().Prepend(document.Root))
        {
            // Custom properties inherit: the parent's, overlaid with those this element's rules declare.
            var inherited = element.Parent is { } owner && customs.TryGetValue(owner, out var parentCustoms) ? parentCustoms : none;
            cascade.Reset(inherited);
            if (index.HasCustoms || element.GetAttribute("style")?.Contains("--", StringComparison.Ordinal) == true)
            {
                cascade.Pass = CascadePass.Customs;
                index.Apply(element, cascade);
                if (element.GetAttribute("style") is { } customInline)
                {
                    cascade.Apply(CssParser.ParseDeclarations(customInline), Origin.Inline, 0, int.MaxValue);
                }

                cascade.Pass = CascadePass.Properties;
            }

            if (cascade.Customs.Count > 0)
            {
                customs[element] = cascade.Customs;
            }

            index.Apply(element, cascade);
            // A closed dialog, and what a closed details holds besides its summary, are not shown.
            if (element.GetAttribute("hidden") is not null ||
                (element.Name == "dialog" && element.GetAttribute("open") is null) ||
                (element.Parent is { Name: "details" } details && details.GetAttribute("open") is null && element.Name != "summary"))
            {
                cascade.Apply(HiddenDeclarations, Origin.UserAgent, 1 << 10, int.MaxValue);
            }

            if (element.Name is "a" or "area" && element.GetAttribute("href") is not null)
            {
                cascade.Apply(LinkDeclarations, Origin.UserAgent, (1 << 10) | 1, int.MaxValue);
            }

            hints.Clear();
            HtmlPresentation.Hints(element, hints);
            if (hints.Count > 0)
            {
                cascade.Apply(hints, Origin.Author, 0, int.MinValue);
            }

            if (element.GetAttribute("style") is { } inline)
            {
                cascade.Apply(CssParser.ParseDeclarations(inline), Origin.Inline, 0, int.MaxValue);
            }

            var parent = element.Parent is { } p ? styles[p] : null;
            var style = ComputeStyle(cascade.Values, computed, parent, rootFontSize);
            if (parent is null)
            {
                rootFontSize = style.FontSize;
            }

            styles.Add(element, style);
        }

        return new HtmlStyles(styles, atRules);
    }

    private static readonly char[] Spaces = [' ', '\t', '\n', '\r', '\f'];

    // A persistent or preferred sheet: alternate ones are not applied (HTML 4.6.7.20).
    private static bool IsStyleSheetLink(string? rel)
    {
        var types = CssValues.Lower(rel ?? string.Empty).Split(Spaces, StringSplitOptions.RemoveEmptyEntries);
        return types.Contains("stylesheet") && !types.Contains("alternate");
    }

    private static bool IsCss(string? type) =>
        string.IsNullOrEmpty(type) || string.Equals(type.Trim(), "text/css", StringComparison.OrdinalIgnoreCase);

    private static CssComputedStyle ComputeStyle(object?[] declared, object?[] values, CssComputedStyle? parent, double rootFontSize)
    {
        // Every element's style lives until the layout ends: the rare properties left initial share one array, which
        // spares the collector, and are not computed.
        const int first = (int)CssProperties.FirstRare;
        var initialRare = true;
        for (var i = first; i < declared.Length && initialRare; i++)
        {
            initialRare = declared[i] is null or CssWideKeyword.Initial or CssWideKeyword.Unset;
        }

        foreach (var property in ComputeOrder)
        {
            if (initialRare && property >= CssProperties.FirstRare)
            {
                continue;
            }

            var specified = declared[(int)property];
            var inherits = specified is CssWideKeyword.Inherit ||
                (specified is null or CssWideKeyword.Unset && CssProperties.IsInherited(property));
            if (inherits && parent is not null)
            {
                values[(int)property] = parent[property];
                continue;
            }

            if (specified is null or CssWideKeyword)
            {
                specified = CssProperties.InitialValue(property);
            }

            values[(int)property] = ComputeValue(property, specified, values, parent, rootFontSize);
        }

        return new CssComputedStyle(values[..first], initialRare ? InitialRare : values[first..]);
    }

    private static object? ComputeValue(CssProperty property, object specified, object?[] values, CssComputedStyle? parent, double rootFontSize)
    {
        var parentFontSize = parent?.FontSize ?? MediumFontSize;
        if (property == CssProperty.FontSize)
        {
            return FontSize(specified, parentFontSize, rootFontSize);
        }

        var fontSize = (double)values[(int)CssProperty.FontSize]!;
        switch (property)
        {
            case CssProperty.Color:
                return specified is CssValues.CurrentColor ? parent?.Color ?? PdfColor.Rgb(0, 0, 0) : specified;
            case CssProperty.BackgroundColor or (>= CssProperty.BorderTopColor and <= CssProperty.BorderLeftColor):
                return specified switch
                {
                    CssValues.CurrentColor => values[(int)CssProperty.Color],
                    CssValues.Transparent => null,
                    _ => specified,
                };
            case CssProperty.FontWeight:
                var parentWeight = parent?.FontWeight ?? 400;
                return specified switch
                {
                    "bolder" => parentWeight switch { < 350 => 400, < 550 => 700, < 900 => 900, _ => parentWeight },
                    "lighter" => parentWeight switch { < 100 => parentWeight, < 550 => 100, < 750 => 400, _ => 700 },
                    _ => specified,
                };
            case CssProperty.TextAlign:
                return specified switch { "start" => "left", "end" => "right", _ => specified };
            case CssProperty.LineHeight:
                // shortcut: normal is taken as 1.2, what browsers use for most fonts; the font's own metrics are not read.
                return specified switch
                {
                    "normal" => new CssLength(1.2, CssUnit.Number),
                    CssLength { Unit: CssUnit.Percent } percent => CssLength.Points(CssValues.Clamp(fontSize * percent.Value / 100)),
                    CssLength length => Resolve(length, fontSize, rootFontSize),
                    _ => specified,
                };
            case >= CssProperty.BorderTopWidth and <= CssProperty.BorderLeftWidth:
                var style = values[(int)(property - CssProperty.BorderTopWidth + CssProperty.BorderTopStyle)];
                if (style is "none" or "hidden")
                {
                    return ZeroWidth; // most elements have no border: four boxes each, shared instead
                }

                return specified switch
                {
                    "thin" => 0.75,
                    "medium" => 2.25,
                    "thick" => 3.75,
                    _ => Resolve((CssLength)specified, fontSize, rootFontSize).Value,
                };
            case CssProperty.BorderSpacing:
                var lengths = (CssLength[])specified;
                var resolved = new CssLength[lengths.Length];
                for (var i = 0; i < lengths.Length; i++)
                {
                    resolved[i] = Resolve(lengths[i], fontSize, rootFontSize);
                }

                return resolved;
            default:
                // A length already in absolute units stays the boxed value it was.
                return specified is CssLength { Unit: CssUnit.Em or CssUnit.Rem } l ? Resolve(l, fontSize, rootFontSize) : specified;
        }
    }

    private static double FontSize(object specified, double parent, double root)
    {
        var size = specified switch
        {
            "xx-small" => 9 * 0.75,
            "x-small" => 10 * 0.75,
            "small" => 13 * 0.75,
            "medium" => MediumFontSize,
            "large" => 18 * 0.75,
            "x-large" => 24 * 0.75,
            "xx-large" => 32 * 0.75,
            "xxx-large" => 48 * 0.75,
            "larger" => parent * 1.2,
            "smaller" => parent / 1.2,
            CssLength { Unit: CssUnit.Percent } percent => parent * percent.Value / 100,
            CssLength { Unit: CssUnit.Em } em => parent * em.Value,
            CssLength length => Resolve(length, parent, root).Value,
            _ => parent,
        };

        return CssValues.Clamp(size);
    }

    private static CssLength Resolve(CssLength length, double fontSize, double rootFontSize) => length.Unit switch
    {
        CssUnit.Em => CssLength.Points(CssValues.Clamp(length.Value * fontSize)),
        CssUnit.Rem => CssLength.Points(CssValues.Clamp(length.Value * rootFontSize)),
        _ => length,
    };

    // The font size first, which em and percentages need; then the colour, which currentcolor needs; then the border
    // styles, which the border widths need.
    private static CssProperty[] ReadComputeOrder()
    {
        CssProperty[] first =
        [
            CssProperty.FontSize, CssProperty.Color, CssProperty.BorderTopStyle, CssProperty.BorderRightStyle,
            CssProperty.BorderBottomStyle, CssProperty.BorderLeftStyle,
        ];

        return [.. first, .. Enum.GetValues<CssProperty>().Except(first)];
    }

    private enum Origin
    {
        UserAgent,
        Author,
        Inline,
    }

    private enum CascadePass
    {
        /// <summary>Custom properties only, read first since the other declarations may use them.</summary>
        Customs,

        /// <summary>Every other declaration, <c>var()</c> replaced by the custom properties found.</summary>
        Properties,
    }

    // The winning declaration of each property so far, and its weight: origin and importance, specificity, order.
    // One is reset for each element: the computed style copies what it needs from Values.
    private sealed class Cascade
    {
        private readonly long[] _weight = new long[CssProperties.Count];
        private readonly int[] _ruleOrder = new int[CssProperties.Count];
        private readonly int[] _position = new int[CssProperties.Count];
        private readonly Dictionary<string, (long Weight, int RuleOrder, int Position)> _customWeights = new(StringComparer.Ordinal);
        private Dictionary<string, string>? _customs;
        private IReadOnlyDictionary<string, string> _inherited = new Dictionary<string, string>();

        public object?[] Values { get; } = new object?[CssProperties.Count];

        public CascadePass Pass { get; set; } = CascadePass.Properties;

        /// <summary>The element's custom properties: inherited, overlaid with its own winning declarations.</summary>
        public IReadOnlyDictionary<string, string> Customs => _customs ?? _inherited;

        // Order and position are only compared once a weight is set, which sets them too.
        public void Reset(IReadOnlyDictionary<string, string> inherited)
        {
            Array.Fill(_weight, -1L);
            Array.Clear(Values);
            _customWeights.Clear();
            _customs = null;
            _inherited = inherited;
            Pass = CascadePass.Properties;
        }

        public void Apply(IReadOnlyList<CssDeclaration> declarations, Origin origin, int specificity, int ruleOrder)
        {
            for (var position = 0; position < declarations.Count; position++)
            {
                var declaration = declarations[position];

                // CSS Cascade 4, 6.1: user agent, author, inline normal; then important in the reverse order.
                long tier = declaration.Important
                    ? origin switch { Origin.UserAgent => 5, Origin.Author => 3, _ => 4 }
                    : (long)origin;
                var weight = (tier << 32) | (uint)specificity;
                switch (declaration.Value)
                {
                    case CssCustom custom:
                        if (Pass == CascadePass.Customs)
                        {
                            ApplyCustom(custom, weight, ruleOrder, position);
                        }

                        continue;
                    case CssUnresolved unresolved:
                        // A reference to nothing, or a value invalid once substituted, makes the property unset
                        // (CSS Variables 1, 4.1: invalid at computed-value time), over what earlier rules set.
                        if (Pass == CascadePass.Properties &&
                            ((CssVariables.Substitute(unresolved.Raw, Customs) is { } value ? CssProperties.Expand(unresolved.Name, value) : null)
                                ?? CssProperties.Expand(unresolved.Name, "unset")) is { } longhands)
                        {
                            foreach (var (property, specified) in longhands)
                            {
                                Set((int)property, specified, weight, ruleOrder, position);
                            }
                        }

                        continue;
                }

                if (Pass == CascadePass.Properties)
                {
                    Set((int)declaration.Property, declaration.Value, weight, ruleOrder, position);
                }
            }
        }

        private void Set(int p, object value, long weight, int ruleOrder, int position)
        {
            if (weight > _weight[p] ||
                (weight == _weight[p] && (ruleOrder > _ruleOrder[p] || (ruleOrder == _ruleOrder[p] && position >= _position[p]))))
            {
                _weight[p] = weight;
                _ruleOrder[p] = ruleOrder;
                _position[p] = position;
                Values[p] = value;
            }
        }

        private void ApplyCustom(CssCustom custom, long weight, int ruleOrder, int position)
        {
            if (_customWeights.TryGetValue(custom.Name, out var held) &&
                (weight < held.Weight || (weight == held.Weight && (ruleOrder < held.RuleOrder || (ruleOrder == held.RuleOrder && position < held.Position)))))
            {
                return;
            }

            _customWeights[custom.Name] = (weight, ruleOrder, position);
            _customs ??= new Dictionary<string, string>(_inherited, StringComparer.Ordinal);
            _customs[custom.Name] = custom.Raw;
        }
    }

    // The selectors of every rule, filed by what their subject needs most: an id, else a class, else a type.
    private sealed class RuleIndex
    {
        private readonly Dictionary<string, List<Entry>> _byId = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Entry>> _byClass = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Entry>> _byType = new(StringComparer.Ordinal);
        private readonly List<Entry> _universal = [];
        private int _ruleOrder;

        /// <summary>Whether a rule declares a custom property: only then is the cascade run twice per element.</summary>
        public bool HasCustoms { get; private set; }

        public void Add(List<CssRule> rules, bool author)
        {
            foreach (var rule in rules)
            {
                var order = _ruleOrder++;
                HasCustoms |= rule.Declarations.Any(d => d.Value is CssCustom);
                // Indexed: a foreach over the interface would box an enumerator per rule, every user agent rule each time.
                for (var i = 0; i < rule.Selectors.Count; i++)
                {
                    var selector = rule.Selectors[i];
                    var entry = new Entry(selector, rule, order, author ? Origin.Author : Origin.UserAgent);
                    var subject = selector.Subject;
                    var list = subject.Ids.Length > 0 ? Bucket(_byId, subject.Ids[0])
                        : subject.Classes.Length > 0 ? Bucket(_byClass, subject.Classes[0])
                        : subject.Type is { } type ? Bucket(_byType, type)
                        : _universal;
                    list.Add(entry);
                }
            }
        }

        public void Apply(HtmlElement element, Cascade cascade)
        {
            if (element.GetAttribute("id") is { } id && _byId.TryGetValue(id, out var byId))
            {
                Apply(byId, element, cascade);
            }

            if (element.GetAttribute("class") is { } classes && _byClass.Count > 0)
            {
                // A class written twice is looked up once: its rules must not be applied twice.
                foreach (var name in classes.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal))
                {
                    if (_byClass.TryGetValue(name, out var byClass))
                    {
                        Apply(byClass, element, cascade);
                    }
                }
            }

            if (_byType.TryGetValue(element.Name, out var byType))
            {
                Apply(byType, element, cascade);
            }

            Apply(_universal, element, cascade);
        }

        private static void Apply(List<Entry> entries, HtmlElement element, Cascade cascade)
        {
            foreach (var entry in entries)
            {
                if (entry.Selector.Matches(element))
                {
                    cascade.Apply(entry.Rule.Declarations, entry.Origin, entry.Selector.Specificity, entry.Order);
                }
            }
        }

        private static List<Entry> Bucket(Dictionary<string, List<Entry>> buckets, string key)
        {
            if (!buckets.TryGetValue(key, out var list))
            {
                list = [];
                buckets.Add(key, list);
            }

            return list;
        }

        private readonly record struct Entry(CssSelector Selector, CssRule Rule, int Order, Origin Origin);
    }
}
