namespace AiAssistant.Api.Knowledge;

/// <summary>
/// Splits a page of text into overlapping chunks of words.
///
/// Why chunk at all: an embedding captures the meaning of a short passage well, but a whole document
/// blurs into "general IT policy". Small chunks let search find the one paragraph that answers the question.
/// Why overlap: so a sentence cut at a boundary still appears whole in one of the two neighbouring chunks.
/// </summary>
public static class TextChunker
{
    public static IReadOnlyList<string> Chunk(string text, int chunkWords = 160, int overlapWords = 30)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkWords, 10);
        ArgumentOutOfRangeException.ThrowIfNegative(overlapWords);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(overlapWords, chunkWords);

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return [];
        }

        var chunks = new List<string>();
        var step = chunkWords - overlapWords;
        for (var start = 0; start < words.Length; start += step)
        {
            var count = Math.Min(chunkWords, words.Length - start);
            chunks.Add(string.Join(' ', words, start, count));
            if (start + count >= words.Length)
            {
                break;
            }
        }

        return chunks;
    }
}
