# Contributing to Thor.Pdf

Thank you for helping. Thor.Pdf is in preview, and the most useful contribution right now is a real file it gets
wrong.

## Reporting a problem

Open an issue with the **Bug or wrong output** template, and attach what reproduces it:

- for reading, extraction or search: the PDF file;
- for HTML to PDF: the HTML, with its style sheets, fonts and images, and a screenshot of what you expected;
- for writing: a few lines of code.

If the file is confidential, try to reproduce the problem with a file you can share, or say so in the issue and we
will find a way. Remove personal data before attaching anything: issues are public.

## Proposing a change

1. For anything larger than a small fix, open an issue first, so we can agree on the approach.
2. Fork the repository and create a branch from `main`.
3. Build and test:

   ```
   dotnet build Thor.Pdf.slnx
   dotnet test tests/Thor.Pdf.Tests/Thor.Pdf.Tests.csproj
   ```

4. Add a test for what you change. Test files go in `tests/Thor.Pdf.Tests/Fixtures`; keep them small and make sure
   you are allowed to share them.
5. Open a pull request against `main`. CI builds on Windows, runs the tests and the samples, and checks that the
   library still trims.

## Rules of the code

- The build treats warnings as errors, with the .NET analyzers and the trim and AOT analyzers on. Keep it clean.
- No dependency beyond .NET. The library must stay compatible with Native AOT: no reflection, no dynamic code.
- Write from the PDF specification (ISO 32000) and your own tests. Do not copy code from other PDF libraries, in
  particular iText (AGPL); see [docs/PROVENANCE.md](docs/PROVENANCE.md).
- Every public type and member has an XML doc comment.

By contributing, you agree that your contribution is licensed under the MIT license of the project.
