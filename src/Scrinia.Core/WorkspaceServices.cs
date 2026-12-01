using Scrinia.Core.Search;

namespace Scrinia.Core;

/// <summary>The fixed, non-owning service references for one workspace runtime.</summary>
internal sealed record WorkspaceServices(
    IMemoryStore Store,
    ISearchScoreContributor? SearchContributor,
    EntityGraphScoreContributor? EntityContributor,
    IMemoryEventSink? EventSink,
    SearchCandidateOptions CandidateOptions,
    SessionBudgetState SessionBudget,
    BackgroundWorkGroup BackgroundWork,
    WorkspaceOperationGate Operations);
