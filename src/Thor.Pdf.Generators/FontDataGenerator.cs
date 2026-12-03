// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Thor.Pdf.Generators;

/// <summary>
/// Compiles <c>glyphlist.txt</c>, <c>zapfdingbats.txt</c> and <c>standard14.txt</c>, declared as <c>AdditionalFiles</c> with the metadata
/// <c>ThorPdfFontData="true"</c>, into read-only raw data; and the predefined CMaps, tagged <c>ThorPdfFontData="cmap"</c>, into compressed data. The runtime then reads the tables straight from the
/// assembly image: nothing is parsed, and only small caches of strings are allocated on use.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class FontDataGenerator : IIncrementalGenerator
{
    private const string GlyphListFile = "glyphlist.txt";
    private const string StandardFontsFile = "standard14.txt";
    private const string DingbatsFile = "zapfdingbats.txt";
    private const string MetadataKey = "build_metadata.AdditionalFiles.ThorPdfFontData";
    private const int MaxReportedErrors = 20;

    private static readonly DiagnosticDescriptor InvalidData = new(
        "PDFGEN001",
        "Invalid font data",
        "{0}",
        "Thor.Pdf.Generators",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(FilesTagged(context, "true"), Generate);
        context.RegisterSourceOutput(FilesTagged(context, "cmap"), GenerateCMaps);
    }

    /// <summary>The additional files whose <c>ThorPdfFontData</c> metadata is <paramref name="kind"/>.</summary>
    private static IncrementalValueProvider<ImmutableArray<FontDataFile>> FilesTagged(IncrementalGeneratorInitializationContext context, string kind) =>
        context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Where(pair => pair.Right.GetOptions(pair.Left).TryGetValue(MetadataKey, out var value) && string.Equals(value, kind, StringComparison.OrdinalIgnoreCase))
            .Select(static (pair, cancellationToken) =>
                new FontDataFile(Path.GetFileName(pair.Left.Path), pair.Left.Path, pair.Left.GetText(cancellationToken)?.ToString()))
            .Collect();

    /// <summary>Writes the predefined CMaps, when the project declares any: <c>ThorPdfFontData="cmap"</c>.</summary>
    private static void GenerateCMaps(SourceProductionContext context, ImmutableArray<FontDataFile> files)
    {
        if (files.IsEmpty)
        {
            return;
        }

        var errors = new List<GeneratorError>();
        var source = PredefinedCMapSource.Emit(files, errors);
        if (errors.Count > 0)
        {
            Report(context, errors);
            return;
        }

        context.AddSource("PredefinedCMapData.g.cs", SourceText.From(source, Encoding.UTF8));
    }

    private static void Generate(SourceProductionContext context, ImmutableArray<FontDataFile> files)
    {
        var errors = new List<GeneratorError>();
        var glyphListFile = SingleFile(files, GlyphListFile, errors);
        var standardFontsFile = SingleFile(files, StandardFontsFile, errors);
        var dingbatsFile = SingleFile(files, DingbatsFile, errors);
        if (glyphListFile?.Text is null || standardFontsFile?.Text is null || dingbatsFile?.Text is null)
        {
            var missing = new[]
            {
                glyphListFile is null ? GlyphListFile : null,
                dingbatsFile is null ? DingbatsFile : null,
                standardFontsFile is null ? StandardFontsFile : null,
            }.Where(n => n is not null);
            if (missing.Any())
            {
                errors.Add(new GeneratorError(string.Empty, 0, "Missing font data: " + string.Join(", ", missing)
                    + ". Declare each file as <AdditionalFiles Include=\"...\" ThorPdfFontData=\"true\" />."));
            }

            Report(context, errors);
            return;
        }

        var glyphList = GlyphListSource.Parse(glyphListFile.Text, glyphListFile.Path, errors);
        var dingbats = GlyphListSource.Parse(dingbatsFile.Text, dingbatsFile.Path, errors);
        var standardFonts = StandardFontSource.Parse(standardFontsFile.Text, standardFontsFile.Path, errors);
        var glyphListSource = glyphList.Emit("GlyphListData", "Adobe Glyph List", errors);
        var dingbatsSource = dingbats.Emit("ZapfDingbatsData", "ITC Zapf Dingbats Glyph List", errors);
        var standardFontSource = standardFonts.Emit(glyphList.Map, errors);
        if (errors.Count > 0)
        {
            Report(context, errors);
            return;
        }

        context.AddSource("GlyphListData.g.cs", SourceText.From(glyphListSource, Encoding.UTF8));
        context.AddSource("StandardFontData.g.cs", SourceText.From(standardFontSource, Encoding.UTF8));
        context.AddSource("ZapfDingbatsData.g.cs", SourceText.From(dingbatsSource, Encoding.UTF8));
    }

    private static FontDataFile? SingleFile(ImmutableArray<FontDataFile> files, string name, List<GeneratorError> errors)
    {
        var matches = files.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1)
        {
            errors.Add(new GeneratorError(matches[1].Path, 0, "More than one file named " + name + " is tagged as font data."));
        }
        else if (matches.Count == 1 && matches[0].Text is null)
        {
            errors.Add(new GeneratorError(matches[0].Path, 0, "The file could not be read."));
        }

        return matches.Count == 1 ? matches[0] : null;
    }

    private static void Report(SourceProductionContext context, List<GeneratorError> errors)
    {
        foreach (var error in errors.Take(MaxReportedErrors))
        {
            context.ReportDiagnostic(Diagnostic.Create(InvalidData, LocationOf(error), error.Message));
        }

        if (errors.Count > MaxReportedErrors)
        {
            var more = (errors.Count - MaxReportedErrors).ToString(CultureInfo.InvariantCulture);
            context.ReportDiagnostic(Diagnostic.Create(InvalidData, Location.None, "... and " + more + " more font data errors."));
        }
    }

    private static Location LocationOf(GeneratorError error)
    {
        if (error.Path.Length == 0)
        {
            return Location.None;
        }

        var position = new LinePosition(Math.Max(0, error.Line - 1), 0);
        return Location.Create(error.Path, default, new LinePositionSpan(position, position));
    }
}
