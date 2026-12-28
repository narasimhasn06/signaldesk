using System.Text.RegularExpressions;

namespace SignalDesk.Core.Content;

/// <summary>
/// A model sometimes ends a sentence with leftovers in another alphabet: "…on encryption tasks?графі" (28 Dec 2026). They are removed when
/// they are stuck to the text before them. A foreign name standing on its own stays, and so do Hindi and Kannada, which SignalDesk writes in.
/// </summary>
public static partial class StrayLetters
{
    public static string Remove(string text)
    {
        if (text.Length == 0 || !text.Any(c => c > 0x36F)) return text;
        var other = Letters().Count(text);
        // Only leftovers: a text that is really written in that alphabet is left alone.
        return other == 0 || other * 5 > text.Count(char.IsLetter) ? text : Stuck().Replace(text, "");
    }

    private const string Alphabets = @"\p{IsCyrillic}\p{IsArmenian}\p{IsHebrew}\p{IsArabic}\p{IsThai}\p{IsGeorgian}\p{IsHangulJamo}\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}\p{IsHangulSyllables}";

    [GeneratedRegex("[" + Alphabets + "]")]
    private static partial Regex Letters();
    [GeneratedRegex(@"(?<=[A-Za-z0-9.,;:!?)""'’”])[" + Alphabets + "]+")]
    private static partial Regex Stuck();
}
