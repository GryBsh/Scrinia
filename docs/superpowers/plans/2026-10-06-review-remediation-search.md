# Filter-aware Candidate Selection Implementation Plan

> Historical plan, preserved during repository cleanup on 2026-12-02. The original
> instructions, status statements and unchecked tasks below record the plan at its
> stated date; they are not a current work queue, completion evidence, or authorization
> to execute it. Consult the current release assessment and later implementation history
> before reusing any proposed step.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Prevent higher-scoring ineligible memories from consuming the bounded search candidate window.

**Architecture:** Add the approved query-aware default interface overload; retain the existing overload. One internal selector applies eligibility before the existing deterministic lexical ranking. `ListingService` supplies a lazy production source, while the interface default supplies its complete scoped listing; the pipeline consumes the resulting snapshot unchanged.

**Tech Stack:** C#/.NET 10, xUnit 2.9.3, FluentAssertions 6.12.2; existing Core search contracts.

**Spec:** `docs/superpowers/specs/2026-10-06-review-remediation-design.md`, section 6 and search acceptance rows.

## Global Constraints

- Execute in the intended isolated verification tree established by the parent remediation plan; preserve the original dirty checkout and excluded legacy artifacts.
- "The configuration key, default K=200, and supported range 1–1,000 remain unchanged."
- "No ranking weight, embedding model, protocol DTO, or entity-token rule changes."
- Retain every existing `IMemoryStore` signature; the only public interface addition is `SelectLexicalCandidates(SearchQuery query, int limit)` with a default body.
- "Do not implement the new overload by filtering the old overload's already-truncated result."
- "The result limit is separate from K."
- Preserve case, tie-breaking, ephemeral inclusion, excluded-topic resolution, and topic-result semantics.
- No packages, release/version changes, broad store split, or unrelated source edits. Run all commands below at the isolated repository root with `rtk`.

## Review Focus

- Supplied candidates contain stronger out-of-scope or excluded-topic entries: scope membership must be resolved before K (Task 1).
- A raw path prefix matches a topic label but not a qualified entry label: keep support for the eligible topic summary (Tasks 1–2).
- Empty attribute values mean key presence; empty filters mean no filtering: preserve those distinctions (Task 1).
- An ephemeral candidate and a durable candidate share a leaf name: enforce scope eligibility without collapsing their identities (Task 1).
- Context adds an entity name: contributors, entity scoring, and response facts must see the same eligible snapshot (Task 2).

---

## File map

- Modify `src/Scrinia.Core/IMemoryStore.cs`: backward-compatible default overload.
- Create `src/Scrinia.Core/Search/SearchCandidateSelection.cs`: internal eligible-source selection and bounded lexical retention.
- Modify `src/Scrinia.Core/Search/SearchResultFilter.cs`: internal selection predicate that preserves topic eligibility.
- Modify `src/Scrinia.Core/ListingService.cs`: query-aware lazy source and supplied-snapshot scope filtering.
- Modify `src/Scrinia.Core/FileMemoryStore.cs`: forwarding overload beside the existing four-argument forwarder.
- Modify `src/Scrinia.Core/Search/SearchPipeline.cs`: obtain exactly one eligible candidate snapshot.
- Create `tests/Scrinia.Tests/SearchCandidateSelectionTests.cs`: default-interface compatibility and pure selection coverage.
- Modify `tests/Scrinia.Tests/SearchCandidateLimitTests.cs`: real-store pipeline regression and bounded snapshots.
- Modify `tests/Scrinia.Tests/SearchPathAttributeFilterTests.cs`: topic/entry parity through the pipeline.
- Modify `docs/architecture/core.md`: current selection order only; historical plans remain unchanged.

### Task 1: Add compatible query-aware selection

**Interfaces:**
- Consumes existing `ListScoped(IReadOnlyList<string>? scopes, IReadOnlyList<string>? excludeTopics)`, `ResolveReadScopes` with the same two arguments, `FormatQualifiedName(string scope, string subject)`, `SearchResultFilter.CandidateMatches`, `SearchCandidateOptions.RankLexically`, and `ListingService.FilterToQueryScopes`.
- Produces public default `IReadOnlyList<ScopedArtifact> IMemoryStore.SelectLexicalCandidates(SearchQuery query, int limit)` and matching `FileMemoryStore` overload.
- Produces internal `SearchCandidateSelection.Select(IEnumerable<ScopedArtifact> source, SearchQuery query, int limit, Func<string,string,string> formatQualifiedLabel)` and `SearchResultFilter.SelectionCandidateMatches(ScopedArtifact candidate, SearchQuery query, Func<string,string,string> formatQualifiedLabel)`.
- Produces internal `ListingService.SelectLexicalCandidates(SearchQuery query, int limit, Func<string,string,string> formatQualifiedLabel)`; leave its existing overload intact.

- [ ] **Step 1: Add default-interface tests without implementing the new member on the double.** In the new test file, use `Scrinia.TestDoubles.FakeMemoryStore`, existing imports `Scrinia.Core`, `.Models`, `.Search`, `FluentAssertions`, and `Xunit`. The helper intentionally inherits every pre-existing default:

```csharp
private sealed class CatalogStore(ScopedArtifact[] entries) : FakeMemoryStore
{
    public override List<ScopedArtifact> ListScoped(IReadOnlyList<string>? scopes = null)
        => entries.Where(e => ResolveReadScopes(scopes).Contains(e.Scope,
            StringComparer.OrdinalIgnoreCase)).ToList();
    public override IReadOnlyList<string> ResolveReadScopes(IReadOnlyList<string>? scopes = null)
        => scopes is { Count: > 0 } ? scopes : entries.Select(e => e.Scope).Distinct().ToArray();
    public override string FormatQualifiedName(string scope, string subject)
        => scope == "local" ? $"/{subject}" : $"/{scope[6..]}/{subject}";
}

private static ScopedArtifact Candidate(string scope, string name, string? kind = null)
    => new(scope, new ArtifactEntry(name, "unused", 5, 1, DateTimeOffset.UtcNow)
    {
        ContentPreview = "alpha",
        TermFrequencies = new() { ["alpha"] = 1 },
        Attributes = kind is null ? null : new() { ["kind"] = [kind] },
    });

[Theory]
[InlineData(false)]
[InlineData(true)]
public void DefaultOverload_FiltersBeforeLimit(bool supplied)
{
    var entries = Enumerable.Range(0, 205)
        .Select(i => Candidate("local:notes", $"alpha-drop-{i:D3}", "decoy"))
        .Append(Candidate("local:notes", "zz-keep", "spec")).ToArray();
    IMemoryStore store = new CatalogStore(entries); // no new override
    var query = new SearchQuery("alpha")
    {
        Scopes = ["local:notes"],
        AttributeFilter = new Dictionary<string, string[]> { ["kind"] = ["spec"] },
        Candidates = supplied ? entries : null,
    };
    store.SelectLexicalCandidates(query, 200).Select(c => c.Entry.Name)
        .Should().Equal("zz-keep");
}

[Fact]
public void SuppliedCandidates_AreScopeFilteredBeforeLimit()
{
    var entries = new[] { Candidate("local:drop", "alpha"), Candidate("local:keep", "zz-keep") };
    IMemoryStore store = new CatalogStore(entries);
    var query = new SearchQuery("alpha") { Scopes = ["local:keep"], Candidates = entries };
    store.SelectLexicalCandidates(query, 1).Single().Scope.Should().Be("local:keep");
    var excluded = query with { Scopes = null, ExcludeTopics = ["DROP"] };
    store.SelectLexicalCandidates(excluded, 1).Single().Scope.Should().Be("local:keep");
}

[Fact]
public void TopicOnlyPrefix_RemainsAnEligibleCandidate()
{
    IMemoryStore store = new CatalogStore([Candidate("local:alpha", "note")]);
    store.SelectLexicalCandidates(new SearchQuery("alpha") { PathPrefix = "alpha" }, 1)
        .Should().ContainSingle();
}

[Fact]
public void EmptyValueFilter_MeansPresence_EmptyFilterMeansNoRestriction()
{
    IMemoryStore store = new CatalogStore([
        Candidate("local:notes", "alpha"), Candidate("local:notes", "keep", "spec")]);
    var query = new SearchQuery("alpha")
        { AttributeFilter = new Dictionary<string, string[]> { ["kind"] = [] } };
    store.SelectLexicalCandidates(query, 2).Single().Entry.Name.Should().Be("keep");
    store.SelectLexicalCandidates(query with { AttributeFilter = new Dictionary<string,string[]>() }, 2)
        .Should().HaveCount(2);
}

[Fact]
public void SuppliedEphemeralCandidate_IsExcludedByDurableScopes()
{
    var entries = new[] { Candidate("ephemeral", "~alpha"), Candidate("local:notes", "alpha") };
    IMemoryStore store = new CatalogStore(entries);
    var query = new SearchQuery("alpha") { Scopes = ["local:notes"], Candidates = entries };
    store.SelectLexicalCandidates(query, 1).Single().Scope.Should().Be("local:notes");
    store.SelectLexicalCandidates(query with { Scopes = ["ephemeral"] }, 1)
        .Single().Scope.Should().Be("ephemeral");
}
```

- [ ] **Step 2: Run the red tests.** `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter FullyQualifiedName~SearchCandidateSelectionTests`. Expected: compilation fails because the approved overload does not exist. Do not alter the fake to implement it.

- [ ] **Step 3: Implement selection eligibility without changing final-result predicates.** Add an internal scope-label helper; make existing `TopicMatches` delegate to it. Selection eligibility accepts an entry match, or support for a matching topic when no attribute filter is active:

```csharp
internal static bool SelectionCandidateMatches(ScopedArtifact candidate, SearchQuery query,
    Func<string, string, string> formatQualifiedLabel)
{
    string? prefix = query.Address?.ToString() ?? query.PathPrefix;
    if (CandidateMatches(candidate, prefix, query.AttributeFilter, formatQualifiedLabel))
        return true;
    return query.AttributeFilter is not { Count: > 0 }
        && candidate.Scope.StartsWith("local:", StringComparison.Ordinal)
        && MatchesPathPrefix(MemoryNaming.FormatScopeLabel(candidate.Scope), prefix);
}
```

The topic exception preserves direct-search behavior for raw prefixes such as `alpha`, which match topic labels but not `/alpha/note`. `SearchService` still applies its original entry predicate and drops topics for active attribute filters.

- [ ] **Step 4: Implement the internal bounded selector and both overloads.** Reuse existing ranking and its tie-breakers; do not invent a second lexical score:

```csharp
internal static IReadOnlyList<ScopedArtifact> Select(IEnumerable<ScopedArtifact> source,
    SearchQuery query, int limit, Func<string, string, string> formatQualifiedLabel)
{
    ArgumentNullException.ThrowIfNull(query);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
    var selected = new List<ScopedArtifact>(limit);
    foreach (var candidate in source)
    {
        if (!SearchResultFilter.SelectionCandidateMatches(candidate, query, formatQualifiedLabel))
            continue;
        selected.Add(candidate);
        if (selected.Count > limit)
            selected = SearchCandidateOptions.RankLexically(selected, query.Query).Take(limit).ToList();
    }
    return SearchCandidateOptions.RankLexically(selected, query.Query);
}
```

In the interface default, select `ListScoped(query.Scopes, query.ExcludeTopics)` when no snapshot is supplied. For supplied snapshots, build allowed scopes from `ResolveReadScopes(query.Scopes, query.ExcludeTopics)` with `OrdinalIgnoreCase`; add `ephemeral` only when `TopicDiscoveryService.IncludesEphemeral(query.Scopes)` is true, then filter the supplied list. Pass that source to the helper with `FormatQualifiedName`. This uses existing scope semantics without making `TopicDiscoveryService` public.

The `ListingService` overload selects `EnumerateScoped(query.Scopes, query.ExcludeTopics)` or `FilterToQueryScopes(query.Candidates, query.Scopes, query.ExcludeTopics)` and invokes the same helper. The `FileMemoryStore` overload forwards to it with `FormatQualifiedName`; no new constructor dependency is necessary.

- [ ] **Step 5: Run the focused compatibility gate.** `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~SearchCandidateSelectionTests|FullyQualifiedName~SearchCandidateLimitTests|FullyQualifiedName~SearchQueryNormalizationTests|FullyQualifiedName~SearchCandidatesHintTests"`. Expected: PASS, including old four-argument selection tests unchanged.

- [ ] **Step 6: Commit this deliverable in the isolated tree.** `rtk git add src/Scrinia.Core/IMemoryStore.cs src/Scrinia.Core/Search/SearchCandidateSelection.cs src/Scrinia.Core/Search/SearchResultFilter.cs src/Scrinia.Core/ListingService.cs src/Scrinia.Core/FileMemoryStore.cs tests/Scrinia.Tests/SearchCandidateSelectionTests.cs`, then `rtk git commit -m "fix(search): add compatible filter-aware candidate selection"`.

### Task 2: Route the pipeline through eligible candidates and pin result parity

**Interfaces:**
- Consumes Task 1's query-aware overload and existing `SearchPipeline.ExecuteAsync(IMemoryStore, SearchQuery, ISearchScoreContributor?, EntityGraphScoreContributor?, string?, bool, SearchCandidateOptions?, CancellationToken)`.
- Produces no further public signature; contributors, entity scoring, final scoring, and response facts consume one bounded eligible snapshot.

- [ ] **Step 1: Add the real-store regression below to `SearchCandidateLimitTests`.** It uses current `TestHelpers.StoreScope`, the existing internal compatibility entry constructor, and `Upsert`; no model or network is needed:

```csharp
[Theory]
[InlineData(false, false)]
[InlineData(false, true)]
[InlineData(true, false)]
[InlineData(true, true)]
public async Task Pipeline_FiltersBeforeCandidateLimit(bool supplied, bool attributes)
{
    using var isolation = new TestHelpers.StoreScope();
    var store = TestHelpers.Store;
    for (int i = 0; i < 210; i++)
    {
        bool keep = i >= 205;
        store.Upsert(new ArtifactEntry(keep ? $"zz-keep-{i}" : $"alpha-drop-{i:D3}",
            "unused", 5, 1, DateTimeOffset.UtcNow)
        {
            ContentPreview = "alpha alice",
            TermFrequencies = new() { ["alpha"] = 1, ["alice"] = 1 },
            Attributes = new() { ["kind"] = [keep ? "spec" : "decoy"], ["person"] = ["alice"] },
        }, "local:notes");
    }
    var query = new SearchQuery("alpha")
    {
        Scopes = ["local:notes"], Limit = 3,
        PathPrefix = attributes ? null : "/notes/zz-keep",
        AttributeFilter = attributes ? new Dictionary<string,string[]> { ["kind"] = ["spec"] } : null,
        Candidates = supplied ? store.ListScoped(["local:notes"]) : null,
    };
    var observer = new CandidateObserver();
    var outcome = await SearchPipeline.ExecuteAsync(store, query, observer, null,
        context: "alice", surfaceEntityFacts: true, candidateOptions: new SearchCandidateOptions(200));
    outcome.Matches.OfType<EntryResult>().Should().HaveCount(3);
    outcome.Matches.OfType<EntryResult>().Should().OnlyContain(r => r.Item.Entry.Name.StartsWith("zz-keep"));
    observer.Seen.Should().HaveCount(5);
    observer.Seen.Should().OnlyContain(c => c.Entry.Name.StartsWith("zz-keep"));
    observer.Query.Should().Be("alpha alice");
    outcome.EntityFacts.Single(f => f.Entity.Key == "person" && f.Entity.Value == "alice")
        .MentionCount.Should().Be(observer.Seen.Count);
}

private sealed class CandidateObserver : ISearchScoreContributor
{
    public IReadOnlyList<ScopedArtifact> Seen { get; private set; } = [];
    public string Query { get; private set; } = "";
    public Task<IReadOnlyDictionary<string,double>?> ComputeScoresAsync(string query,
        IReadOnlyList<ScopedArtifact> candidates, IMemoryStore store, CancellationToken ct)
    {
        Query = query; Seen = candidates;
        return Task.FromResult<IReadOnlyDictionary<string,double>?>(null);
    }
}
```

- [ ] **Step 2: Run the new pipeline test red.** `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter FullyQualifiedName~Pipeline_FiltersBeforeCandidateLimit`. Expected: zero matches against the old pipeline.

- [ ] **Step 3: Replace both selection branches with the new seam.** In `SearchPipeline.ExecuteAsync`:

```csharp
var options = candidateOptions ?? SearchCandidateOptions.Current;
var selectionQuery = query with { Query = effectiveQuery };
ScopedArtifact[] candidates = store.SelectLexicalCandidates(selectionQuery, options.CandidateLimit).ToArray();
```

Retain downstream construction of `effective`, contributor calls, and fact derivation from this exact array. Do not add a second listing or change `SearchService`'s final predicates.

- [ ] **Step 4: Pin topic/entry parity.** Add this test to `SearchPathAttributeFilterTests`, using its existing `_store` and `Seed`:

```csharp
[Theory]
[InlineData("alpha")]
[InlineData("/alpha/")]
[InlineData("/alpha/m")]
public async Task Pipeline_PreservesDirectSearchTopicAndEntryKinds(string prefix)
{
    for (int i = 0; i < 4; i++) Seed("local:alpha", $"m{i}", "alpha note");
    var query = new SearchQuery("alpha") { PathPrefix = prefix, Limit = 10 };
    var direct = _store.SearchAll(query);
    var pipeline = await SearchPipeline.ExecuteAsync(_store, query, null, null);
    pipeline.Matches.Select(r => r.GetType()).Should().Equal(direct.Select(r => r.GetType()));
    pipeline.Matches.OfType<TopicResult>().Select(r => (r.Scope, r.EntryCount))
        .Should().Equal(direct.OfType<TopicResult>().Select(r => (r.Scope, r.EntryCount)));
    pipeline.Matches.OfType<EntryResult>().Select(r => r.Item.Entry.Address)
        .Should().Equal(direct.OfType<EntryResult>().Select(r => r.Item.Entry.Address));
}
```

- [ ] **Step 5: Run the integration gate.** `rtk proxy dotnet test tests/Scrinia.Tests/Scrinia.Tests.csproj --filter "FullyQualifiedName~SearchCandidate|FullyQualifiedName~SearchPathAttributeFilterTests|FullyQualifiedName~SearchExcludeTopicsTests|FullyQualifiedName~AutoSurfaceEntityFactsTests|FullyQualifiedName~SearchAllSinglePathTests"`. Expected: PASS. If existing materialization spies override only the old selector, update the spy to observe the new query-aware call; do not weaken assertions about one candidate snapshot.

- [ ] **Step 6: Update current architecture guidance.** State: “Search applies scope, excluded-topic, path, and attribute eligibility before retaining the lexical candidate window. Topic-support candidates preserve topic-summary semantics. Contributors and entity facts consume that same bounded snapshot; the final result limit is separate.” Keep configuration values unchanged.

- [ ] **Step 7: Commit.** `rtk git add src/Scrinia.Core/Search/SearchPipeline.cs tests/Scrinia.Tests/SearchCandidateLimitTests.cs tests/Scrinia.Tests/SearchPathAttributeFilterTests.cs docs/architecture/core.md`, then `rtk git commit -m "fix(search): apply filters before pipeline candidate truncation"`.

The parent plan owns integrated build/test, documentation coordination, and final plan self-review. This subplan does not authorize implementation before the user's plan review and execution-method selection.
