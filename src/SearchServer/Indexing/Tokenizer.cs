namespace SearchServer.Indexing;

/// <summary>
/// Tokenization rules shared by indexing and querying: a token is a maximal run of Latin letters
/// (A-Z, a-z), lower-cased; everything else (digits, punctuation, non-ASCII) separates tokens.
/// Stop words and tokens shorter than <see cref="MinTokenLength"/> are dropped. Thread-safe (stateless).
/// </summary>
public static class Tokenizer
{
    public const int MinTokenLength = 2;

    /// <summary>Sorted (ordinal) so that lookups use binary search.</summary>
    private static readonly string[] _stopWords = CreateStopWords();

    public static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var buffer = new char[text.Length];
        var length = 0;
        foreach (var c in text)
        {
            if (IsLatinLetter(c))
            {
                buffer[length++] = ToLower(c);
                continue;
            }

            AddToken(tokens, buffer, ref length);
        }

        AddToken(tokens, buffer, ref length);
        return tokens;
    }

    /// <summary>True if <paramref name="term"/> (already lower-case) must not be indexed.</summary>
    public static bool IsIgnored(string term)
    {
        return term.Length < MinTokenLength || Array.BinarySearch(_stopWords, term, StringComparer.Ordinal) >= 0;
    }

    public static bool IsLatinLetter(char c)
    {
        return (uint)((c | 0x20) - 'a') <= 'z' - 'a';
    }

    /// <summary>Lower-cases an ASCII letter (only valid when <see cref="IsLatinLetter(char)"/> is true).</summary>
    public static char ToLower(char c)
    {
        return (char)(c | 0x20);
    }

    private static void AddToken(List<string> tokens, char[] buffer, ref int length)
    {
        if (length == 0)
        {
            return;
        }

        var token = new string(buffer, 0, length);
        length = 0;
        if (!IsIgnored(token))
        {
            tokens.Add(token);
        }
    }

    private static string[] CreateStopWords()
    {
        string[] words =
        [
            "a", "about", "above", "after", "again", "against", "all", "am", "an", "and", "any", "are", "as", "at",
            "be", "because", "been", "before", "being", "below", "between", "both", "but", "by", "can", "cannot",
            "could", "did", "do", "does", "doing", "down", "during", "each", "every", "few", "for", "from", "further",
            "had", "has", "have", "having", "he", "her", "here", "hers", "herself", "him", "himself", "his", "how",
            "i", "if", "in", "into", "is", "it", "its", "itself", "just", "may", "me", "meanwhile", "might", "more",
            "most", "much", "must", "my", "myself", "no", "nor", "not", "now", "of", "off", "often", "on", "once",
            "one", "only", "or", "other", "our", "ours", "ourselves", "out", "over", "own", "really", "same", "say",
            "she", "should", "so", "some", "such", "than", "that", "the", "their", "theirs", "them", "themselves",
            "then", "there", "these", "they", "this", "those", "through", "to", "too", "under", "until", "up", "very",
            "was", "we", "were", "what", "when", "where", "which", "while", "who", "whom", "why", "will", "with",
            "without", "would", "you", "your", "yours", "yourself", "yourselves",
        ];
        Array.Sort(words, StringComparer.Ordinal);
        return words;
    }
}
