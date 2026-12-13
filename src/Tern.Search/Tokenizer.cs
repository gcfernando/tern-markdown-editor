using System.Globalization;
using System.Text;

namespace Tern.Search;

/// <summary>One token of a text: where it sits and its folded (lower-case, diacritic-free) form.</summary>
public readonly record struct TextToken(int Start, int Length, string Folded);

/// <summary>
/// Splits text into search tokens the way the index's <c>unicode61</c> tokenizer does (letters and digits make words,
/// case and diacritics are ignored), so matches computed in memory agree with matches computed by SQLite.
/// </summary>
public static class Tokenizer
{
    public static List<TextToken> Tokenize(string text) => Tokenize(text, CancellationToken.None);

    public static List<TextToken> Tokenize(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tokens = new List<TextToken>();
        var start = -1;
        var index = 0;
        var processed = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if ((processed++ & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var isWordChar = Rune.IsLetterOrDigit(rune) || IsCombiningMark(rune);
            if (isWordChar && start < 0)
            {
                start = index;
            }
            else if (!isWordChar && start >= 0)
            {
                tokens.Add(new TextToken(start, index - start, Fold(text.AsSpan(start, index - start))));
                start = -1;
            }

            index += rune.Utf16SequenceLength;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (start >= 0)
        {
            tokens.Add(new TextToken(start, index - start, Fold(text.AsSpan(start, index - start))));
        }

        return tokens;
    }

    public static List<string> Words(string text) => [.. Tokenize(text).Select(t => t.Folded).Where(w => w.Length > 0)];

    public static string Fold(ReadOnlySpan<char> word)
    {
        var ascii = true;
        foreach (var c in word)
        {
            if (c >= 128)
            {
                ascii = false;
                break;
            }
        }

        if (ascii)
        {
            return string.Create(word.Length, word.ToString(), static (span, source) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = char.ToLowerInvariant(source[i]);
                }
            });
        }

        // unicode61 removes diacritics on Latin letters. Folding accents on other
        // scripts here would ask FTS for a different word from the indexed text.
        var composed = word.ToString().Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(composed.Length);
        foreach (var rune in composed.EnumerateRunes())
        {
            if (rune.IsAscii)
            {
                builder.Append(char.ToLowerInvariant((char)rune.Value));
                continue;
            }
            var lower = Rune.ToLowerInvariant(rune).ToString();
            var parts = lower.Normalize(NormalizationForm.FormD);
            if (parts.Length > 1 && parts[0] is >= 'a' and <= 'z'
                && parts.Skip(1).All(c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark))
                builder.Append(parts[0]);
            else builder.Append(lower);
        }

        return builder.ToString();
    }

    private static bool IsCombiningMark(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
}
