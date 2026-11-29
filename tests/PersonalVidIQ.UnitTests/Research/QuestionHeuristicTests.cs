using PersonalVidIQ.Application.Research;

namespace PersonalVidIQ.UnitTests.Research;

public sealed class QuestionHeuristicTests
{
    private static readonly string[] Words = ["how", "what", "why", "is", "can"];

    [Theory]
    [InlineData("How did you edit this?", true)]
    [InlineData("what camera do you use", true)]
    [InlineData("Great video!", false)]
    [InlineData("Whatever happens, keep going", false)]
    [InlineData("Loved it. Why not do more of these", true)]
    [InlineData("this is great", false)]
    [InlineData("", false)]
    public void Flags_questions_by_mark_or_leading_question_word(string text, bool expected) =>
        Assert.Equal(expected, QuestionHeuristic.IsQuestion(text, Words));

    [Fact]
    public void Uses_only_the_words_it_is_given() =>
        Assert.False(QuestionHeuristic.IsQuestion("what camera do you use", ["how"]));
}
