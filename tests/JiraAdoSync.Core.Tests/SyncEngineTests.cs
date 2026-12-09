using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;
using JiraAdoSync.Core.Sync;

namespace JiraAdoSync.Core.Tests;

public class SyncEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly AdoCreation Creation = new(
        "sync-ado",
        new Dictionary<string, string> { ["Story"] = "User Story", ["Bug"] = "Bug" });

    private static ProjectMapping Mapping(
        FeatureFlags? features = null,
        IReadOnlyCollection<string>? ignoreJiraStates = null,
        AdoCreation? createInAdo = null) => new()
        {
            Id = "test",
            JiraProject = "PROJ",
            AdoProject = "Project",
            AreaPath = "Project\\Team",
            StatusMap = new Dictionary<string, string>
            {
                ["To Do"] = "New",
                ["In Progress"] = "Active",
                ["Done"] = "Closed",
            },
            IgnoreJiraStates = ignoreJiraStates ?? Array.Empty<string>(),
            CreateInAdo = createInAdo,
            Features = features ?? new FeatureFlags(),
        };

    private static SyncEvent Labelled(SyncEvent evt, string issueType = "Story", params string[] labels) =>
        evt with { Labels = labels.Length == 0 ? ["sync-ado"] : labels, IssueType = issueType };

    private static SyncEvent JiraEvent(
        string title = "Hello",
        string status = "In Progress",
        bool echo = false,
        DateTimeOffset? at = null) =>
        new(Side.Jira, echo, at ?? T0, title, "desc", status, "alice");

    private static SyncEvent AdoEvent(
        string title = "Hello",
        string state = "Active",
        bool echo = false,
        DateTimeOffset? at = null) =>
        new(Side.Ado, echo, at ?? T0, title, "desc", state, "alice");

    private static SyncState StateFrom(SyncDecision.Apply apply, DateTimeOffset changedAt) =>
        new("PROJ-1", "42", apply.Hash, changedAt, Side.Jira);

    [Fact]
    public void ChangeMadeByServiceIdentityIsNeverEchoed()
    {
        var decision = SyncEngine.Decide(JiraEvent(echo: true), state: null, Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.EchoSuppressed), decision);
    }

    [Fact]
    public void NewJiraItemIsAppliedWithJiraStatus()
    {
        var decision = SyncEngine.Decide(JiraEvent(), state: null, Mapping());

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("Hello", apply.Item.Title);
        Assert.Equal("In Progress", apply.Item.JiraStatus);
    }

    [Fact]
    public void AdoStatusIsTranslatedToJiraStatus()
    {
        var decision = SyncEngine.Decide(AdoEvent(state: "Active"), state: null, Mapping());

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("In Progress", apply.Item.JiraStatus);
    }

    [Fact]
    public void UnmappedJiraStatusIsSkipped()
    {
        var decision = SyncEngine.Decide(JiraEvent(status: "Blocked"), state: null, Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.UnmappedStatus), decision);
    }

    [Fact]
    public void UnmappedAdoStateIsSkipped()
    {
        var decision = SyncEngine.Decide(AdoEvent(state: "Removed"), state: null, Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.UnmappedStatus), decision);
    }

    [Fact]
    public void SameContentAsLastSyncIsNotWrittenAgain()
    {
        var first = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(), state: null, Mapping()));

        var decision = SyncEngine.Decide(
            JiraEvent(at: T0.AddMinutes(5)),
            StateFrom(first, T0),
            Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = T0.AddMinutes(5) }, decision);
    }

    [Fact]
    public void RoundTripFromAdoWithSameContentIsNoChange()
    {
        // Jira change is applied to ADO. The ADO side then reports the same content back.
        var fromJira = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(title: "X", status: "In Progress"), state: null, Mapping()));

        var decision = SyncEngine.Decide(
            AdoEvent(title: "X", state: "Active", at: T0.AddSeconds(3)),
            StateFrom(fromJira, T0),
            Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = T0.AddSeconds(3) }, decision);
    }

    [Fact]
    public void StaleEventIsSkippedUnderLastWriteWins()
    {
        var state = new SyncState("PROJ-1", "42", "other-hash", T0.AddHours(1), Side.Ado);

        var decision = SyncEngine.Decide(JiraEvent(title: "Older", at: T0), state, Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.StaleEvent), decision);
    }

    [Fact]
    public void NewerEventIsAppliedOverExistingState()
    {
        var state = new SyncState("PROJ-1", "42", "other-hash", T0, Side.Ado);

        var decision = SyncEngine.Decide(
            JiraEvent(title: "Newer", at: T0.AddHours(1)),
            state,
            Mapping());

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("Newer", apply.Item.Title);
    }

    [Fact]
    public void DisabledTitleFeatureIgnoresTitleChanges()
    {
        var mapping = Mapping(new FeatureFlags(Title: false));
        var first = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(title: "A"), state: null, mapping));

        var decision = SyncEngine.Decide(
            JiraEvent(title: "B", at: T0.AddMinutes(1)),
            StateFrom(first, T0),
            mapping);

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = T0.AddMinutes(1) }, decision);
    }

    [Fact]
    public void MappingWithTwoJiraStatusesOnOneAdoStateIsInvalid()
    {
        var mapping = new ProjectMapping
        {
            Id = "broken",
            JiraProject = "PROJ",
            AdoProject = "Project",
            AreaPath = "Project",
            StatusMap = new Dictionary<string, string>
            {
                ["To Do"] = "New",
                ["Backlog"] = "New",
            },
        };

        var errors = mapping.Validate();

        Assert.Single(errors);
        Assert.Contains("one-to-one", errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ValidMappingHasNoErrors()
    {
        Assert.Empty(Mapping().Validate());
    }

    [Fact]
    public void IgnoredJiraStatusLetsTitleFlowButDropsStatus()
    {
        // The Jira issue sits in an ignored state (On Hold). A title edit still reaches ADO, but the canonical item
        // carries no status, so no state is written.
        var decision = SyncEngine.Decide(
            JiraEvent(title: "edited", status: "On Hold"),
            state: null,
            Mapping(ignoreJiraStates: ["On Hold"]));

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("edited", apply.Item.Title);
        Assert.Null(apply.Item.JiraStatus);
    }

    [Fact]
    public void IgnoredJiraStatusWithNoOtherChangeIsNoChange()
    {
        var mapping = Mapping(ignoreJiraStates: ["On Hold"]);
        var first = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(title: "same", status: "On Hold"), state: null, mapping));

        var decision = SyncEngine.Decide(
            JiraEvent(title: "same", status: "On Hold", at: T0.AddMinutes(1)),
            StateFrom(first, T0),
            mapping);

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = T0.AddMinutes(1) }, decision);
    }

    [Fact]
    public void TransitionIntoIgnoredStateDoesNotBlockTitleChange()
    {
        var mapping = Mapping(ignoreJiraStates: ["On Hold"]);
        var mapped = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(title: "before", status: "In Progress"), state: null, mapping));

        var decision = SyncEngine.Decide(
            JiraEvent(title: "after", status: "On Hold", at: T0.AddMinutes(1)),
            StateFrom(mapped, T0),
            mapping);

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("after", apply.Item.Title);
        Assert.Null(apply.Item.JiraStatus);
    }

    [Fact]
    public void LeavingAnIgnoredStateWritesTheStatusAgain()
    {
        var mapping = Mapping(ignoreJiraStates: ["On Hold"]);
        var ignored = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(title: "same", status: "On Hold"), state: null, mapping));

        var decision = SyncEngine.Decide(
            JiraEvent(title: "same", status: "To Do", at: T0.AddMinutes(1)),
            StateFrom(ignored, T0),
            mapping);

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("To Do", apply.Item.JiraStatus);
    }

    [Fact]
    public void JiraStatusThatIsNeitherMappedNorIgnoredIsStillSkipped()
    {
        var decision = SyncEngine.Decide(
            JiraEvent(status: "Blocked"),
            state: null,
            Mapping(ignoreJiraStates: ["On Hold"]));

        Assert.Equal(new SyncDecision.Skip(SkipReason.UnmappedStatus), decision);
    }

    [Fact]
    public void EchoFromAnIgnoredStateIsStillSuppressed()
    {
        var decision = SyncEngine.Decide(
            JiraEvent(status: "On Hold", echo: true),
            state: null,
            Mapping(ignoreJiraStates: ["On Hold"]));

        Assert.Equal(new SyncDecision.Skip(SkipReason.EchoSuppressed), decision);
    }

    [Fact]
    public void AdoEchoOfAWriteFromAnIgnoredStateIsStoppedByTheHashCheck()
    {
        // Loop prevention needs both guards (DESIGN.md, section 6). The title written to ADO comes back from ADO with
        // the work item's unchanged state. Even when the echo is not recognised by the identity, the hash check must
        // stop it, or the echo would move the Jira issue out of On Hold.
        var mapping = Mapping(ignoreJiraStates: ["On Hold"]);
        var written = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(title: "edited", status: "On Hold"), state: null, mapping));

        var decision = SyncEngine.Decide(
            AdoEvent(title: "edited", state: "Active", at: T0.AddMinutes(1)),
            StateFrom(written, T0),
            mapping);

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange), decision);
    }

    [Fact]
    public void AdoStateChangeWhileJiraIsInAnIgnoredStateIsNotWritten()
    {
        // The engine cannot tell this apart from the echo above: an ADO event that differs from the last sync only by
        // its state. While the Jira issue is parked, the state does not sync in either direction (ADR 0012).
        var mapping = Mapping(ignoreJiraStates: ["On Hold"]);
        var written = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(title: "edited", status: "On Hold"), state: null, mapping));

        var decision = SyncEngine.Decide(
            AdoEvent(title: "edited", state: "Closed", at: T0.AddMinutes(1)),
            StateFrom(written, T0),
            mapping);

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange), decision);
    }

    [Fact]
    public void AdoTitleChangeAfterASyncFromAnIgnoredStateIsApplied()
    {
        var mapping = Mapping(ignoreJiraStates: ["On Hold"]);
        var written = Assert.IsType<SyncDecision.Apply>(
            SyncEngine.Decide(JiraEvent(title: "edited", status: "On Hold"), state: null, mapping));

        var decision = SyncEngine.Decide(
            AdoEvent(title: "changed in ADO", state: "Active", at: T0.AddMinutes(1)),
            StateFrom(written, T0),
            mapping);

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("changed in ADO", apply.Item.Title);
    }

    [Fact]
    public void MappingWithJiraStatusInBothMapAndIgnoreListIsInvalid()
    {
        var mapping = new ProjectMapping
        {
            Id = "broken",
            JiraProject = "PROJ",
            AdoProject = "Project",
            AreaPath = "Project",
            StatusMap = new Dictionary<string, string>
            {
                ["To Do"] = "New",
            },
            IgnoreJiraStates = ["To Do"],
        };

        var errors = mapping.Validate();

        Assert.Single(errors);
        Assert.Contains("both mapped and ignored", errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void LabelledJiraIssueWithoutPairIsCreated()
    {
        var decision = SyncEngine.Decide(Labelled(JiraEvent(title: "New story")), state: null, Mapping(createInAdo: Creation));

        var create = Assert.IsType<SyncDecision.Create>(decision);
        Assert.Equal("User Story", create.WorkItemType);
        Assert.Equal("New story", create.Item.Title);
        Assert.Equal("In Progress", create.Item.JiraStatus);
        Assert.Equal(create.Item.Hash(), create.Hash);
    }

    [Fact]
    public void JiraIssueWithoutTheLabelIsNotCreated()
    {
        var decision = SyncEngine.Decide(
            Labelled(JiraEvent(), labels: "backend"),
            state: null,
            Mapping(createInAdo: Creation));

        Assert.IsNotType<SyncDecision.Create>(decision);
    }

    [Fact]
    public void LabelIsMatchedExactly()
    {
        var decision = SyncEngine.Decide(
            Labelled(JiraEvent(), labels: "Sync-ADO"),
            state: null,
            Mapping(createInAdo: Creation));

        Assert.IsNotType<SyncDecision.Create>(decision);
    }

    [Fact]
    public void LabelledIssueOfAnUnmappedTypeIsSkipped()
    {
        var decision = SyncEngine.Decide(Labelled(JiraEvent(), issueType: "Epic"), state: null, Mapping(createInAdo: Creation));

        Assert.Equal(new SyncDecision.Skip(SkipReason.UnmappedIssueType), decision);
    }

    [Fact]
    public void MappingWithoutCreateInAdoNeverCreates()
    {
        var decision = SyncEngine.Decide(Labelled(JiraEvent()), state: null, Mapping());

        Assert.IsNotType<SyncDecision.Create>(decision);
    }

    [Fact]
    public void LabelledIssueThatIsAlreadyLinkedIsUpdatedNotCreated()
    {
        var mapping = Mapping(createInAdo: Creation);
        var linked = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(JiraEvent(title: "before"), state: null, mapping));

        var decision = SyncEngine.Decide(
            Labelled(JiraEvent(title: "after", at: T0.AddMinutes(1))),
            StateFrom(linked, T0),
            mapping);

        var apply = Assert.IsType<SyncDecision.Apply>(decision);
        Assert.Equal("after", apply.Item.Title);
    }

    [Fact]
    public void EchoOfALabelledIssueIsSuppressed()
    {
        var decision = SyncEngine.Decide(Labelled(JiraEvent(echo: true)), state: null, Mapping(createInAdo: Creation));

        Assert.Equal(new SyncDecision.Skip(SkipReason.EchoSuppressed), decision);
    }

    [Fact]
    public void LabelledIssueInAnUnmappedStatusIsNotCreated()
    {
        var decision = SyncEngine.Decide(Labelled(JiraEvent(status: "Blocked")), state: null, Mapping(createInAdo: Creation));

        Assert.Equal(new SyncDecision.Skip(SkipReason.UnmappedStatus), decision);
    }

    [Fact]
    public void LabelledIssueInAnIgnoredStatusIsCreatedWithoutAState()
    {
        var decision = SyncEngine.Decide(
            Labelled(JiraEvent(status: "On Hold")),
            state: null,
            Mapping(ignoreJiraStates: ["On Hold"], createInAdo: Creation));

        var create = Assert.IsType<SyncDecision.Create>(decision);
        Assert.Null(create.Item.JiraStatus);
    }

    [Fact]
    public void AdoEventIsNeverCreatedInJira()
    {
        var decision = SyncEngine.Decide(
            AdoEvent() with { Labels = ["sync-ado"], IssueType = "Story" },
            state: null,
            Mapping(createInAdo: Creation));

        Assert.IsNotType<SyncDecision.Create>(decision);
    }

    [Fact]
    public void ANewerEventThatMatchesTheLastSyncIsSeenForItsSide()
    {
        var synced = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(JiraEvent(), state: null, Mapping()));

        var decision = SyncEngine.Decide(JiraEvent(at: T0.AddMinutes(2)), StateFrom(synced, T0), Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange) { SeenAt = T0.AddMinutes(2) }, decision);
    }

    [Fact]
    public void AnEventThatIsNotNewerThanWhatTheSideHasSeenIsNotSeenAgain()
    {
        var synced = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(JiraEvent(), state: null, Mapping()));
        var state = StateFrom(synced, T0) with { JiraSeenAt = T0.AddMinutes(3) };

        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange), SyncEngine.Decide(JiraEvent(at: T0), state, Mapping()));
        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange), SyncEngine.Decide(JiraEvent(at: T0.AddMinutes(3)), state, Mapping()));
        Assert.Equal(new SyncDecision.Skip(SkipReason.NoChange), SyncEngine.Decide(JiraEvent(at: T0.AddMinutes(2)), state, Mapping()));
    }

    [Fact]
    public void AnOlderEventOfASideIsStaleOnceANewerOneOfThatSideWasSeen()
    {
        var synced = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(JiraEvent(), state: null, Mapping()));
        var state = StateFrom(synced, T0) with { JiraSeenAt = T0.AddMinutes(3) };

        var decision = SyncEngine.Decide(JiraEvent(title: "Reverted", at: T0.AddMinutes(2)), state, Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.StaleEvent), decision);
    }

    [Fact]
    public void WhatOneSideHasSeenDoesNotMakeAnEventOfTheOtherSideStale()
    {
        var synced = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(JiraEvent(), state: null, Mapping()));
        var state = StateFrom(synced, T0) with { JiraSeenAt = T0.AddMinutes(3) };

        var decision = SyncEngine.Decide(AdoEvent(title: "From ADO", at: T0.AddMinutes(2)), state, Mapping());

        Assert.Equal("From ADO", Assert.IsType<SyncDecision.Apply>(decision).Item.Title);
    }

    [Fact]
    public void AnEchoIsNeverSeen()
    {
        var synced = Assert.IsType<SyncDecision.Apply>(SyncEngine.Decide(JiraEvent(), state: null, Mapping()));

        var decision = SyncEngine.Decide(AdoEvent(echo: true, at: T0.AddMinutes(2)), StateFrom(synced, T0), Mapping());

        Assert.Equal(new SyncDecision.Skip(SkipReason.EchoSuppressed), decision);
    }
}
