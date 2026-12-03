// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf;

/// <summary>Base type of every error raised by Thor.Pdf.</summary>
public class PdfException : Exception
{
    /// <summary>Creates an exception with a default message.</summary>
    public PdfException()
    {
    }

    /// <summary>Creates an exception with the given message.</summary>
    /// <param name="message">Description of the error.</param>
    public PdfException(string message) : base(message)
    {
    }

    /// <summary>Creates an exception with the given message and cause.</summary>
    /// <param name="message">Description of the error.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public PdfException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Raised when the file does not follow the PDF syntax closely enough to be read.</summary>
public sealed class PdfParseException : PdfException
{
    /// <summary>Creates an exception with a default message.</summary>
    public PdfParseException()
    {
    }

    /// <summary>Creates an exception with the given message.</summary>
    /// <param name="message">Description of the error.</param>
    public PdfParseException(string message) : base(message)
    {
    }

    /// <summary>Creates an exception with the given message and cause.</summary>
    /// <param name="message">Description of the error.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public PdfParseException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Raised when the document is encrypted and Thor.Pdf cannot decrypt it: wrong or missing password, or unsupported encryption.</summary>
public sealed class PdfEncryptedDocumentException : PdfException
{
    /// <summary>Creates an exception with a default message.</summary>
    public PdfEncryptedDocumentException()
    {
    }

    /// <summary>Creates an exception with the given message.</summary>
    /// <param name="message">Description of the error.</param>
    public PdfEncryptedDocumentException(string message) : base(message)
    {
    }

    /// <summary>Creates an exception with the given message and cause.</summary>
    /// <param name="message">Description of the error.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public PdfEncryptedDocumentException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Raised when the document uses a feature that Thor.Pdf does not support yet.</summary>
public sealed class PdfUnsupportedFeatureException : PdfException
{
    /// <summary>Creates an exception with a default message.</summary>
    public PdfUnsupportedFeatureException()
    {
    }

    /// <summary>Creates an exception with the given message.</summary>
    /// <param name="message">Description of the error.</param>
    public PdfUnsupportedFeatureException(string message) : base(message)
    {
    }

    /// <summary>Creates an exception with the given message and cause.</summary>
    /// <param name="message">Description of the error.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public PdfUnsupportedFeatureException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Raised when a document exceeds a safety limit, such as nesting depth or decompressed size.</summary>
public sealed class PdfLimitExceededException : PdfException
{
    /// <summary>Creates an exception with a default message.</summary>
    public PdfLimitExceededException()
    {
    }

    /// <summary>Creates an exception with the given message.</summary>
    /// <param name="message">Description of the error.</param>
    public PdfLimitExceededException(string message) : base(message)
    {
    }

    /// <summary>Creates an exception with the given message and cause.</summary>
    /// <param name="message">Description of the error.</param>
    /// <param name="innerException">The error that caused this one.</param>
    public PdfLimitExceededException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
