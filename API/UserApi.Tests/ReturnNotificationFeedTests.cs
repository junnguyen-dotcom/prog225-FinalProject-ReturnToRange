using UserApi.Api;

namespace UserApi.Tests;

public sealed class ReturnNotificationFeedTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"return-feed-{Guid.NewGuid():N}");
    private readonly string _historyPath;
    private readonly string _readPath;

    public ReturnNotificationFeedTests()
    {
        Directory.CreateDirectory(_directory);
        _historyPath = Path.Combine(_directory, "history.jsonl");
        _readPath = Path.Combine(_directory, "reads.jsonl");
    }

    // Extension: a driver sees their own start and outcome, not another driver's events.
    [Fact]
    public void FeedOnlyShowsEventsForItsDriver()
    {
        var history = new ReturnHistoryLog(_historyPath);
        Guid first = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        history.Start(first, "rover-1", "alice");
        history.Finish(first, "rover-1", "alice", "obstacle", "IR");
        history.Start(other, "rover-1", "bob");
        var feed = new ReturnNotificationFeed(history, _readPath);

        var notifications = feed.GetForDriver("alice", false);

        Assert.Equal(2, notifications.Count);
        Assert.Equal("started", notifications[0].Event);
        Assert.Equal("finished", notifications[1].Event);
        Assert.Equal("obstacle", notifications[1].Outcome);
        Assert.Equal("IR", notifications[1].Detail);
        Assert.All(notifications, notification => Assert.False(notification.IsRead));
        Assert.Single(feed.GetForDriver("bob", false));
        Assert.Empty(feed.GetForDriver("ALICE", false));
    }

    // Extension: marking one event read is persistent, idempotent, and leaves the other unread.
    [Fact]
    public void ReadStatusSurvivesRestartAndFiltersUnread()
    {
        var history = new ReturnHistoryLog(_historyPath);
        Guid id = Guid.NewGuid();
        history.Start(id, "rover-1", "alice");
        history.Finish(id, "rover-1", "alice", "completed", null);
        var feed = new ReturnNotificationFeed(history, _readPath);

        Assert.True(feed.MarkRead("alice", id, "started"));
        Assert.True(feed.MarkRead("alice", id, "started"));

        var restarted = new ReturnNotificationFeed(new ReturnHistoryLog(_historyPath), _readPath);
        Assert.True(restarted.GetForDriver("alice", false)[0].IsRead);
        Assert.Equal("finished", Assert.Single(restarted.GetForDriver("alice", true)).Event);
        Assert.Single(File.ReadAllLines(_readPath));
    }

    // Extension: guessing another driver's event or an invalid event cannot mark anything read.
    [Fact]
    public void CannotMarkAnotherDriversOrMissingEvent()
    {
        var history = new ReturnHistoryLog(_historyPath);
        Guid id = Guid.NewGuid();
        history.Start(id, "rover-1", "alice");
        var feed = new ReturnNotificationFeed(history, _readPath);

        Assert.False(feed.MarkRead("bob", id, "started"));
        Assert.False(feed.MarkRead("alice", id, "finished"));
        Assert.False(feed.MarkRead("alice", id, "invalid"));
        Assert.False(Assert.Single(feed.GetForDriver("alice", true)).IsRead);
        Assert.False(File.Exists(_readPath));
    }

    // Extension: recovery of an interrupted return also appears in the driver's feed.
    [Fact]
    public void RecoveredReturnHasInterruptedNotification()
    {
        var history = new ReturnHistoryLog(_historyPath);
        history.Start(Guid.NewGuid(), "rover-1", "alice");

        var feed = new ReturnNotificationFeed(new ReturnHistoryLog(_historyPath), _readPath);

        Assert.Equal("interrupted", feed.GetForDriver("alice", false)[1].Outcome);
    }

    // The history combines both events and leaves unavailable older information unknown.
    [Fact]
    public void HistoryCombinesOutcomesAndPreservesUnknownOlderFields()
    {
        var history = new ReturnHistoryLog(_historyPath);
        Guid older = Guid.NewGuid();
        Guid recent = Guid.NewGuid();
        history.Start(older, "rover-1", "alice");
        history.Finish(older, "rover-1", "alice", "completed", null);
        history.Start(recent, "rover-1", "bob", "manual");
        Assert.Null(history.GetAll()[0].Outcome);
        history.Finish(recent, "rover-1", "bob", "obstacle", "IR", "manual", 12.5);

        var records = history.GetAll();
        Assert.Equal(2, records.Count);
        Assert.Equal(recent, records[0].ReturnId);
        Assert.Equal("manual", records[0].Reason);
        Assert.Equal(12.5, records[0].DistanceCm);
        Assert.Equal("obstacle", records[0].Outcome);
        Assert.NotNull(records[0].FinishedAt);
        Assert.Null(records[1].Reason);
        Assert.Null(records[1].DistanceCm);
    }

    // Extension: corrupted read receipts must be reported rather than silently discarded.
    [Fact]
    public void InvalidReceiptsFailExplicitly()
    {
        File.WriteAllText(_readPath, "not json");

        Assert.Throws<InvalidDataException>(() =>
            new ReturnNotificationFeed(new ReturnHistoryLog(_historyPath), _readPath));
    }

    // Extension: concurrent repeated requests write only one read receipt.
    [Fact]
    public void ConcurrentReadRequestsAreIdempotent()
    {
        var history = new ReturnHistoryLog(_historyPath);
        Guid id = Guid.NewGuid();
        history.Start(id, "rover-1", "alice");
        var feed = new ReturnNotificationFeed(history, _readPath);

        Parallel.For(0, 20, _ => Assert.True(feed.MarkRead("alice", id, "started")));

        Assert.Single(File.ReadAllLines(_readPath));
    }

    public void Dispose()
    {
        File.Delete(_historyPath);
        File.Delete(_readPath);
        Directory.Delete(_directory);
    }
}
