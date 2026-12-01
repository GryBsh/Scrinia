using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scrinia.Core;
using Scrinia.Core.Bundles;
using Scrinia.Core.Encoding;
using Scrinia.Core.Models;

namespace Scrinia.Core.Configuration;

public enum SharedBaseAvailability
{
    [JsonStringEnumMemberName("available")]
    Available,
    [JsonStringEnumMemberName("unavailable")]
    Unavailable,
    [JsonStringEnumMemberName("stale")]
    Stale,
    [JsonStringEnumMemberName("conflicted")]
    Conflicted
}

public enum SharedMutationCertainty
{
    Applied,
    None,
    Unknown,
}

public sealed record SharedBaseIdentity
{
    public required string BaseName { get; init; }
    public required string RegisteredRoot { get; init; }

    public static SharedBaseIdentity From(SharedBaseEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!SharedBaseRegistry.IsCanonicalName(entry.Name))
            throw new ArgumentException("The shared base entry must have a canonical name.", nameof(entry));
        if (!Path.IsPathFullyQualified(entry.Root) || !Directory.Exists(entry.Root))
            throw new ArgumentException("The shared base root must be an existing absolute directory.", nameof(entry));

        string canonicalRoot = PathContainment.ResolveCanonical(entry.Root);
        if (string.Equals(Path.GetFileName(canonicalRoot), ".scrinia", StringComparison.OrdinalIgnoreCase) ||
            !PathContainment.IsWithin(canonicalRoot, Path.Combine(canonicalRoot, ".scrinia")))
            throw new ArgumentException("The shared base root is unsafe.", nameof(entry));

        return new SharedBaseIdentity
        {
            BaseName = entry.Name,
            RegisteredRoot = canonicalRoot,
        };
    }
}

public sealed record SharedBaseSnapshot
{
    public required SharedBaseIdentity Identity { get; init; }
    public string? Generation { get; init; }
    public string? Fingerprint { get; init; }
    public SharedBaseAvailability Availability { get; init; } = SharedBaseAvailability.Unavailable;
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<string> AuthoritativeFiles { get; init; } = [];
    public IReadOnlyList<SharedDurableEntry> Entries { get; init; } = [];
    internal IReadOnlyList<SharedMemorySnapshot> Memories { get; init; } = [];
}

public sealed record SharedRefreshValidation(bool Succeeded, SharedBaseSnapshot Snapshot);

public interface ISharedBaseRuntimeFactory
{
    SharedBaseRuntime Open(SharedBaseEntry entry);
}

public interface ISharedBaseRuntime
{
    string BaseName { get; }
    string RegisteredRoot { get; }
    SharedBaseSnapshot Snapshot { get; }
    SharedBaseOperationLease AcquireReadLease();
    SharedBaseMutationLease AcquireMutationLease();
    SharedBaseRefreshLease AcquireRefreshLease();
    SharedMutationPreflight RevalidateBeforeMutation(string? canonicalPath, string? canonicalDestination);
    SharedMutationCommit CommitMutation(SharedMutationPlan plan);
    SharedRefreshCommit Refresh();
}

public sealed class SharedBaseRuntimeFactory : ISharedBaseRuntimeFactory
{
    private readonly ConcurrentDictionary<SharedBaseIdentity, SharedBaseRuntime> _runtimes = new(SharedBaseIdentityComparer.Instance);

    public SharedBaseRuntime Open(SharedBaseEntry entry)
    {
        SharedBaseIdentity identity = SharedBaseIdentity.From(entry);
        return _runtimes.GetOrAdd(identity, static key => new SharedBaseRuntime(key));
    }
}

internal sealed class SharedBaseIdentityComparer : IEqualityComparer<SharedBaseIdentity>
{
    public static SharedBaseIdentityComparer Instance { get; } = new();

    public bool Equals(SharedBaseIdentity? left, SharedBaseIdentity? right) =>
        ReferenceEquals(left, right) || left is not null && right is not null &&
        string.Equals(left.BaseName, right.BaseName, StringComparison.Ordinal) &&
        string.Equals(left.RegisteredRoot, right.RegisteredRoot, PathIdentityComparison);

    public int GetHashCode(SharedBaseIdentity identity) =>
        HashCode.Combine(
            StringComparer.Ordinal.GetHashCode(identity.BaseName),
            PathComparer.GetHashCode(identity.RegisteredRoot));

    private static StringComparison PathIdentityComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

public sealed class SharedBaseRuntime : ISharedBaseRuntime, IDisposable
{
    private readonly ReaderWriterLockSlim _generationGate = new(LockRecursionPolicy.NoRecursion);
    private readonly SharedBaseIdentity _identity;
    private SharedBaseSnapshot _snapshot;
    internal FileMemoryStore Store { get; }

    internal SharedBaseRuntime(SharedBaseIdentity identity)
    {
        _identity = identity;
        Store = FileMemoryStore.CreateShared(identity.RegisteredRoot);
        _snapshot = new SharedBaseSnapshot { Identity = identity };
        try
        {
            using WorkspaceLease admission = Store.EnterSharedRead();
            RefreshSnapshot();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // Core callers may establish identity before a store exists. Missing storage stays
            // unavailable without materialization; the host separately requires its policy block.
            _snapshot = _snapshot with { Warnings = [exception.GetType().Name] };
        }
    }

    public string BaseName => _identity.BaseName;
    public string RegisteredRoot => _identity.RegisteredRoot;
    public SharedBaseSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public SharedBaseOperationLease AcquireReadLease()
    {
        WorkspaceLease admission = Store.EnterSharedRead();
        try { _generationGate.EnterReadLock(); }
        catch { admission.Dispose(); throw; }
        return new SharedBaseOperationLease(() => { _generationGate.ExitReadLock(); admission.Dispose(); });
    }

    public SharedBaseMutationLease AcquireMutationLease() => AcquireMutationLease(personaDeletion: false, CancellationToken.None);

    internal SharedBaseMutationLease AcquireMutationLease(bool personaDeletion, CancellationToken ct)
    {
        WorkspaceLease admission = personaDeletion ? LegacyPersonaInventory.EnterDeletion(Store, ct) : Store.EnterWorkspaceMutation(ct: ct);
        try { _generationGate.EnterWriteLock(); }
        catch { admission.Dispose(); throw; }
        return new SharedBaseMutationLease(() => { _generationGate.ExitWriteLock(); admission.Dispose(); }, admission);
    }

    public SharedBaseRefreshLease AcquireRefreshLease()
    {
        WorkspaceLease admission = Store.EnterSharedRead();
        try { _generationGate.EnterWriteLock(); }
        catch { admission.Dispose(); throw; }
        return new SharedBaseRefreshLease(() => { _generationGate.ExitWriteLock(); admission.Dispose(); });
    }

    public SharedMutationPreflight RevalidateBeforeMutation(string? canonicalPath, string? canonicalDestination)
    {
        SharedBaseSnapshot snapshot = Snapshot;
        if (snapshot.Availability is not SharedBaseAvailability.Available)
            return Unsafe(snapshot, canonicalPath, canonicalDestination, "SHARED_BASE_STALE");
        if (!IsRegisteredRootStillCanonical())
            return Unsafe(snapshot, canonicalPath, canonicalDestination, "SHARED_BASE_UNSAFE_PATH");
        if (!AreTargetsContained(canonicalPath, canonicalDestination))
            return Unsafe(snapshot, canonicalPath, canonicalDestination, "SHARED_BASE_UNSAFE_PATH");

        string currentFingerprint;
        try
        {
            currentFingerprint = Fingerprint(_identity.RegisteredRoot);
        }
        catch (ArgumentException)
        {
            return Unsafe(snapshot, canonicalPath, canonicalDestination, "SHARED_BASE_UNSAFE_PATH");
        }
        return string.Equals(currentFingerprint, snapshot.Fingerprint, StringComparison.Ordinal)
            ? new() { Identity = _identity, Snapshot = snapshot, CanonicalPath = canonicalPath, CanonicalDestination = canonicalDestination, IsSafe = true }
            : Unsafe(snapshot, canonicalPath, canonicalDestination, "SHARED_BASE_STALE");
    }

    public SharedMutationCommit CommitMutation(SharedMutationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new SharedMutationCommit
        {
            Identity = _identity,
            Mutation = SharedMutationCertainty.None,
            Generation = Snapshot.Generation,
            Manifest = [],
        };
    }

    public SharedMutationCommit CommitMutation(SharedMutationPlan plan, Action durableMutation)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(durableMutation);
        using SharedBaseMutationLease lease = AcquireMutationLease();
        return CommitMutationUnderLease(plan, durableMutation);
    }

    internal SharedMutationCommit CommitMutationUnderLease(SharedMutationPlan plan, Action durableMutation)
    {
        SharedMutationPreflight preflight = RevalidateBeforeMutation(plan.CanonicalPath, plan.CanonicalDestination);
        if (!preflight.IsSafe)
            return new() { Identity = _identity, Mutation = SharedMutationCertainty.None, Generation = Snapshot.Generation, Manifest = [], ErrorCode = preflight.ErrorCode };

        try
        {
            durableMutation();
        }
        catch (SharedOperationException exception) when (exception.Mutation == SharedMutationCertainty.None)
        {
            return new() { Identity = _identity, Mutation = SharedMutationCertainty.None, Generation = Snapshot.Generation,
                ErrorCode = exception.Code };
        }
        catch
        {
            Publish(Snapshot with { Availability = SharedBaseAvailability.Stale });
            return new() { Identity = _identity, Mutation = SharedMutationCertainty.Unknown, Generation = Snapshot.Generation, Manifest = SharedManifest.Create(plan.AuthoritativeFiles) };
        }

        SharedRefreshValidation validation = RefreshSnapshot(rejectNewWarnings: true);
        return new()
        {
            Identity = _identity,
            Mutation = validation.Succeeded ? SharedMutationCertainty.Applied : SharedMutationCertainty.Unknown,
            Generation = validation.Snapshot.Generation,
            Manifest = SharedManifest.Create(plan.AuthoritativeFiles)
        };
    }

    public SharedRefreshCommit Refresh()
    {
        using SharedBaseRefreshLease lease = AcquireRefreshLease();
        string? previousGeneration = Snapshot.Generation;
        RefreshSnapshot();
        return new() { Identity = _identity, PreviousGeneration = previousGeneration, Snapshot = Snapshot };
    }

    public static string Fingerprint(string registeredRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(registeredRoot);
        string inventoryRoot = Path.Combine(registeredRoot, ".scrinia");
        if (!Directory.Exists(inventoryRoot))
            throw new DirectoryNotFoundException(inventoryRoot);
        if ((File.GetAttributes(inventoryRoot) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("The shared store directory cannot be a reparse point.", nameof(registeredRoot));

        var files = EnumerateAuthoritativeFiles(inventoryRoot, registeredRoot)
            .OrderBy(item => System.Text.Encoding.UTF8.GetBytes(item.Path), ByteArrayComparer.Instance)
            .ToArray();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[8];
        foreach ((string relativePath, string fullPath) in files)
        {
            if (!PathContainment.IsWithin(registeredRoot, fullPath))
                throw new ArgumentException("An authoritative file resolves outside the registered root.", nameof(registeredRoot));
            byte[] pathBytes = System.Text.Encoding.UTF8.GetBytes(relativePath);
            BinaryPrimitives.WriteInt64BigEndian(length, pathBytes.Length);
            hash.AppendData(length);
            hash.AppendData(pathBytes);
            byte[] content = File.ReadAllBytes(fullPath);
            BinaryPrimitives.WriteInt64BigEndian(length, content.Length);
            hash.AppendData(length);
            hash.AppendData(content);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    internal static void ValidateTopology(string registeredRoot)
    {
        try
        {
            string directory = Path.Combine(registeredRoot, ".scrinia");
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("The shared store directory cannot be a reparse point.", nameof(registeredRoot));
            // Enumerate names and attributes only; authoritative bytes are read after workspace admission.
            _ = EnumerateAuthoritativeFiles(directory, registeredRoot).Count();
        }
        catch (ArgumentException) { throw new SharedOperationException("SHARED_BASE_UNSAFE_PATH"); }
    }

    private static IEnumerable<(string Path, string FullPath)> EnumerateAuthoritativeFiles(string inventoryRoot, string registeredRoot)
    {
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(inventoryRoot);

        while (pendingDirectories.Count > 0)
        {
            string directory = pendingDirectories.Pop();
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("A shared-base descendant cannot be a symbolic link, junction, or reparse point.", nameof(registeredRoot));

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pendingDirectories.Push(path);
                    continue;
                }

                string relativePath = Path.GetRelativePath(inventoryRoot, path).Replace('\\', '/');
                if (IsAuthoritative(relativePath))
                {
                    // Unix FIFOs and sockets have neither Directory nor ReparsePoint attributes.
                    // Classify without opening before any snapshot or fingerprint reads bytes.
                    try { RecoveryFileType.RequireRegularFile(path); }
                    catch (InvalidDataException exception)
                    {
                        throw new ArgumentException("An authoritative shared-base descendant must be a regular file.", nameof(registeredRoot), exception);
                    }
                    yield return (relativePath, path);
                }
            }
        }
    }

    public static bool IsAuthoritative(string relativePath)
    {
        string normalizedPath = relativePath.Replace('\\', '/').Trim('/');
        return normalizedPath is not "config.json" and not ".gitignore" && !SharedClassifier.IsExcludedFromFingerprint(normalizedPath);
    }

    internal SharedRefreshValidation RefreshSnapshot(bool rejectNewWarnings = false)
    {
        SharedBaseSnapshot previousSnapshot = Snapshot;
        try
        {
            if (!IsRegisteredRootStillCanonical())
                throw new ArgumentException("The registered root no longer resolves to the opened root.");
            string fingerprint = Fingerprint(_identity.RegisteredRoot);
            DurableScanResult scan = DurableInventory.Scan(_identity.RegisteredRoot);
            IReadOnlyList<SharedMemorySnapshot> memories = scan.HasConflict ? []
                : SharedMemoryOperations.Capture(_identity.RegisteredRoot, scan.Entries);
            string inventoryRoot = Path.Combine(_identity.RegisteredRoot, ".scrinia");
            string[] files = Directory.EnumerateFiles(inventoryRoot, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(inventoryRoot, path).Replace('\\', '/'))
                .Where(IsAuthoritative)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            var snapshot = new SharedBaseSnapshot
            {
                Identity = _identity,
                Generation = scan.HasConflict ? previousSnapshot.Generation : fingerprint,
                Fingerprint = fingerprint,
                Availability = scan.HasConflict ? SharedBaseAvailability.Conflicted : SharedBaseAvailability.Available,
                Warnings = scan.Warnings,
                AuthoritativeFiles = files,
                Entries = scan.HasConflict ? [] : scan.Entries,
                Memories = memories,
            };
            if (rejectNewWarnings && snapshot.Warnings.Except(previousSnapshot.Warnings, StringComparer.Ordinal).Any())
            {
                snapshot = previousSnapshot with { Availability = SharedBaseAvailability.Stale, Warnings = snapshot.Warnings };
                Publish(snapshot);
                return new SharedRefreshValidation(false, snapshot);
            }
            Publish(snapshot);
            return new SharedRefreshValidation(!scan.HasConflict, snapshot);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            var snapshot = new SharedBaseSnapshot { Identity = _identity, Availability = SharedBaseAvailability.Unavailable, Warnings = [exception.GetType().Name] };
            Publish(snapshot);
            return new SharedRefreshValidation(false, snapshot);
        }
    }

    private bool AreTargetsContained(string? canonicalPath, string? canonicalDestination) =>
        AreTargetContained(canonicalPath) && AreTargetContained(canonicalDestination);

    private bool IsRegisteredRootStillCanonical()
    {
        try
        {
            string canonicalRoot = PathContainment.ResolveCanonical(_identity.RegisteredRoot);
            return string.Equals(canonicalRoot, _identity.RegisteredRoot,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private bool AreTargetContained(string? target)
    {
        if (target is null || !Path.IsPathFullyQualified(target))
            return true;
        return PathContainment.IsWithin(_identity.RegisteredRoot, target);
    }

    private SharedMutationPreflight Unsafe(SharedBaseSnapshot snapshot, string? path, string? destination, string code) =>
        new() { Identity = _identity, Snapshot = snapshot, CanonicalPath = path, CanonicalDestination = destination, IsSafe = false, ErrorCode = code };

    private sealed class ByteArrayComparer : IComparer<byte[]>
    {
        public static ByteArrayComparer Instance { get; } = new();
        public int Compare(byte[]? left, byte[]? right)
        {
            if (ReferenceEquals(left, right)) return 0;
            if (left is null) return -1;
            if (right is null) return 1;
            int length = Math.Min(left.Length, right.Length);
            for (int index = 0; index < length; index++)
            {
                int result = left[index].CompareTo(right[index]);
                if (result != 0) return result;
            }
            return left.Length.CompareTo(right.Length);
        }
    }

    internal void Publish(SharedBaseSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Identity != _identity)
            throw new ArgumentException("The snapshot belongs to a different shared base.", nameof(snapshot));
        Volatile.Write(ref _snapshot, snapshot);
    }

    public void Dispose() { Store.Dispose(); _generationGate.Dispose(); }
}

internal sealed record DurableScanResult(
    IReadOnlyList<SharedDurableEntry> Entries,
    IReadOnlyList<string> Warnings,
    bool HasConflict);

internal static class DurableInventory
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static DurableScanResult Scan(string root)
    {
        string durableRoot = Path.Combine(root, ".scrinia");
        var entries = new List<SharedDurableEntry>();
        var warnings = new List<string>();
        bool conflict = false;

        foreach (string fullPath in Directory.EnumerateFiles(durableRoot, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(durableRoot, fullPath).Replace('\\', '/');
            if (!SharedBaseRuntime.IsAuthoritative(relative)) continue;
            byte[] bytes = File.ReadAllBytes(fullPath);
            if (SharedConflictScanner.HasOrderedMarkerTriplet(bytes)) conflict = true;

            if (relative.StartsWith("memories/", StringComparison.Ordinal) && relative.EndsWith(".meta.json", StringComparison.Ordinal))
            {
                InspectMemorySidecar(fullPath, relative, entries, warnings);
                continue;
            }
            if (relative.StartsWith("memories/", StringComparison.Ordinal) && relative.EndsWith(".nmp2", StringComparison.Ordinal) &&
                !File.Exists(fullPath[..^".nmp2".Length] + ".meta.json"))
            {
                string logical = "/" + relative["memories/".Length..^".nmp2".Length];
                AddUnavailable(entries, warnings, logical, relative, "SHARED_ENTRY_CORRUPT");
                continue;
            }
            if (relative.StartsWith("skills/", StringComparison.Ordinal) && relative.EndsWith(".md", StringComparison.Ordinal))
            {
                InspectFileEntity(fullPath, relative, "/skill/", entries, warnings, isSkill: true);
                continue;
            }
            if (relative.StartsWith("agent/", StringComparison.Ordinal) && relative.EndsWith(".md", StringComparison.Ordinal))
                InspectFileEntity(fullPath, relative, "/agent/", entries, warnings, isSkill: false);
        }

        return new(entries, warnings, conflict);
    }

    private static void InspectMemorySidecar(string path, string relative, List<SharedDurableEntry> entries, List<string> warnings)
    {
        string physicalPath = "/" + relative["memories/".Length..^".meta.json".Length];
        bool physicalPersona = LegacyPersonaInventory.IsPersona(physicalPath);
        string fallback = physicalPersona ? physicalPath : "/" + Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path));
        string bodyPath = path[..^".meta.json".Length] + ".nmp2";
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
            JsonElement root = document.RootElement;
            string? address = ReadString(root, "address");
            string? artifactKey = ReadString(root, "artifactKey");
            if ((physicalPersona || (address is not null && LegacyPersonaInventory.IsPersona(address))) &&
                !string.Equals(address, physicalPath, StringComparison.OrdinalIgnoreCase))
            {
                AddUnavailable(entries, warnings, physicalPath, relative, "SHARED_ENTRY_CORRUPT");
                return;
            }
            string visiblePath = string.IsNullOrWhiteSpace(address) ? fallback : address;
            if (string.IsNullOrWhiteSpace(address) || string.IsNullOrWhiteSpace(artifactKey) || !File.Exists(bodyPath))
            {
                AddUnavailable(entries, warnings, visiblePath, relative, "SHARED_ENTRY_CORRUPT");
                return;
            }

            ArtifactEntry entry = JsonSerializer.Deserialize(File.ReadAllBytes(path), SharedDurableJsonContext.Default.ArtifactEntry)
                ?? throw new JsonException("The memory sidecar is null.");
            if (entry.Address.Kind != MemoryAddressKind.Persistent)
                throw new ArgumentException("A shared memory sidecar must contain a persistent address.");
            _ = PathParser.Parse(entry.Address.Value, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            byte[] body = File.ReadAllBytes(bodyPath);
            string text = StrictUtf8.GetString(body);
            if (!Nmp2Strategy.Instance.RecognizesNmp2Prefix(text))
            {
                AddUnavailable(entries, warnings, visiblePath, relative, text.StartsWith("NMP/", StringComparison.Ordinal) ? "SHARED_FORMAT_UNSUPPORTED" : "SHARED_ENTRY_CORRUPT");
                return;
            }
            _ = Nmp2Strategy.Instance.Decode(text);
            int? version = ReadInt(root, "v");
            Add(entries, visiblePath, relative, version is > 1 ? SharedDurableAvailability.ReadOnly : SharedDurableAvailability.ReadWrite);
        }
        catch (JsonException) { AddUnavailable(entries, warnings, fallback, relative, "SHARED_ENTRY_CORRUPT"); }
        catch (InvalidOperationException) { AddUnavailable(entries, warnings, fallback, relative, "SHARED_ENTRY_CORRUPT"); }
        catch (DecoderFallbackException) { AddUnavailable(entries, warnings, fallback, relative, "SHARED_ENTRY_CORRUPT"); }
        catch (Exception exception) when (exception is InvalidDataException or FormatException or ArgumentException or OverflowException)
        { AddUnavailable(entries, warnings, fallback, relative, "SHARED_ENTRY_CORRUPT"); }
    }

    private static void InspectFileEntity(string path, string relative, string prefix, List<SharedDurableEntry> entries, List<string> warnings, bool isSkill)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string logicalPath = prefix + name;
        try
        {
            _ = StrictUtf8.GetString(File.ReadAllBytes(path));
            int? version = null;
            string metadata = Path.ChangeExtension(path, ".meta.json");
            if (File.Exists(metadata))
            {
                try
                {
                    byte[] data = File.ReadAllBytes(metadata);
                    version = isSkill
                        ? JsonSerializer.Deserialize(data, FileEntityJsonContext.Default.SkillFileMeta)?.SchemaVersion
                        : JsonSerializer.Deserialize(data, FileEntityJsonContext.Default.AgentFileMeta)?.SchemaVersion;
                }
                catch (JsonException) { /* malformed file-entity metadata is intentionally absent */ }
            }
            Add(entries, logicalPath, relative, version is > 1 ? SharedDurableAvailability.ReadOnly : SharedDurableAvailability.ReadWrite);
        }
        catch (DecoderFallbackException) { AddUnavailable(entries, warnings, logicalPath, relative, "SHARED_ENTRY_CORRUPT"); }
        catch (IOException) { AddUnavailable(entries, warnings, logicalPath, relative, "SHARED_ENTRY_CORRUPT"); }
    }

    private static string? ReadString(JsonElement root, string name) => FindProperty(root, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static int? ReadInt(JsonElement root, string name) => FindProperty(root, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int result) ? result : null;
    private static JsonElement? FindProperty(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (JsonProperty property in root.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return null;
    }
    private static void Add(List<SharedDurableEntry> entries, string path, string relative, SharedDurableAvailability availability) => entries.Add(new(path, relative, availability));
    private static void AddUnavailable(List<SharedDurableEntry> entries, List<string> warnings, string path, string relative, string code)
    { entries.Add(new(path, relative, SharedDurableAvailability.Unavailable, code)); warnings.Add($"{code}:{path}"); }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ArtifactEntry))]
[JsonSerializable(typeof(string[]))]
internal partial class SharedDurableJsonContext : JsonSerializerContext;

public abstract class SharedBaseLease : IDisposable
{
    private Action? _release;

    protected SharedBaseLease(Action release) => _release = release ?? throw new ArgumentNullException(nameof(release));

    public void Dispose()
    {
        Interlocked.Exchange(ref _release, null)?.Invoke();
        GC.SuppressFinalize(this);
    }
}

public sealed class SharedBaseOperationLease : SharedBaseLease
{
    internal SharedBaseOperationLease(Action release) : base(release) { }
}

public sealed class SharedBaseMutationLease : SharedBaseLease
{
    internal SharedBaseMutationLease(Action release, WorkspaceLease admission) : base(release) { Admission = admission; }
    internal WorkspaceLease Admission { get; }
}

public sealed class SharedBaseRefreshLease : SharedBaseLease
{
    internal SharedBaseRefreshLease(Action release) : base(release) { }
}

public sealed record SharedMutationPreflight
{
    public required SharedBaseIdentity Identity { get; init; }
    public required SharedBaseSnapshot Snapshot { get; init; }
    public string? CanonicalPath { get; init; }
    public string? CanonicalDestination { get; init; }
    public bool IsSafe { get; init; }
    public string? ErrorCode { get; init; }
}

public sealed record SharedMutationPlan
{
    public required SharedBaseIdentity Identity { get; init; }
    public string? CanonicalPath { get; init; }
    public string? CanonicalDestination { get; init; }
    public IReadOnlyList<string> AuthoritativeFiles { get; init; } = [];
}

public sealed record SharedMutationCommit
{
    public required SharedBaseIdentity Identity { get; init; }
    public SharedMutationCertainty Mutation { get; init; }
    public string? Generation { get; init; }
    public IReadOnlyList<string> Manifest { get; init; } = [];
    internal string? ErrorCode { get; init; }
}

public sealed record SharedRefreshCommit
{
    public required SharedBaseIdentity Identity { get; init; }
    public string? PreviousGeneration { get; init; }
    public required SharedBaseSnapshot Snapshot { get; init; }
}
