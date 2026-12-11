using EngineeringMetrics.Core;

namespace EngineeringMetrics.Tests;

public class PullRequestTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MergedAt = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Review_to_merge_is_null_without_a_review()
    {
        var pullRequest = new PullRequest(1, "dev", CreatedAt, MergedAt, null, 10, 5);

        Assert.Null(pullRequest.ReviewToMerge);
    }

    [Fact]
    public void Review_to_merge_is_merge_minus_first_review()
    {
        var firstReviewAt = CreatedAt.AddHours(1);
        var pullRequest = new PullRequest(1, "dev", CreatedAt, MergedAt, firstReviewAt, 10, 5);

        Assert.Equal(TimeSpan.FromHours(1), pullRequest.ReviewToMerge);
    }

    [Fact]
    public void Review_to_merge_is_null_when_review_is_after_merge()
    {
        var firstReviewAt = MergedAt.AddMinutes(1);
        var pullRequest = new PullRequest(1, "dev", CreatedAt, MergedAt, firstReviewAt, 10, 5);

        Assert.Null(pullRequest.ReviewToMerge);
    }

    [Fact]
    public void Review_to_merge_is_zero_when_review_and_merge_are_equal()
    {
        var pullRequest = new PullRequest(1, "dev", CreatedAt, MergedAt, MergedAt, 10, 5);

        Assert.Equal(TimeSpan.Zero, pullRequest.ReviewToMerge);
    }
}
