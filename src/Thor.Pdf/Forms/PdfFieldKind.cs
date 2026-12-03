// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Forms;

/// <summary>What a form field is (ISO 32000-1, 12.7.4): its <c>/FT</c> and the flags that tell its kinds apart.</summary>
public enum PdfFieldKind
{
    /// <summary>A field whose type is missing or unknown.</summary>
    Unknown,

    /// <summary>A text field (<c>/Tx</c>).</summary>
    Text,

    /// <summary>A check box (<c>/Btn</c> without the radio or push button flag).</summary>
    CheckBox,

    /// <summary>A group of radio buttons (<c>/Btn</c> with the radio flag): one value for all its buttons.</summary>
    RadioButton,

    /// <summary>A push button (<c>/Btn</c> with the push button flag), which has no value.</summary>
    PushButton,

    /// <summary>A combo box (<c>/Ch</c> with the combo flag).</summary>
    ComboBox,

    /// <summary>A list box (<c>/Ch</c> without the combo flag).</summary>
    ListBox,

    /// <summary>A signature field (<c>/Sig</c>).</summary>
    Signature,
}
