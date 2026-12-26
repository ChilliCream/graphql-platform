using System.Text;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Turns the name of an error type into the text that a client sees when the error has no message of its own.
/// </summary>
internal static class DefaultErrorMessage
{
    /// <summary>
    /// Writes the words of a type name as a sentence: <c>ProjectNotFound</c> becomes <c>Project not found.</c>. A word
    /// without a lower-case letter, such as <c>SKU</c>, stays as it is. The <c>I</c> of <c>INameConflict</c> is no word
    /// when the type is an interface.
    /// </summary>
    public static string FromTypeName(string name, bool isInterface)
    {
        var text = new StringBuilder(name.Length + 8);
        var start = isInterface && name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]) ? 1 : 0;
        for (var end = start + 1; end <= name.Length; end++)
        {
            if (end < name.Length && !StartsWord(name, end))
            {
                continue;
            }

            var word = name.Substring(start, end - start).Trim('_');
            start = end;
            if (word.Length == 0)
            {
                continue;
            }

            if (text.Length == 0)
            {
                text.Append(word);
            }
            else
            {
                var first = word.Any(char.IsLower) ? char.ToLowerInvariant(word[0]) : word[0];
                text.Append(' ').Append(first).Append(word, 1, word.Length - 1);
            }
        }
        return text.Length == 0 ? name : text.Append('.').ToString();
    }

    // In 'SKUMissing' the 'M' starts a word and the 'K' does not.
    private static bool StartsWord(string name, int index)
        => name[index] == '_'
        || char.IsUpper(name[index])
            && (!char.IsUpper(name[index - 1]) || index + 1 < name.Length && char.IsLower(name[index + 1]));
}
