// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Search;

/// <summary>How a text search matches. The defaults suit a search box: case-insensitive, across line breaks and hyphenation.</summary>
public sealed class PdfSearchOptions
{
    /// <summary>Longest query accepted, in characters.</summary>
    public const int MaxQueryLength = 4096;

    /// <summary>The options used when none are given.</summary>
    public static PdfSearchOptions Default { get; } = new();

    /// <summary>When true, "Invoice" does not match "invoice". Default: false.</summary>
    public bool CaseSensitive { get; init; }

    /// <summary>When true, "ecole" matches "école". Default: false.</summary>
    public bool IgnoreDiacritics { get; init; }

    /// <summary>When true, "art" does not match "party". Ignored for regular expressions, which can use \b. Default: false.</summary>
    public bool WholeWord { get; init; }

    /// <summary>When true, the query is a .NET regular expression. Default: false.</summary>
    public bool UseRegex { get; init; }

    /// <summary>When true, a space in the query also matches a line break. Default: true.</summary>
    public bool MatchAcrossLines { get; init; } = true;

    /// <summary>When true, a word split by a hyphen at the end of a line matches as one word. Default: true.</summary>
    public bool JoinHyphenatedWords { get; init; } = true;

    /// <summary>Longest time one regular expression may run on one page before it is stopped. Default: 2 seconds.</summary>
    public TimeSpan RegexTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Stops the search after this many hits. Null means no limit. Default: null.</summary>
    public int? MaxHits { get; init; }

    /// <summary>The 1-based numbers of the pages to search, in the order to search them. Null means every page.</summary>
    public IReadOnlyCollection<int>? PageNumbers { get; init; }

    /// <summary>Number of characters of surrounding text kept on each side of a hit in <see cref="PdfSearchHit.Context"/>. Default: 40.</summary>
    public int ContextLength { get; init; } = 40;

    /// <summary>
    /// Called for a page that cannot be read; the search then goes on with the next page.
    /// When null, the error is thrown and ends the search. Default: null.
    /// </summary>
    public Action<PdfPageError>? OnPageError { get; init; }

    internal static void Validate(PdfSearchOptions options, int pageCount)
    {
        if (options.RegexTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException("RegexTimeout must be positive.", nameof(options));
        }

        if (options.MaxHits is <= 0)
        {
            throw new ArgumentException("MaxHits must be positive when set.", nameof(options));
        }

        if (options.ContextLength < 0)
        {
            throw new ArgumentException("ContextLength cannot be negative.", nameof(options));
        }

        foreach (var number in options.PageNumbers ?? [])
        {
            if (number < 1 || number > pageCount)
            {
                throw new ArgumentException($"PageNumbers contains {number}; page numbers must be between 1 and {pageCount}.", nameof(options));
            }
        }
    }
}

/// <summary>A page that could not be read during a search.</summary>
/// <param name="PageNumber">The 1-based number of the page.</param>
/// <param name="Exception">The error raised while reading it.</param>
public sealed record PdfPageError(int PageNumber, PdfException Exception);
