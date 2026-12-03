// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Thor.Pdf.Generators.Tests;

/// <summary>An additional file given to the generator, tagged or not with the <c>ThorPdfFontData</c> metadata, whose value is <paramref name="Kind"/>.</summary>
internal sealed record DataFile(string Path, string Text, bool Tagged = true, string Kind = "true");

/// <summary>The outcome of one generator run, and of compiling what it generated.</summary>
internal sealed record GeneratorOutcome(GeneratorRunResult Run, ImmutableArray<Diagnostic> CompilationErrors)
{
    public IEnumerable<Diagnostic> FontDataErrors => Run.Diagnostics.Where(d => d.Id == "PDFGEN001");
}

/// <summary>Runs <see cref="FontDataGenerator"/> in memory with the Roslyn driver.</summary>
internal static class GeneratorHarness
{
    public const string GlyphListPath = "/repo/Resources/glyphlist.txt";
    public const string StandardFontsPath = "/repo/Resources/standard14.txt";
    public const string DingbatsPath = "/repo/Resources/zapfdingbats.txt";

    /// <summary>Runs the generator on <paramref name="files"/>, plus a one-entry Zapf Dingbats list unless they hold one.</summary>
    public static GeneratorOutcome Run(params DataFile[] files)
    {
        if (!files.Any(f => f.Path == DingbatsPath))
        {
            files = [.. files, Dingbats("a20;2714")];
        }

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "GeneratorTest",
            references: PlatformReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var texts = files.Select(f => (AdditionalText)new InMemoryText(f.Path, f.Text)).ToImmutableArray();
        var options = new OptionsProvider(files.Where(f => f.Tagged).ToDictionary(f => f.Path, f => f.Kind, StringComparer.Ordinal));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new FontDataGenerator().AsSourceGenerator()], texts, parseOptions, options);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();
        return new GeneratorOutcome(driver.GetRunResult().Results.Single(), errors);
    }

    /// <summary>A glyph list file with the given lines.</summary>
    public static DataFile GlyphList(params string[] lines) => new(GlyphListPath, string.Join('\n', lines));

    /// <summary>A predefined CMap file, tagged <c>ThorPdfFontData="cmap"</c>.</summary>
    public static DataFile CMap(string name, string text) => new("/repo/Resources/CMaps/" + name, text, Kind: "cmap");

    /// <summary>A Zapf Dingbats glyph list file with the given lines.</summary>
    public static DataFile Dingbats(params string[] lines) => new(DingbatsPath, string.Join('\n', lines));

    /// <summary>A metrics file with <paramref name="fontCount"/> fonts, each holding the given glyph lines.</summary>
    public static DataFile StandardFonts(int fontCount = 14, params string[] glyphLines)
    {
        var lines = new List<string> { "# comment" };
        for (var i = 0; i < fontCount; i++)
        {
            lines.Add($"F Font{i} 700 -200 0 -200 1000 900");
            lines.AddRange(glyphLines.Length > 0 ? glyphLines : ["C 65 A 600", "C -1 AE 900"]);
        }

        return new DataFile(StandardFontsPath, string.Join('\n', lines));
    }

    private static IEnumerable<MetadataReference> PlatformReferences() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) == "netstandard.dll")
            .Select(path => MetadataReference.CreateFromFile(path));

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    private sealed class OptionsProvider(Dictionary<string, string> kinds) : AnalyzerConfigOptionsProvider
    {
        private static readonly Options Empty = new([]);

        public override AnalyzerConfigOptions GlobalOptions => Empty;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            kinds.TryGetValue(textFile.Path, out var kind) ? new Options(new() { ["build_metadata.AdditionalFiles.ThorPdfFontData"] = kind }) : Empty;
    }

    private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
