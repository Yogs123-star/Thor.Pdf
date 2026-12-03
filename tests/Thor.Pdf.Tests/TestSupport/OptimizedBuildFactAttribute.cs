// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using Thor.Pdf.Document;

namespace Thor.Pdf.Tests.TestSupport;

/// <summary>
/// A test that only runs when Thor.Pdf is built with optimizations (Release). Allocation counts in a Debug build
/// differ, since the JIT then skips optimizations such as the expansion of <c>RuntimeHelpers.CreateSpan</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class OptimizedBuildFactAttribute : FactAttribute
{
    public OptimizedBuildFactAttribute()
    {
        if (!IsOptimized)
        {
            Skip = "Only meaningful in an optimized build: run the tests with -c Release.";
        }
    }

    /// <summary>True when the Thor.Pdf assembly was compiled with the JIT optimizer enabled.</summary>
    public static bool IsOptimized { get; } = typeof(PdfDocument).Assembly
        .GetCustomAttributes(typeof(DebuggableAttribute), false)
        .Cast<DebuggableAttribute>()
        .All(attribute => !attribute.IsJITOptimizerDisabled);
}
