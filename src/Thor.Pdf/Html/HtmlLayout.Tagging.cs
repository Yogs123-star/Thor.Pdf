// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Html;

/// <summary>Tagged PDF for a converted document (ISO 32000-1, 14.7 and 14.8).</summary>
// shortcut: the structure is flat under Document (no L, Table or TR around items and cells), images and SVG drawings
// are not Figure elements with their alt text, and a line keeps its block's tag across inline elements.
internal sealed partial class HtmlLayout
{
    private HtmlElement? _block;

    /// <summary>Whether to write a tagged PDF.</summary>
    public bool Tagged { get; init; }

    /// <summary>The marked content of each page and the structure elements it belongs to.</summary>
    private sealed class Tagging
    {
        private readonly List<(HtmlElement? Block, string Role, List<(int Page, int Mcid)> Content)> _elements = [];
        private readonly Dictionary<HtmlElement, int> _byBlock = [];
        private readonly Dictionary<int, List<int>> _pageMcids = []; // For each page, the element of each MCID.

        public static void Artifact(PdfCanvas canvas, bool begin) => canvas.WriteOperators(begin ? "/Artifact BMC" : "EMC");

        public void Begin(PdfCanvas canvas, int page, HtmlElement? block)
        {
            var role = Role(block);
            int index;
            if (block is null || !_byBlock.TryGetValue(block, out index))
            {
                index = _elements.Count;
                _elements.Add((block, role, []));
                if (block is not null)
                {
                    _byBlock[block] = index;
                }
            }

            if (!_pageMcids.TryGetValue(page, out var mcids))
            {
                _pageMcids[page] = mcids = [];
            }

            var mcid = mcids.Count;
            mcids.Add(index);
            _elements[index].Content.Add((page, mcid));
            canvas.WriteOperators(string.Create(CultureInfo.InvariantCulture, $"/{role} <</MCID {mcid}>> BDC"));
        }

        public static void End(PdfCanvas canvas) => canvas.WriteOperators("EMC");

        private static string Role(HtmlElement? block) => block?.Name switch
        {
            "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => "H" + block.Name[1],
            "li" => "LI",
            "td" => "TD",
            "th" => "TH",
            "caption" => "Caption",
            "blockquote" => "BlockQuote",
            _ => "P",
        };

        public void Write(PdfDocument pdf, string? language)
        {
            var pages = pdf.PageObjectNumbers().Select(n => new PdfReference(n, 0)).ToArray();
            var rootReference = pdf.AddObject(new PdfDictionary());
            var documentReference = pdf.AddObject(new PdfDictionary());
            var references = _elements.Select(_ => pdf.AddObject(new PdfDictionary())).ToArray();
            for (var i = 0; i < _elements.Count; i++)
            {
                var (_, role, content) = _elements[i];
                var kids = new PdfArray(content.Select(c => (PdfObject)new PdfDictionary
                {
                    ["Type"] = new PdfName("MCR"),
                    ["Pg"] = pages[c.Page],
                    ["MCID"] = new PdfNumber(c.Mcid),
                }));
                pdf.SetObject(references[i], new PdfDictionary
                {
                    ["Type"] = new PdfName("StructElem"),
                    ["S"] = new PdfName(role),
                    ["P"] = documentReference,
                    ["Pg"] = pages[content[0].Page],
                    ["K"] = kids,
                });
            }

            pdf.SetObject(documentReference, new PdfDictionary
            {
                ["Type"] = new PdfName("StructElem"),
                ["S"] = new PdfName("Document"),
                ["P"] = rootReference,
                ["K"] = new PdfArray(references),
            });

            var nums = new PdfArray();
            foreach (var (page, mcids) in _pageMcids.OrderBy(p => p.Key))
            {
                nums.Add(new PdfNumber(page));
                nums.Add(new PdfArray(mcids.Select(index => (PdfObject)references[index])));
                ((PdfDictionary)pdf.GetObject(pages[page]))["StructParents"] = new PdfNumber(page);
            }

            pdf.SetObject(rootReference, new PdfDictionary
            {
                ["Type"] = new PdfName("StructTreeRoot"),
                ["K"] = documentReference,
                ["ParentTree"] = pdf.AddObject(new PdfDictionary { ["Nums"] = nums }),
                ["ParentTreeNextKey"] = new PdfNumber(pages.Length),
            });
            pdf.Catalog["StructTreeRoot"] = rootReference;
            pdf.Catalog["MarkInfo"] = new PdfDictionary { ["Marked"] = PdfBoolean.True };
            pdf.Catalog["ViewerPreferences"] = new PdfDictionary { ["DisplayDocTitle"] = PdfBoolean.True };
            if (language is { Length: > 0 })
            {
                pdf.Catalog["Lang"] = new PdfString(language);
            }
        }
    }
}
