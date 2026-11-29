namespace PersonalVidIQ.Application.Research;

/// <summary>
/// A deliberately simple "is this comment a question" check: it contains a question mark, or a sentence starts
/// with one of the configured question words (whole words only, so "Whatever" is not "what").
/// It is a heuristic, not language understanding.
/// </summary>
public static class QuestionHeuristic
{
    public static bool IsQuestion(string text, IReadOnlyCollection<string> questionWords)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (text.Contains('?', StringComparison.Ordinal) || text.Contains('？', StringComparison.Ordinal))
        {
            return true;
        }

        var words = new HashSet<string>(questionWords.Select(w => w.Trim()), StringComparer.OrdinalIgnoreCase);
        var atSentenceStart = true;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsLetter(c))
            {
                var start = i;
                while (i < text.Length && (char.IsLetter(text[i]) || text[i] == '\'' || text[i] == '’'))
                {
                    i++;
                }

                if (atSentenceStart && words.Contains(text[start..i]))
                {
                    return true;
                }

                atSentenceStart = false;
                continue;
            }

            if (c is '.' or '!' or '\n' or '\r')
            {
                atSentenceStart = true;
            }

            i++;
        }

        return false;
    }
}
