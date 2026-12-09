using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Azure.Tests;

public class SyncStateEntityTests
{
    private static readonly SyncState State = new(
        "PROJ-1",
        "42",
        "ABCDEF0123",
        new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero),
        Side.Jira);

    [Fact]
    public void StateSurvivesARoundTripThroughTheEntity()
    {
        var entity = SyncStateEntity.ToEntity("proj", State);

        Assert.Equal(State, SyncStateEntity.ToState(entity));
    }

    [Fact]
    public void EntityIsKeyedByMappingAndJiraKey()
    {
        var entity = SyncStateEntity.ToEntity("proj", State);

        Assert.Equal("proj", entity.PartitionKey);
        Assert.Equal("PROJ-1", entity.RowKey);
        Assert.Equal("42", entity["AdoWorkItemId"]);
    }

    [Fact]
    public void FieldHashesSurviveARoundTripThroughTheEntity()
    {
        var state = State with { FieldHashes = new FieldHashes("T", "D", "S") };

        var entity = SyncStateEntity.ToEntity("proj", state);

        Assert.Equal(state, SyncStateEntity.ToState(entity));
        Assert.Equal("D", entity["DescriptionHash"]);
    }

    [Fact]
    public void ARowWithoutFieldHashesReadsAsStateWithoutThem()
    {
        var entity = SyncStateEntity.ToEntity("proj", State);

        Assert.False(entity.ContainsKey("TitleHash"));
        Assert.Null(SyncStateEntity.ToState(entity).FieldHashes);
    }

    [Fact]
    public void ALeaseIsStoredAndReadBack()
    {
        var until = new DateTimeOffset(2026, 1, 1, 10, 5, 0, TimeSpan.Zero);

        var entity = SyncStateEntity.ToEntity("proj", State, leasedUntil: until);

        Assert.Equal(until, SyncStateEntity.LeasedUntil(entity));
        Assert.Null(SyncStateEntity.LeasedUntil(SyncStateEntity.ToEntity("proj", State)));
    }

    [Fact]
    public void TheLastJiraStatusSurvivesARoundTripThroughTheEntity()
    {
        var state = State with { LastJiraStatus = "On Hold" };

        Assert.Equal(state, SyncStateEntity.ToState(SyncStateEntity.ToEntity("proj", state)));
        Assert.Null(SyncStateEntity.ToState(SyncStateEntity.ToEntity("proj", State)).LastJiraStatus);
    }

    [Fact]
    public void TheSeenTimesSurviveARoundTripThroughTheEntity()
    {
        var state = State with { JiraSeenAt = State.LastChangedAt.AddMinutes(2), AdoSeenAt = State.LastChangedAt.AddMinutes(3) };

        Assert.Equal(state, SyncStateEntity.ToState(SyncStateEntity.ToEntity("proj", state)));
        Assert.Null(SyncStateEntity.ToState(SyncStateEntity.ToEntity("proj", State)).JiraSeenAt);
        Assert.Null(SyncStateEntity.ToState(SyncStateEntity.ToEntity("proj", State)).AdoSeenAt);
    }

    [Fact]
    public void LastWriterIsStoredByItsName()
    {
        var entity = SyncStateEntity.ToEntity("proj", State);

        Assert.Equal("jira", entity["LastWriter"]);
    }
}
