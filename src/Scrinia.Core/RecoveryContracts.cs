using System.Text.Json;
using System.Text.Json.Serialization;
using static Scrinia.Core.RequireTextHelper;

namespace Scrinia.Core;

[JsonConverter(typeof(RecoveryOperationJsonConverter))]
internal enum RecoveryOperation
{
    Restore,
    Append,
    FileEntity
}

[JsonConverter(typeof(RecoveryLifecycleStateJsonConverter))]
internal enum RecoveryLifecycleState
{
    Prepared,
    Applying,
    Committed,
    CleanupPending,
    Cleaned,
    RecoveryRequired,
    RolledBack
}

internal abstract record RecoveryBody;

internal sealed record RecoveryEnvelopeDocument(
    string Format,
    int Version,
    RecoveryOperation Operation,
    int BodyVersion,
    string OperationId,
    string Scope,
    string? Address,
    RecoveryLifecycleState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    JsonElement Body)
{
    [JsonIgnore]
    internal bool IsLegacy { get; init; }
    [JsonIgnore]
    internal RecoveryBody? TypedBody { get; init; }
}

internal sealed record RecoveryCandidate(
    RecoveryOperation Operation,
    string EvidencePath,
    string Scope,
    string CanonicalSubject,
    string OperationId,
    RecoveryEnvelopeDocument Envelope,
    bool IsLegacy)
{
    internal RecoveryVerificationAccounting? Verification { get; init; }
}

internal readonly record struct RecoveryVerificationAccounting(
    RecoveryVerificationOutcome Outcome,
    long BytesRead,
    int OpenOperations,
    int StatOperations,
    int ReadOperations,
    bool FinalZeroByteRead,
    bool DeadlineObserved,
    bool CancellationObserved);

internal enum RecoveryBlockReason
{
    Malformed,
    Unsafe,
    UnsupportedVersion,
    Ambiguous,
    Inconsistent,
    ReplayIoFailed,
    WrongScope
}

internal sealed record RecoveryBlock
{
    internal RecoveryBlock(
        string scope,
        string evidencePath,
        RecoveryOperation? operation,
        string operationId,
        RecoveryBlockReason reason,
        string detail,
        int? unsupportedVersion = null)
    {
        Scope = RequireText(scope, nameof(scope));
        EvidencePath = RequireText(evidencePath, nameof(evidencePath));
        OperationId = RequireText(operationId, nameof(operationId));
        Detail = RequireText(detail, nameof(detail));
        UnsupportedVersion = unsupportedVersion;
        Operation = operation;
        Reason = reason;
    }

    internal string Scope { get; }
    internal string EvidencePath { get; }
    internal RecoveryOperation? Operation { get; }
    internal string OperationId { get; }
    internal RecoveryBlockReason Reason { get; }
    internal string Detail { get; }
    internal int? UnsupportedVersion { get; }


}

internal sealed record RecoveryDiscoveryResult
{
    internal RecoveryDiscoveryResult(
        IReadOnlyList<RecoveryCandidate> candidates,
        RecoveryBlock? blockingEvidence,
        MultiMemoryTransactionRecord? coordinatorRecord = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        Candidates = Array.AsReadOnly(candidates.ToArray());
        BlockingEvidence = blockingEvidence;
        CoordinatorRecord = coordinatorRecord;
    }

    internal IReadOnlyList<RecoveryCandidate> Candidates { get; }
    internal RecoveryBlock? BlockingEvidence { get; }
    internal MultiMemoryTransactionRecord? CoordinatorRecord { get; }
}

internal sealed record RecoveryMaintenanceProjection(
    RecoveryOperation Operation, string Scope, string EvidencePath,
    string CanonicalSubject, string OperationId, RecoveryLifecycleState State,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    bool IsTerminalAndVerified, bool IsReferenced, bool IsQuarantined,
    bool IsAmbiguous, bool IsPathSafe)
{
    internal MaintenanceProtectionReason? Protection { get; init; }
    internal RecoveryVerificationOutcome VerificationOutcome { get; init; } = RecoveryVerificationOutcome.ProtectedIoFailure;
    internal long VerificationBytesRead { get; init; }
    internal int VerificationOpenOperations { get; init; }
    internal int VerificationStatOperations { get; init; }
    internal int VerificationReadOperations { get; init; }
    internal bool VerificationFinalZeroByteRead { get; init; }
    internal bool VerificationDeadlineObserved { get; init; }
    internal bool VerificationCancellationObserved { get; init; }
}

internal interface IRecoveryMaintenanceAdapter
{
    IReadOnlyList<RecoveryMaintenanceProjection> Project(RecoveryDiscoveryResult discovery, string expectedScope);
    RecoveryCleanupDecision EvaluateCleanup(RecoveryMaintenanceProjection view, IReadOnlySet<string> referencedRelativePaths);
}

internal sealed record TransactionMaintenanceProjection(
    string Scope, string TransactionId, MultiMemoryTransactionState State,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<MultiMemoryParticipantManifest> Participants,
    IReadOnlyList<MultiMemoryParticipantCompletion> CompletedParticipants,
    IReadOnlyList<ParticipantMaintenanceProjection> TransactionalParticipants,
    IReadOnlyList<RejectedParticipantMaintenanceProjection> RejectedParticipants,
    bool IsTerminalAndVerified, bool IsPathSafe)
{
    internal MaintenanceProtectionReason? Protection { get; init; }
}

internal interface ITransactionMaintenanceAdapter
{
    TransactionMaintenanceProjection Project(MultiMemoryTransactionRecord record, string expectedScope);
    RecoveryCleanupDecision EvaluateCleanup(TransactionMaintenanceProjection projection, IReadOnlySet<string> referencedRelativePaths);
}

internal sealed record ParticipantMaintenanceProjection(
    string TransactionId, string OperationId, string Scope, string Address,
    string ParticipantIdentity, string OrderingKey, string Kind,
    TransactionalParticipantLifecycleState LifecycleState,
    TransactionalQuarantineState QuarantineState, string? EvidenceReference,
    string? EvidenceKind, string? EvidenceVersion, bool StateMayHaveChanged,
    bool Ambiguous, bool IsTerminalAndVerified, bool IsPathSafe)
{
    internal MaintenanceProtectionReason? Protection { get; init; }
}

internal sealed record RejectedParticipantMaintenanceProjection(
    string TransactionId, string OperationId, string Scope, string Address,
    string ParticipantIdentity, string OrderingKey, string Kind,
    TransactionalFailureCode RejectionCode, bool IsPathSafe);

internal sealed record ParticipantQuarantineProjection(
    string TransactionId, string OperationId, string Scope, string Address,
    TransactionalQuarantineState State, string? Reason, bool IsPathSafe);

internal interface IParticipantMaintenanceAdapter
{
    ParticipantMaintenanceProjection Project(TransactionalParticipantRecoveryState state);
    RejectedParticipantMaintenanceProjection ProjectRejected(RejectedParticipantRequestMetadata metadata);
    ParticipantQuarantineProjection ProjectQuarantine(TransactionalParticipantRecoveryState state);
    RecoveryCleanupDecision EvaluateCleanup(ParticipantMaintenanceProjection projection, IReadOnlySet<string> referencedRelativePaths);
}

internal sealed record RecoveryCleanupDecision(
    bool Eligible, bool Protected, MaintenanceProtectionReason? Protection,
    string SafeRelativePath, string? Warning);

internal interface IRecoveryAdapter
{
    RecoveryOperation Operation { get; }
    bool IsCandidateFile(string fileName);
    RecoveryEnvelopeDocument ConsumeParsed(in RecoveryVerifiedEnvelope envelope);
    RecoveryEnvelopeDocument ValidateForMutation(
        RecoveryEnvelopeDocument envelope,
        string expectedScope,
        string evidencePath,
        string expectedSubject,
        string expectedEvidenceDirectory);
    RecoveryOutcome RecoverOrCleanup(
        RecoveryEnvelopeDocument envelope,
        string evidencePath,
        CancellationToken cancellationToken);
    RecoveryOutcome Admit(RecoveryEnvelopeDocument envelope, string evidencePath);
}

internal sealed class RecoveryUnsafePathException : IOException
{
    internal RecoveryUnsafePathException(string message) : base(message) { }
}

internal sealed record RecoveryOutcome
{
    internal RecoveryOutcome(
        bool isBlocked,
        bool isCommitted,
        bool cleanupPending,
        string scope,
        string evidencePath,
        string operationId,
        RecoveryBlock? block,
        string? warning)
    {
        Scope = RequireText(scope, nameof(scope));
        EvidencePath = RequireText(evidencePath, nameof(evidencePath));
        OperationId = RequireText(operationId, nameof(operationId));
        if (isBlocked && block is null)
            throw new ArgumentException("A blocked recovery outcome requires blocking evidence.", nameof(block));

        IsBlocked = isBlocked;
        IsCommitted = isCommitted;
        CleanupPending = cleanupPending;
        Block = block;
        Warning = warning;
    }

    internal bool IsBlocked { get; }
    internal bool IsCommitted { get; }
    internal bool CleanupPending { get; }
    internal string Scope { get; }
    internal string EvidencePath { get; }
    internal string OperationId { get; }
    internal RecoveryBlock? Block { get; }
    internal string? Warning { get; }


}
