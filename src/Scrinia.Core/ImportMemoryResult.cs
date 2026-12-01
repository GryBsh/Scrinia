using Scrinia.Core.Models;

namespace Scrinia.Core;

/// <summary>Per-memory result of a journaled import using the shared <see cref="WholeMemoryOutcome"/>
/// vocabulary. The result is used in memory by the import operation.</summary>
internal sealed record ImportMemoryResult(
    WholeMemoryOutcome Outcome,
    ArtifactEntry? Entry,
    string OperationId,
    string? Warning,
    RecoveryInfo? Recovery);
