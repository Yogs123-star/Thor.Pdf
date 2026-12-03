// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;

namespace Thor.Pdf.Text;

/// <summary>
/// Counts the work done for one page and stops it past the limits of <see cref="PdfOpenOptions"/>, so that a hostile
/// file cannot multiply work through form XObjects or huge content. Also carries cancellation.
/// </summary>
internal sealed class PageBudget
{
    private const int CancellationCheckInterval = 4096;

    private readonly PdfOpenOptions _options;
    private readonly CancellationToken _cancellationToken;
    private long _contentBytes;
    private long _operations;
    private long _glyphs;

    public PageBudget(PdfOpenOptions options, CancellationToken cancellationToken)
    {
        _options = options;
        _cancellationToken = cancellationToken;
    }

    public void CountContentBytes(long count)
    {
        _contentBytes += count;
        if (_contentBytes > _options.MaxPageContentBytes)
        {
            throw new PdfLimitExceededException(string.Create(CultureInfo.InvariantCulture, $"The page content decodes to more than {_options.MaxPageContentBytes} bytes."));
        }
    }

    public void CountOperation()
    {
        if (++_operations % CancellationCheckInterval == 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
        }

        if (_operations > _options.MaxOperationsPerPage)
        {
            throw new PdfLimitExceededException(string.Create(CultureInfo.InvariantCulture, $"The page runs more than {_options.MaxOperationsPerPage} content operators."));
        }
    }

    public void CountGlyph()
    {
        if (++_glyphs > _options.MaxGlyphsPerPage)
        {
            throw new PdfLimitExceededException(string.Create(CultureInfo.InvariantCulture, $"The page draws more than {_options.MaxGlyphsPerPage} glyphs."));
        }
    }
}
