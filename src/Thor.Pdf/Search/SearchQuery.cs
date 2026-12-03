// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text.RegularExpressions;

namespace Thor.Pdf.Search;

/// <summary>A validated query, ready to run on normalized page text.</summary>
internal sealed class SearchQuery
{
    private readonly string? _literal;
    private readonly Regex? _regex;

    private SearchQuery(PdfSearchOptions options, SearchNormalizer normalizer, string? literal, Regex? regex)
    {
        Options = options;
        Normalizer = normalizer;
        _literal = literal;
        _regex = regex;
        PageNumbers = options.PageNumbers?.Distinct().ToArray();
    }

    public PdfSearchOptions Options { get; }

    /// <summary>A copy of <see cref="PdfSearchOptions.PageNumbers"/> taken when the search starts, so later changes to the caller's collection do not affect it.</summary>
    public IReadOnlyList<int>? PageNumbers { get; }

    public SearchNormalizer Normalizer { get; }

    /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
    /// <exception cref="ArgumentException">The query is empty, too long, or an invalid regular expression.</exception>
    public static SearchQuery Create(string query, PdfSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        if (query.Length > PdfSearchOptions.MaxQueryLength)
        {
            throw new ArgumentException($"The query is longer than {PdfSearchOptions.MaxQueryLength} characters.", nameof(query));
        }

        var foldCase = !options.CaseSensitive && !options.UseRegex;
        var normalizer = new SearchNormalizer(foldCase, options.IgnoreDiacritics, options.JoinHyphenatedWords, options.MatchAcrossLines);
        var normalized = normalizer.NormalizeQuery(query);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("The query is empty.", nameof(query));
        }

        if (!options.UseRegex)
        {
            return new SearchQuery(options, normalizer, normalized, null);
        }

        var regexOptions = RegexOptions.CultureInvariant | (options.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        try
        {
            return new SearchQuery(options, normalizer, null, new Regex(normalized, regexOptions, options.RegexTimeout));
        }
        catch (RegexParseException ex)
        {
            throw new ArgumentException($"The query is not a valid regular expression: {ex.Message}", nameof(query), ex);
        }
    }

    /// <summary>Finds non-overlapping matches as (start, length) in normalized text.</summary>
    /// <exception cref="RegexMatchTimeoutException">A regular expression ran longer than <see cref="PdfSearchOptions.RegexTimeout"/>.</exception>
    public IEnumerable<(int Start, int Length)> FindMatches(string text)
    {
        if (_regex is not null)
        {
            foreach (Match match in _regex.Matches(text))
            {
                if (match.Length > 0)
                {
                    yield return (match.Index, match.Length);
                }
            }

            yield break;
        }

        var start = 0;
        while (start <= text.Length - _literal!.Length)
        {
            var index = text.IndexOf(_literal, start, StringComparison.Ordinal);
            if (index < 0)
            {
                yield break;
            }

            if (!Options.WholeWord || IsWholeWord(text, index, _literal.Length))
            {
                yield return (index, _literal.Length);
                start = index + _literal.Length;
            }
            else
            {
                start = index + 1;
            }
        }
    }

    private static bool IsWholeWord(string text, int start, int length) =>
        (start == 0 || !IsWordCharacter(text[start - 1])) && (start + length >= text.Length || !IsWordCharacter(text[start + length]));

    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';
}
