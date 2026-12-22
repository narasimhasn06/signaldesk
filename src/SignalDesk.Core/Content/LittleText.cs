using System.Text;

namespace SignalDesk.Core.Content;

/// <summary>
/// LinkedIn's Posts API reads the commentary as "little text": the characters | { } @ [ ] ( ) &lt; &gt; # \ * _ ~ are
/// markup and must be escaped with a backslash, or the post is cut off at the first one. A # that starts a word stays
/// a real hashtag.
/// </summary>
public static class LittleText
{
    private const string Reserved = "|{}@[]()<>#\\*_~";

    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '#' && IsHashtagStart(text, i)) { sb.Append(c); continue; }
            if (Reserved.Contains(c)) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsHashtagStart(string text, int i) =>
        i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]) && (i == 0 || char.IsWhiteSpace(text[i - 1]));
}
