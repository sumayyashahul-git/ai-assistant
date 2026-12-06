using AiAssistant.Api.Knowledge;

namespace AiAssistant.Api.Tests;

public class TextChunkerTests
{
    private static string Words(int count) => string.Join(' ', Enumerable.Range(1, count).Select(i => $"w{i}"));

    [Fact]
    public void Short_text_becomes_a_single_chunk()
    {
        var chunks = TextChunker.Chunk(Words(50), chunkWords: 160, overlapWords: 30);

        Assert.Single(chunks);
    }

    [Fact]
    public void Long_text_is_split_with_overlap_and_nothing_is_lost()
    {
        var chunks = TextChunker.Chunk(Words(300), chunkWords: 100, overlapWords: 20);

        Assert.Equal(4, chunks.Count);                       // starts at words 1, 81, 161, 241
        Assert.StartsWith("w81 ", chunks[1]);                // next chunk repeats the last 20 words
        Assert.EndsWith("w300", chunks[^1]);                 // the final word is included
        Assert.Contains("w100", chunks[0]);
        Assert.Contains("w100", chunks[1]);                  // overlap region appears in both
    }

    [Fact]
    public void Empty_text_gives_no_chunks() =>
        Assert.Empty(TextChunker.Chunk("   \n  "));
}

public class VectorMathTests
{
    [Fact]
    public void Identical_vectors_have_similarity_one() =>
        Assert.Equal(1f, VectorMath.CosineSimilarity([1f, 2f, 3f], [1f, 2f, 3f]), precision: 5);

    [Fact]
    public void Perpendicular_vectors_have_similarity_zero() =>
        Assert.Equal(0f, VectorMath.CosineSimilarity([1f, 0f], [0f, 1f]), precision: 5);

    [Fact]
    public void Length_does_not_matter_only_direction() =>
        Assert.Equal(1f, VectorMath.CosineSimilarity([1f, 1f], [5f, 5f]), precision: 5);

    [Fact]
    public void Vectors_survive_the_round_trip_to_database_bytes()
    {
        float[] original = [0.25f, -1.5f, 3.125f];

        var restored = VectorMath.FromBytes(VectorMath.ToBytes(original));

        Assert.Equal(original, restored);
    }
}
