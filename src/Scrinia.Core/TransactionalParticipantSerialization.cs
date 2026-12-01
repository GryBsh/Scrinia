using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scrinia.Core;

internal sealed record TransactionalParticipantRecoveryState
{
    [JsonConstructor]
    internal TransactionalParticipantRecoveryState(string transactionId, string operationId, string scope, string address,
        string participantIdentity, int contractVersion, string orderingKey, string kind, IReadOnlyList<string> capabilities,
        IReadOnlyDictionary<string, string> payload, IReadOnlyDictionary<string, string> metadata,
        TransactionalParticipantLifecycleState lifecycleState, string? preparedHandleReference, string? preparedHandleVersion,
        int retryAttempt, long retryElapsedMilliseconds, bool stateMayHaveChanged, bool ambiguous,
        TransactionalFailureCode? lastFailureCode, string? evidenceReference, string? evidenceKind, string? evidenceVersion,
        TransactionalQuarantineState quarantineState, string? quarantineReason)
    {
        TransactionId = TransactionalParticipantValidation.Text(transactionId, nameof(transactionId));
        OperationId = TransactionalParticipantValidation.Text(operationId, nameof(operationId));
        Scope = TransactionalParticipantValidation.Text(scope, nameof(scope));
        if (!Models.MemoryAddress.TryParse(address, out var parsed, out _) || parsed.Kind != Models.MemoryAddressKind.Persistent)
            throw new ArgumentException("A persistent address is required.", nameof(address));
        Address = parsed.ToString();
        ParticipantIdentity = TransactionalParticipantValidation.Text(participantIdentity, nameof(participantIdentity));
        if (contractVersion != 1) throw new ArgumentException("Contract version must be 1.", nameof(contractVersion));
        ContractVersion = contractVersion;
        OrderingKey = TransactionalParticipantValidation.OrderingKey(orderingKey);
        Kind = TransactionalParticipantValidation.Text(kind, nameof(kind));
        Capabilities = TransactionalParticipantValidation.Capabilities(capabilities);
        Payload = TransactionalParticipantValidation.Dictionary(payload, 4096, nameof(payload));
        Metadata = TransactionalParticipantValidation.Dictionary(metadata, 512, nameof(metadata));
        if (!Enum.IsDefined(lifecycleState)) throw new ArgumentException("Lifecycle state is unsupported.", nameof(lifecycleState));
        if (retryAttempt is < 0 or > 8 || retryElapsedMilliseconds is < 0 or > 300000)
            throw new ArgumentException("Retry metadata is outside its bounds.");
        if ((preparedHandleReference is null) != (preparedHandleVersion is null) ||
            (preparedHandleReference is not null && (!TransactionalParticipantValidation.SafeReference(preparedHandleReference) || !TransactionalParticipantValidation.SafeReference(preparedHandleVersion!))))
            throw new ArgumentException("Prepared handle must be a safe complete pair.");
        if (evidenceReference is null != (evidenceKind is null) || evidenceReference is null != (evidenceVersion is null) ||
            evidenceReference is not null && !TransactionalParticipantValidation.SafeReference(evidenceReference))
            throw new ArgumentException("Evidence must be a safe complete tuple.");
        if (!Enum.IsDefined(quarantineState) || quarantineState == TransactionalQuarantineState.None != (quarantineReason is null) ||
            quarantineReason is not null && !TransactionalParticipantValidation.SafeReference(quarantineReason))
            throw new ArgumentException("Quarantine state is inconsistent.");
        if (lastFailureCode is not null && !Enum.IsDefined(lastFailureCode.Value)) throw new ArgumentException("Failure code is unsupported.");
        TransactionalParticipantValidation.ValidateLifecycle(lifecycleState, preparedHandleReference, preparedHandleVersion,
            stateMayHaveChanged, ambiguous);
        PreparedHandleReference = preparedHandleReference; PreparedHandleVersion = preparedHandleVersion;
        LifecycleState = lifecycleState; RetryAttempt = retryAttempt; RetryElapsedMilliseconds = retryElapsedMilliseconds;
        StateMayHaveChanged = stateMayHaveChanged; Ambiguous = ambiguous; LastFailureCode = lastFailureCode;
        EvidenceReference = evidenceReference; EvidenceKind = evidenceKind; EvidenceVersion = evidenceVersion;
        QuarantineState = quarantineState; QuarantineReason = quarantineReason;
    }
    public string TransactionId { get; } public string OperationId { get; } public string Scope { get; } public string Address { get; }
    public string ParticipantIdentity { get; } public int ContractVersion { get; } public string OrderingKey { get; } public string Kind { get; }
    public IReadOnlyList<string> Capabilities { get; } public IReadOnlyDictionary<string, string> Payload { get; } public IReadOnlyDictionary<string, string> Metadata { get; }
    [JsonConverter(typeof(TransactionalParticipantLifecycleStateJsonConverter))] public TransactionalParticipantLifecycleState LifecycleState { get; }
    public string? PreparedHandleReference { get; } public string? PreparedHandleVersion { get; }
    public int RetryAttempt { get; } public long RetryElapsedMilliseconds { get; } public bool StateMayHaveChanged { get; } public bool Ambiguous { get; }
    [JsonConverter(typeof(TransactionalFailureCodeJsonConverter))] public TransactionalFailureCode? LastFailureCode { get; }
    public string? EvidenceReference { get; } public string? EvidenceKind { get; } public string? EvidenceVersion { get; }
    [JsonConverter(typeof(TransactionalQuarantineStateJsonConverter))] public TransactionalQuarantineState QuarantineState { get; }
    public string? QuarantineReason { get; }
}

internal sealed record TransactionalParticipantRehydrationRequest
{
    [JsonConstructor]
    internal TransactionalParticipantRehydrationRequest(TransactionalParticipantRecoveryState state, MultiMemoryParticipantManifest manifest, IReadOnlyList<string> capabilities)
    {
        State = state ?? throw new ArgumentNullException(nameof(state)); Manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        Capabilities = TransactionalParticipantValidation.Capabilities(capabilities);
        if (!Capabilities.SequenceEqual(State.Capabilities, StringComparer.Ordinal))
            throw new ArgumentException("Rehydration capabilities do not match persisted state.");
        if (!string.Equals(State.Address, Manifest.Subject, StringComparison.Ordinal) || State.OperationId != Manifest.OperationId || State.Kind != Manifest.Kind)
            throw new ArgumentException("Manifest does not match persisted participant state.");
    }
    public TransactionalParticipantRecoveryState State { get; } public MultiMemoryParticipantManifest Manifest { get; } public IReadOnlyList<string> Capabilities { get; }
}

internal sealed record RejectedParticipantRequestMetadata
{
    [JsonConstructor]
    internal RejectedParticipantRequestMetadata(string transactionId, string scope, string address, string participantIdentity, int contractVersion,
        string orderingKey, string operationId, string kind, TransactionalFailureCode rejectionCode, string rejectionDetail)
    {
        TransactionId = TransactionalParticipantValidation.Text(transactionId, nameof(transactionId)); Scope = TransactionalParticipantValidation.Text(scope, nameof(scope));
        if (!Models.MemoryAddress.TryParse(address, out var parsed, out _) || parsed.Kind != Models.MemoryAddressKind.Persistent) throw new ArgumentException("A persistent address is required.", nameof(address));
        Address = parsed.ToString(); ParticipantIdentity = TransactionalParticipantValidation.Text(participantIdentity, nameof(participantIdentity));
        if (contractVersion != 1) throw new ArgumentException("Contract version must be 1.", nameof(contractVersion)); ContractVersion = contractVersion;
        OrderingKey = TransactionalParticipantValidation.OrderingKey(orderingKey); OperationId = TransactionalParticipantValidation.Text(operationId, nameof(operationId)); Kind = TransactionalParticipantValidation.Text(kind, nameof(kind));
        if (!Enum.IsDefined(rejectionCode)) throw new ArgumentException("Failure code is unsupported.", nameof(rejectionCode));
        RejectionCode = rejectionCode; RejectionDetail = TransactionalParticipantValidation.Text(rejectionDetail, nameof(rejectionDetail));
    }
    public string TransactionId { get; } public string Scope { get; } public string Address { get; } public string ParticipantIdentity { get; }
    public int ContractVersion { get; } public string OrderingKey { get; } public string OperationId { get; } public string Kind { get; }
    [JsonConverter(typeof(TransactionalFailureCodeJsonConverter))] public TransactionalFailureCode RejectionCode { get; } public string RejectionDetail { get; }
}

internal sealed class TransactionalParticipantLifecycleStateJsonConverter : JsonConverter<TransactionalParticipantLifecycleState>
{
    public override TransactionalParticipantLifecycleState Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? reader.GetString() switch
        {
            "prepared" => TransactionalParticipantLifecycleState.Prepared, "committed" => TransactionalParticipantLifecycleState.Committed,
            "rolledBack" => TransactionalParticipantLifecycleState.RolledBack, "changed" => TransactionalParticipantLifecycleState.Changed,
            "ambiguous" => TransactionalParticipantLifecycleState.Ambiguous, _ => throw new JsonException("Lifecycle state is unsupported.")
        } : throw new JsonException("Lifecycle state is unsupported.");
    public override void Write(Utf8JsonWriter writer, TransactionalParticipantLifecycleState value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch { TransactionalParticipantLifecycleState.Prepared => "prepared", TransactionalParticipantLifecycleState.Committed => "committed", TransactionalParticipantLifecycleState.RolledBack => "rolledBack", TransactionalParticipantLifecycleState.Changed => "changed", TransactionalParticipantLifecycleState.Ambiguous => "ambiguous", _ => throw new JsonException("Lifecycle state is unsupported.") });
}

internal sealed class TransactionalQuarantineStateJsonConverter : JsonConverter<TransactionalQuarantineState>
{
    public override TransactionalQuarantineState Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? reader.GetString() switch
        { "none" => TransactionalQuarantineState.None, "quarantined" => TransactionalQuarantineState.Quarantined,
          _ => throw new JsonException("Quarantine state is unsupported.") } : throw new JsonException("Quarantine state is unsupported.");
    public override void Write(Utf8JsonWriter writer, TransactionalQuarantineState value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch { TransactionalQuarantineState.None => "none", TransactionalQuarantineState.Quarantined => "quarantined", _ => throw new JsonException("Quarantine state is unsupported.") });
}

internal sealed class TransactionalFailureCodeJsonConverter : JsonConverter<TransactionalFailureCode>
{
    public override TransactionalFailureCode Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && FailureCodes.TryGetValue(reader.GetString()!, out var value)
            ? value : throw new JsonException("Failure code is unsupported.");
    public override void Write(Utf8JsonWriter writer, TransactionalFailureCode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(FailureCodes.FirstOrDefault(pair => pair.Value == value).Key ?? throw new JsonException("Failure code is unsupported."));

    private static readonly Dictionary<string, TransactionalFailureCode> FailureCodes =
        new Dictionary<string, TransactionalFailureCode>(StringComparer.Ordinal)
        {
            ["veto"] = TransactionalFailureCode.Veto, ["declaredTransient"] = TransactionalFailureCode.DeclaredTransient,
            ["permanent"] = TransactionalFailureCode.Permanent, ["unknownTransient"] = TransactionalFailureCode.UnknownTransient,
            ["cancelled"] = TransactionalFailureCode.Cancelled, ["invalidResponse"] = TransactionalFailureCode.InvalidResponse,
            ["commitFailed"] = TransactionalFailureCode.CommitFailed, ["verificationFailed"] = TransactionalFailureCode.VerificationFailed,
            ["rollbackFailed"] = TransactionalFailureCode.RollbackFailed, ["evidenceInvalid"] = TransactionalFailureCode.EvidenceInvalid,
            ["retryMonotonicClockFailed"] = TransactionalFailureCode.RetryMonotonicClockFailed,
            ["retryMonotonicClockMovedBackwards"] = TransactionalFailureCode.RetryMonotonicClockMovedBackwards,
            ["retryElapsedOverflow"] = TransactionalFailureCode.RetryElapsedOverflow
        };
}
