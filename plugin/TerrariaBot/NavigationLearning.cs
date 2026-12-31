using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FakePlayer;

internal sealed class NavigationLandingMemory
{
    public float CenterX { get; set; }
    public float FootY { get; set; }
    public bool IsSafeSurface { get; set; }
    public int Successes { get; set; }
    public int Failures { get; set; }
    public DateTime LastSuccessUtc { get; set; }
    public DateTime LastFailureUtc { get; set; }
    public string LastFailureReason { get; set; } = "";
    public float FailureCenterX { get; set; }
    public float FailureFootY { get; set; }
}

internal sealed class NavigationTransitionMemory
{
    public int Successes { get; set; }
    public int Failures { get; set; }
    public DateTime LastSuccessUtc { get; set; }
    public DateTime LastFailureUtc { get; set; }
    public string LastFailureReason { get; set; } = "";
    public float FailureCenterX { get; set; }
    public float FailureFootY { get; set; }
}

internal sealed class NavigationFrontierMemory
{
    public int Attempts { get; set; }
    public int Failures { get; set; }
    public int Visits { get; set; }
    public DateTime LastAttemptUtc { get; set; }
    public DateTime LastFailureUtc { get; set; }
    public DateTime LastVisitedUtc { get; set; }
}

internal sealed class NavigationExplorationMemory
{
    public int SelectionOriginX { get; set; }
    public int SelectionOriginY { get; set; }
    public bool HasSelectionOrigin { get; set; }
    public int LastDirectionX { get; set; }
    public int LastDirectionY { get; set; }
    public int ConsecutiveDirectionVisits { get; set; }
    public DateTime LastDirectionUtc { get; set; }
    public int LastObservedX { get; set; }
    public int LastObservedY { get; set; }
    public DateTime LastObservedUtc { get; set; }
}

internal sealed class NavigationTripMemory
{
    public string OrderKind { get; set; } = "";
    public int TargetX { get; set; }
    public int TargetY { get; set; }
    public long LastOrderSequence { get; set; }
    public float StartDistancePixels { get; set; }
    public float BestDistancePixels { get; set; }
    public float BestCenterX { get; set; }
    public float BestFootY { get; set; }
    public float LastCheckpointCenterX { get; set; }
    public float LastCheckpointFootY { get; set; }
    public int ConfirmedWaypoints { get; set; }
    public int CompletedSegments { get; set; }
    public int ReplanCount { get; set; }
    public int RecoveryCount { get; set; }
    public int BlockedCount { get; set; }
    public bool IsCompleted { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime LastProgressUtc { get; set; }
    public DateTime LastCheckpointUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

internal readonly record struct NavigationTripProgress(
    string OrderKind, int TargetX, int TargetY, long LastOrderSequence,
    float StartDistancePixels, float BestDistancePixels,
    float BestCenterX, float BestFootY,
    float LastCheckpointCenterX, float LastCheckpointFootY,
    int ConfirmedWaypoints, int CompletedSegments,
    int ReplanCount, int RecoveryCount, int BlockedCount,
    bool IsCompleted,
    DateTime StartedUtc, DateTime LastProgressUtc,
    DateTime LastCheckpointUtc, DateTime UpdatedUtc);

internal sealed class NavigationSafeSpotMemory
{
    public float CenterX { get; set; }
    public float FootY { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

internal readonly record struct NavigationSafeSpot(
    float CenterX, float FootY, DateTime UpdatedUtc,
    int Successes = 0, int Failures = 0);

internal readonly record struct NavigationFailureEvidence(
    string Reason, float CenterX, float FootY, DateTime OccurredUtc);

internal sealed class NavigationLearningDocument
{
    public int SchemaVersion { get; set; } = 1;
    public string WorldKey { get; set; } = "";
    public Dictionary<string, NavigationLandingMemory> Landings { get; set; } = new();
    public Dictionary<string, NavigationTransitionMemory> Transitions { get; set; } = new();
    public Dictionary<string, NavigationFrontierMemory> Frontiers { get; set; } = new();
    public NavigationExplorationMemory Exploration { get; set; } = new();
    public NavigationTripMemory? ActiveTrip { get; set; }
    public NavigationSafeSpotMemory? LastSafeSpot { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime LastSavedUtc { get; set; }
}

internal readonly record struct NavigationFrontierCandidate(int X, int Y, double Score);

internal sealed class NavigationLearningSnapshot
{
    private readonly Dictionary<string, NavigationLandingMemory> _landings;
    private readonly Dictionary<string, NavigationTransitionMemory> _transitions;

    internal NavigationLearningSnapshot(
        IReadOnlyDictionary<string, NavigationLandingMemory> landings,
        IReadOnlyDictionary<string, NavigationTransitionMemory> transitions)
    {
        _landings = landings.ToDictionary(
            pair => pair.Key,
            pair => new NavigationLandingMemory
            {
                CenterX = pair.Value.CenterX,
                FootY = pair.Value.FootY,
                IsSafeSurface = pair.Value.IsSafeSurface,
                Successes = pair.Value.Successes,
                Failures = pair.Value.Failures,
                LastSuccessUtc = pair.Value.LastSuccessUtc,
                LastFailureUtc = pair.Value.LastFailureUtc,
                LastFailureReason = pair.Value.LastFailureReason,
                FailureCenterX = pair.Value.FailureCenterX,
                FailureFootY = pair.Value.FailureFootY
            },
            StringComparer.Ordinal);
        _transitions = transitions.ToDictionary(
            pair => pair.Key,
            pair => new NavigationTransitionMemory
            {
                Successes = pair.Value.Successes,
                Failures = pair.Value.Failures,
                LastSuccessUtc = pair.Value.LastSuccessUtc,
                LastFailureUtc = pair.Value.LastFailureUtc,
                LastFailureReason = pair.Value.LastFailureReason,
                FailureCenterX = pair.Value.FailureCenterX,
                FailureFootY = pair.Value.FailureFootY
            },
            StringComparer.Ordinal);
    }

    internal bool TryGetLandingFailureEvidence(
        float centerX, float footY, string moveKind,
        out NavigationFailureEvidence evidence)
    {
        evidence = default;
        if (!float.IsFinite(centerX) || !float.IsFinite(footY) ||
            string.IsNullOrWhiteSpace(moveKind) ||
            !_landings.TryGetValue(
                NavigationLearningStore.LandingKey(centerX, footY, moveKind),
                out NavigationLandingMemory? memory) ||
            string.IsNullOrWhiteSpace(memory.LastFailureReason) ||
            memory.LastFailureUtc == DateTime.MinValue)
            return false;

        evidence = new NavigationFailureEvidence(
            memory.LastFailureReason,
            memory.FailureCenterX,
            memory.FailureFootY,
            memory.LastFailureUtc);
        return true;
    }

    internal bool TryGetTransitionFailureEvidence(
        float fromCenterX, float fromFootY,
        float toCenterX, float toFootY,
        string moveKind,
        out NavigationFailureEvidence evidence)
    {
        evidence = default;
        if (!float.IsFinite(fromCenterX) || !float.IsFinite(fromFootY) ||
            !float.IsFinite(toCenterX) || !float.IsFinite(toFootY) ||
            string.IsNullOrWhiteSpace(moveKind))
            return false;

        string key = NavigationLearningStore.TransitionKey(
            fromCenterX, fromFootY, toCenterX, toFootY, moveKind);
        if (!_transitions.TryGetValue(key, out NavigationTransitionMemory? memory) ||
            string.IsNullOrWhiteSpace(memory.LastFailureReason) ||
            memory.LastFailureUtc == DateTime.MinValue)
            return false;

        evidence = new NavigationFailureEvidence(
            memory.LastFailureReason,
            memory.FailureCenterX,
            memory.FailureFootY,
            memory.LastFailureUtc);
        return true;
    }

    internal float GetLandingCostAdjustment(
        float centerX, float footY, string moveKind, DateTime? utcNow = null)
    {
        if (!float.IsFinite(centerX) || !float.IsFinite(footY) ||
            string.IsNullOrWhiteSpace(moveKind))
            return 0f;

        string key = NavigationLearningStore.LandingKey(centerX, footY, moveKind);
        if (!_landings.TryGetValue(key, out NavigationLandingMemory? memory))
            return 0f;

        DateTime now = utcNow ?? DateTime.UtcNow;
        float penalty = 0f;
        if (memory.Failures > 0 && memory.LastFailureUtc != DateTime.MinValue)
        {
            double ageMinutes = Math.Max(0d, (now - memory.LastFailureUtc).TotalMinutes);
            if (ageMinutes < 60d)
                penalty = Math.Min(24f, memory.Failures * 8f) *
                          (float)Math.Max(0d, 1d - ageMinutes / 60d);
        }

        float reward = 0f;
        if (memory.Successes > 0 && memory.LastSuccessUtc != DateTime.MinValue)
        {
            double ageDays = Math.Max(0d, (now - memory.LastSuccessUtc).TotalDays);
            if (ageDays < 7d)
                reward = Math.Min(4f, memory.Successes) *
                         (float)Math.Max(0d, 1d - ageDays / 7d);
        }

        return Math.Clamp(penalty - reward, -4f, 24f);
    }

    /// <summary>
    /// Failed directed transitions receive a strong but temporary detour cost.
    /// The cost never makes an invalid edge valid; it only changes which valid
    /// path A* prefers. Successes reduce the cost and old failures expire.
    /// </summary>
    internal float GetTransitionCostAdjustment(
        float fromCenterX, float fromFootY,
        float toCenterX, float toFootY,
        string moveKind, DateTime? utcNow = null)
    {
        if (!float.IsFinite(fromCenterX) || !float.IsFinite(fromFootY) ||
            !float.IsFinite(toCenterX) || !float.IsFinite(toFootY) ||
            string.IsNullOrWhiteSpace(moveKind) ||
            string.Equals(moveKind, "RunUp", StringComparison.OrdinalIgnoreCase))
            return 0f;

        string key = NavigationLearningStore.TransitionKey(
            fromCenterX, fromFootY, toCenterX, toFootY, moveKind);
        if (!_transitions.TryGetValue(key, out NavigationTransitionMemory? memory))
            return 0f;

        DateTime now = utcNow ?? DateTime.UtcNow;
        float penalty = 0f;
        if (memory.Failures > 0 && memory.LastFailureUtc != DateTime.MinValue)
        {
            double ageMinutes = Math.Max(0d, (now - memory.LastFailureUtc).TotalMinutes);
            if (ageMinutes < 45d)
            {
                float basePenalty = Math.Min(160f, 64f + Math.Max(0, memory.Failures - 1) * 24f);
                penalty = basePenalty * (float)Math.Max(0d, 1d - ageMinutes / 45d);
            }
        }

        float reward = 0f;
        if (memory.Successes > 0 && memory.LastSuccessUtc != DateTime.MinValue)
        {
            double ageDays = Math.Max(0d, (now - memory.LastSuccessUtc).TotalDays);
            if (ageDays < 7d)
                reward = Math.Min(4f, memory.Successes) *
                         (float)Math.Max(0d, 1d - ageDays / 7d);
        }

        return Math.Clamp(penalty - reward, -4f, 160f);
    }
}

/// <summary>
/// Per-bot, per-world movement experience. Only live waypoint outcomes are
/// recorded. Learned costs are bounded hints and never bypass tile collision.
/// </summary>
internal sealed class NavigationLearningStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
    private const char CacheKeySeparator = '\u001f';

    private readonly object _gate = new();
    private readonly string? _rootPath;
    // Keep separate in-memory documents for the same bot in different worlds.
    // The JSON filename also contains a stable hash of the world key.
    private readonly Dictionary<string, NavigationLearningDocument> _documents =
        new(StringComparer.OrdinalIgnoreCase);

    internal NavigationLearningStore(string? rootPath)
        => _rootPath = string.IsNullOrWhiteSpace(rootPath) ? null : Path.GetFullPath(rootPath);

    internal NavigationLearningSnapshot GetSnapshot(string botName, string worldKey)
    {
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            return new NavigationLearningSnapshot(document.Landings, document.Transitions);
        }
    }

    internal IReadOnlyList<NavigationSafeSpot> GetSafeSpots(
        string botName, string worldKey, int maxCount = 16, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        int limit = Math.Clamp(maxCount, 1, 32);
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            NavigationSafeSpot[] spots = document.Landings.Values
                .Where(memory => memory.IsSafeSurface &&
                    memory.Successes > memory.Failures &&
                    float.IsFinite(memory.CenterX) &&
                    float.IsFinite(memory.FootY) &&
                    memory.LastSuccessUtc != DateTime.MinValue &&
                    now - memory.LastSuccessUtc <= TimeSpan.FromDays(30))
                .GroupBy(memory => (
                    X: (int)MathF.Round(memory.CenterX / 8f),
                    Y: (int)MathF.Round(memory.FootY / 8f)))
                .Select(group => group
                    .OrderByDescending(memory => memory.LastSuccessUtc)
                    .ThenByDescending(memory => memory.Successes)
                    .First())
                .OrderByDescending(memory => memory.LastSuccessUtc)
                .ThenBy(memory => memory.Failures)
                .ThenByDescending(memory => memory.Successes)
                .Take(limit)
                .Select(memory => new NavigationSafeSpot(
                    memory.CenterX, memory.FootY, memory.LastSuccessUtc,
                    memory.Successes, memory.Failures))
                .ToArray();

            if (spots.Length > 0)
                return spots;

            // Backward compatibility with documents written before safe surfaces
            // were indexed individually.
            NavigationSafeSpotMemory? legacy = document.LastSafeSpot;
            if (legacy != null && float.IsFinite(legacy.CenterX) &&
                float.IsFinite(legacy.FootY) &&
                legacy.UpdatedUtc != DateTime.MinValue &&
                now - legacy.UpdatedUtc <= TimeSpan.FromDays(30))
                return [new NavigationSafeSpot(
                    legacy.CenterX, legacy.FootY, legacy.UpdatedUtc, 1, 0)];

            return Array.Empty<NavigationSafeSpot>();
        }
    }

    internal NavigationTripProgress BeginOrResumeTrip(
        string botName, string worldKey, string orderKind,
        int targetX, int targetY, long orderSequence,
        float currentCenterX, float currentFootY,
        DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(botName) ||
            string.IsNullOrWhiteSpace(orderKind) ||
            !float.IsFinite(currentCenterX) || !float.IsFinite(currentFootY))
            return default;

        DateTime now = utcNow ?? DateTime.UtcNow;
        float targetCenterX = targetX * 16f + 8f;
        float targetCenterY = targetY * 16f + 8f;
        float distance = Distance(currentCenterX, currentFootY, targetCenterX, targetCenterY);

        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            NavigationTripMemory? trip = document.ActiveTrip;
            bool matches = trip != null && !trip.IsCompleted &&
                string.Equals(trip.OrderKind, orderKind, StringComparison.OrdinalIgnoreCase) &&
                trip.TargetX == targetX && trip.TargetY == targetY &&
                trip.StartedUtc != DateTime.MinValue &&
                now - trip.UpdatedUtc <= TimeSpan.FromHours(12);
            if (!matches)
            {
                trip = new NavigationTripMemory
                {
                    OrderKind = orderKind.Trim().ToLowerInvariant(),
                    TargetX = targetX,
                    TargetY = targetY,
                    LastOrderSequence = orderSequence,
                    StartDistancePixels = distance,
                    BestDistancePixels = distance,
                    BestCenterX = currentCenterX,
                    BestFootY = currentFootY,
                    LastCheckpointCenterX = currentCenterX,
                    LastCheckpointFootY = currentFootY,
                    StartedUtc = now,
                    LastProgressUtc = now,
                    LastCheckpointUtc = now,
                    UpdatedUtc = now
                };
                document.ActiveTrip = trip;
            }
            else
            {
                trip!.LastOrderSequence = orderSequence;
                trip.UpdatedUtc = now;
                UpdateTripBestProgress(trip, currentCenterX, currentFootY, distance, now);
            }

            SaveIfDueLocked(botName, document, now, force: false);
            return ToTripProgress(trip!);
        }
    }

    internal bool TryGetTripProgress(
        string botName, string worldKey, out NavigationTripProgress progress)
    {
        lock (_gate)
        {
            NavigationTripMemory? trip = GetDocumentLocked(botName, worldKey).ActiveTrip;
            if (trip == null)
            {
                progress = default;
                return false;
            }
            progress = ToTripProgress(trip);
            return true;
        }
    }

    internal void RecordTripObservation(
        string botName, string worldKey, long orderSequence,
        float currentCenterX, float currentFootY,
        bool confirmedWaypoint = false, bool completedSegment = false,
        bool replanned = false, bool recovered = false,
        DateTime? utcNow = null)
    {
        if (!float.IsFinite(currentCenterX) || !float.IsFinite(currentFootY))
            return;
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            NavigationTripMemory? trip = document.ActiveTrip;
            if (trip == null || trip.IsCompleted ||
                trip.LastOrderSequence != orderSequence)
                return;

            float targetCenterX = trip.TargetX * 16f + 8f;
            float targetCenterY = trip.TargetY * 16f + 8f;
            float distance = Distance(currentCenterX, currentFootY, targetCenterX, targetCenterY);
            UpdateTripBestProgress(trip, currentCenterX, currentFootY, distance, now);

            if (confirmedWaypoint)
                trip.ConfirmedWaypoints = Math.Min(1_000_000, trip.ConfirmedWaypoints + 1);
            if (replanned)
                trip.ReplanCount = Math.Min(100_000, trip.ReplanCount + 1);
            if (recovered)
                trip.RecoveryCount = Math.Min(100_000, trip.RecoveryCount + 1);

            if (completedSegment)
            {
                float checkpointDistance = Distance(
                    currentCenterX, currentFootY,
                    trip.LastCheckpointCenterX, trip.LastCheckpointFootY);
                if (checkpointDistance >= 64f)
                {
                    trip.CompletedSegments = Math.Min(100_000, trip.CompletedSegments + 1);
                    trip.LastCheckpointCenterX = currentCenterX;
                    trip.LastCheckpointFootY = currentFootY;
                    trip.LastCheckpointUtc = now;
                }
            }

            trip.UpdatedUtc = now;
            SaveIfDueLocked(botName, document, now, force: false);
        }
    }

    internal void MarkTripBlocked(
        string botName, string worldKey, long orderSequence, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            NavigationTripMemory? trip = document.ActiveTrip;
            if (trip == null || trip.IsCompleted || trip.LastOrderSequence != orderSequence)
                return;
            trip.BlockedCount = Math.Min(100_000, trip.BlockedCount + 1);
            trip.UpdatedUtc = now;
            SaveIfDueLocked(botName, document, now, force: false);
        }
    }

    internal void CompleteTrip(
        string botName, string worldKey, long orderSequence, DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            NavigationTripMemory? trip = document.ActiveTrip;
            if (trip == null || trip.LastOrderSequence != orderSequence || trip.IsCompleted)
                return;
            trip.IsCompleted = true;
            trip.UpdatedUtc = now;
            SaveIfDueLocked(botName, document, now, force: false);
        }
    }

    private static void UpdateTripBestProgress(
        NavigationTripMemory trip, float centerX, float footY,
        float distance, DateTime now)
    {
        if (!float.IsFinite(distance))
            return;
        if (distance <= trip.BestDistancePixels - 16f ||
            trip.LastProgressUtc == DateTime.MinValue)
        {
            trip.BestDistancePixels = distance;
            trip.BestCenterX = centerX;
            trip.BestFootY = footY;
            trip.LastProgressUtc = now;
        }
    }

    private static float Distance(float x1, float y1, float x2, float y2)
    {
        float dx = x2 - x1;
        float dy = y2 - y1;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static NavigationTripProgress ToTripProgress(NavigationTripMemory trip)
        => new(
            trip.OrderKind, trip.TargetX, trip.TargetY, trip.LastOrderSequence,
            trip.StartDistancePixels, trip.BestDistancePixels,
            trip.BestCenterX, trip.BestFootY,
            trip.LastCheckpointCenterX, trip.LastCheckpointFootY,
            trip.ConfirmedWaypoints, trip.CompletedSegments,
            trip.ReplanCount, trip.RecoveryCount, trip.BlockedCount,
            trip.IsCompleted,
            trip.StartedUtc, trip.LastProgressUtc,
            trip.LastCheckpointUtc, trip.UpdatedUtc);

    internal bool TryGetLastSafeSpot(
        string botName, string worldKey, out NavigationSafeSpot safeSpot)
    {
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            NavigationSafeSpotMemory? memory = document.LastSafeSpot;
            if (memory == null || !float.IsFinite(memory.CenterX) ||
                !float.IsFinite(memory.FootY) || memory.UpdatedUtc == DateTime.MinValue ||
                DateTime.UtcNow - memory.UpdatedUtc > TimeSpan.FromDays(30))
            {
                safeSpot = default;
                return false;
            }

            safeSpot = new NavigationSafeSpot(
                memory.CenterX, memory.FootY, memory.UpdatedUtc, 1, 0);
            return true;
        }
    }

    internal void RecordLandingOutcome(
        string botName, string worldKey, float centerX, float footY,
        string moveKind, bool success, DateTime? utcNow = null, bool grounded = true,
        string? failureReason = null,
        float? failureCenterX = null, float? failureFootY = null)
    {
        if (string.IsNullOrWhiteSpace(botName) ||
            !float.IsFinite(centerX) || !float.IsFinite(footY) ||
            string.IsNullOrWhiteSpace(moveKind) ||
            string.Equals(moveKind, "RunUp", StringComparison.OrdinalIgnoreCase))
            return;

        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            string key = LandingKey(centerX, footY, moveKind);
            if (!document.Landings.TryGetValue(key, out NavigationLandingMemory? memory))
            {
                memory = new NavigationLandingMemory();
                document.Landings[key] = memory;
            }

            memory.CenterX = centerX;
            memory.FootY = footY;

            if (success)
            {
                memory.Successes = Math.Min(1000, memory.Successes + 1);
                memory.LastSuccessUtc = now;
                memory.Failures = Math.Max(0, memory.Failures - 1);

                if (grounded && moveKind is "Walk" or "Jump" or "Fall" or "DropThrough")
                {
                    memory.IsSafeSurface = true;
                    document.LastSafeSpot = new NavigationSafeSpotMemory
                    {
                        CenterX = centerX,
                        FootY = footY,
                        UpdatedUtc = now
                    };
                }
            }
            else
            {
                memory.Failures = Math.Min(1000, memory.Failures + 1);
                memory.LastFailureUtc = now;
                if (!string.IsNullOrWhiteSpace(failureReason))
                    memory.LastFailureReason = failureReason.Trim();
                memory.FailureCenterX = failureCenterX.HasValue &&
                    float.IsFinite(failureCenterX.Value) ? failureCenterX.Value : centerX;
                memory.FailureFootY = failureFootY.HasValue &&
                    float.IsFinite(failureFootY.Value) ? failureFootY.Value : footY;
            }

            TrimLandings(document);
            SaveIfDueLocked(botName, document, now, force: false);
        }
    }

    internal void RecordTransitionOutcome(
        string botName, string worldKey,
        float fromCenterX, float fromFootY,
        float toCenterX, float toFootY,
        string moveKind, bool success, DateTime? utcNow = null,
        string? failureReason = null,
        float? failureCenterX = null, float? failureFootY = null)
    {
        if (string.IsNullOrWhiteSpace(botName) ||
            !float.IsFinite(fromCenterX) || !float.IsFinite(fromFootY) ||
            !float.IsFinite(toCenterX) || !float.IsFinite(toFootY) ||
            string.IsNullOrWhiteSpace(moveKind) ||
            string.Equals(moveKind, "RunUp", StringComparison.OrdinalIgnoreCase))
            return;

        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            string key = TransitionKey(
                fromCenterX, fromFootY, toCenterX, toFootY, moveKind);
            if (!document.Transitions.TryGetValue(key, out NavigationTransitionMemory? memory))
            {
                memory = new NavigationTransitionMemory();
                document.Transitions[key] = memory;
            }

            if (success)
            {
                memory.Successes = Math.Min(1000, memory.Successes + 1);
                memory.LastSuccessUtc = now;
                memory.Failures = Math.Max(0, memory.Failures - 1);
            }
            else
            {
                memory.Failures = Math.Min(1000, memory.Failures + 1);
                memory.LastFailureUtc = now;
                if (!string.IsNullOrWhiteSpace(failureReason))
                    memory.LastFailureReason = failureReason.Trim();
                memory.FailureCenterX = failureCenterX.HasValue &&
                    float.IsFinite(failureCenterX.Value) ? failureCenterX.Value : fromCenterX;
                memory.FailureFootY = failureFootY.HasValue &&
                    float.IsFinite(failureFootY.Value) ? failureFootY.Value : fromFootY;
            }

            TrimTransitions(document);
            SaveIfDueLocked(botName, document, now, force: false);
        }
    }

    internal IReadOnlyList<NavigationFrontierCandidate> GetFrontierCandidates(
        string botName, string worldKey, int centerTileX, int centerTileY,
        DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            document.Exploration ??= new NavigationExplorationMemory();
            NavigationExplorationMemory exploration = document.Exploration;

            // The current observed pose is part of the explored footprint. This
            // prevents a newly selected frontier from sending the bot back to
            // its spawn point as an apparently "new" destination.
            if (exploration.LastObservedX != centerTileX ||
                exploration.LastObservedY != centerTileY ||
                exploration.LastObservedUtc == DateTime.MinValue ||
                (now - exploration.LastObservedUtc).TotalMinutes >= 30d)
            {
                string observedKey = FrontierKey(centerTileX, centerTileY);
                if (!document.Frontiers.TryGetValue(observedKey, out NavigationFrontierMemory? observed))
                {
                    observed = new NavigationFrontierMemory();
                    document.Frontiers[observedKey] = observed;
                }
                if (observed.LastVisitedUtc == DateTime.MinValue)
                    observed.LastVisitedUtc = now;
                exploration.LastObservedX = centerTileX;
                exploration.LastObservedY = centerTileY;
                exploration.LastObservedUtc = now;
            }

            // Remember the origin of this decision. When the chosen target is
            // reached, RecordFrontierVisited learns the direction of travel.
            exploration.SelectionOriginX = centerTileX;
            exploration.SelectionOriginY = centerTileY;
            exploration.HasSelectionOrigin = true;

            var recentVisited = new List<(int X, int Y, double AgeWeight)>();
            foreach (var visitedPair in document.Frontiers)
            {
                NavigationFrontierMemory visited = visitedPair.Value;
                if (visited.LastVisitedUtc == DateTime.MinValue)
                    continue;
                double ageMinutes = Math.Max(0d,
                    (now - visited.LastVisitedUtc).TotalMinutes);
                if (ageMinutes >= 120d)
                    continue;
                string[] coordinates = visitedPair.Key.Split(':');
                if (coordinates.Length != 2 ||
                    !int.TryParse(coordinates[0], out int visitedX) ||
                    !int.TryParse(coordinates[1], out int visitedY))
                    continue;
                recentVisited.Add((visitedX, visitedY, 1d - ageMinutes / 120d));
            }

            int[] radii = [12, 20, 28, 36, 44, 52, 60];
            int[] verticalOffsets = [-16, -8, 0, 8, 16];
            var candidates = new Dictionary<string, NavigationFrontierCandidate>(StringComparer.Ordinal);

            foreach (int radius in radii)
            {
                foreach (int direction in new[] { -1, 1 })
                {
                    foreach (int vertical in verticalOffsets)
                    {
                        int x = centerTileX + direction * radius;
                        int y = centerTileY + vertical;
                        string key = FrontierKey(x, y);
                        if (candidates.ContainsKey(key))
                            continue;

                        document.Frontiers.TryGetValue(key, out NavigationFrontierMemory? memory);
                        // Prefer a useful nearby exploration horizon (28 tiles),
                        // while retaining shorter probes and long candidates as fallbacks.
                        // This avoids selecting the farthest frontier before testing a
                        // smaller safe route in an unfamiliar or obstacle-dense region.
                        double score = Math.Abs(radius - 28d) * 0.5d +
                                       Math.Abs(vertical) * 0.12d;
                        if (memory != null)
                        {
                            score += Math.Min(200d, memory.Attempts * 18d);
                            score += Math.Min(120d, memory.Failures * 30d);
                            if (memory.LastAttemptUtc != DateTime.MinValue)
                            {
                                double ageMinutes = Math.Max(0d,
                                    (now - memory.LastAttemptUtc).TotalMinutes);
                                if (ageMinutes < 5d)
                                    score += 500d * (1d - ageMinutes / 5d);
                            }
                            if (memory.LastVisitedUtc != DateTime.MinValue)
                            {
                                double ageMinutes = Math.Max(0d,
                                    (now - memory.LastVisitedUtc).TotalMinutes);
                                if (ageMinutes < 120d)
                                    score += 1000d * (1d - ageMinutes / 120d);
                            }
                        }

                        // Avoid selecting a frontier immediately beside terrain
                        // the bot has just visited. Exact-coordinate memory alone
                        // is insufficient because the origin moves after every trip.
                        foreach ((int visitedX, int visitedY, double ageWeight) in recentVisited)
                        {
                            int dxVisited = x - visitedX;
                            int dyVisited = y - visitedY;
                            double distance = Math.Sqrt(dxVisited * dxVisited + dyVisited * dyVisited);
                            const double exploredRadiusTiles = 18d;
                            if (distance < exploredRadiusTiles)
                            {
                                score += 360d *
                                         (1d - distance / exploredRadiusTiles) *
                                         ageWeight;
                            }
                        }

                        if (exploration.LastDirectionUtc != DateTime.MinValue)
                        {
                            double directionAgeMinutes = Math.Max(0d,
                                (now - exploration.LastDirectionUtc).TotalMinutes);
                            if (directionAgeMinutes < 120d)
                            {
                                int candidateDirectionX = Math.Sign(x - centerTileX);
                                int candidateDirectionY = Math.Sign(y - centerTileY);
                                bool sameHorizontalSector =
                                    candidateDirectionX == exploration.LastDirectionX;
                                bool sameVerticalSector =
                                    candidateDirectionY != 0 &&
                                    candidateDirectionY == exploration.LastDirectionY;
                                if (sameHorizontalSector)
                                    score += Math.Min(180d,
                                        24d * Math.Max(1, exploration.ConsecutiveDirectionVisits));
                                if (sameVerticalSector)
                                    score += 16d;
                            }
                        }

                        candidates[key] = new NavigationFrontierCandidate(x, y, score);
                    }
                }
            }

            return candidates.Values
                .OrderBy(candidate => candidate.Score)
                .ThenBy(candidate => candidate.X)
                .ThenBy(candidate => candidate.Y)
                .ToArray();
        }
    }

    internal void RecordFrontierAttempt(
        string botName, string worldKey, int tileX, int tileY,
        bool routeFound, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(botName))
            return;
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            string key = FrontierKey(tileX, tileY);
            if (!document.Frontiers.TryGetValue(key, out NavigationFrontierMemory? memory))
            {
                memory = new NavigationFrontierMemory();
                document.Frontiers[key] = memory;
            }
            memory.Attempts = Math.Min(1000, memory.Attempts + 1);
            memory.LastAttemptUtc = now;
            if (!routeFound)
            {
                memory.Failures = Math.Min(1000, memory.Failures + 1);
                memory.LastFailureUtc = now;
            }
            TrimFrontiers(document);
            SaveIfDueLocked(botName, document, now, force: false);
        }
    }

    internal void RecordFrontierVisited(
        string botName, string worldKey, int tileX, int tileY, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(botName))
            return;
        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            NavigationLearningDocument document = GetDocumentLocked(botName, worldKey);
            string key = FrontierKey(tileX, tileY);
            if (!document.Frontiers.TryGetValue(key, out NavigationFrontierMemory? memory))
            {
                memory = new NavigationFrontierMemory();
                document.Frontiers[key] = memory;
            }
            memory.Visits = Math.Min(1000, memory.Visits + 1);
            memory.Attempts = 0;
            memory.Failures = Math.Max(0, memory.Failures - 1);
            memory.LastVisitedUtc = now;

            NavigationExplorationMemory exploration =
                document.Exploration ??= new NavigationExplorationMemory();
            if (exploration.HasSelectionOrigin)
            {
                int directionX = Math.Sign(tileX - exploration.SelectionOriginX);
                int directionY = Math.Sign(tileY - exploration.SelectionOriginY);
                if (exploration.LastDirectionX == directionX &&
                    exploration.LastDirectionY == directionY &&
                    exploration.LastDirectionUtc != DateTime.MinValue &&
                    now - exploration.LastDirectionUtc < TimeSpan.FromHours(2))
                {
                    exploration.ConsecutiveDirectionVisits =
                        Math.Min(8, exploration.ConsecutiveDirectionVisits + 1);
                }
                else
                {
                    exploration.ConsecutiveDirectionVisits = 1;
                }

                exploration.LastDirectionX = directionX;
                exploration.LastDirectionY = directionY;
                exploration.LastDirectionUtc = now;
                exploration.HasSelectionOrigin = false;
            }

            TrimFrontiers(document);
            SaveIfDueLocked(botName, document, now, force: false);
        }
    }

    internal void RecordFrontierFailure(
        string botName, string worldKey, int tileX, int tileY, DateTime? utcNow = null)
        => RecordFrontierAttempt(botName, worldKey, tileX, tileY, routeFound: false, utcNow);

    internal void SaveAll()
    {
        lock (_gate)
        {
            foreach (var pair in _documents)
            {
                int separator = pair.Key.IndexOf(CacheKeySeparator);
                string botName = separator >= 0 ? pair.Key[..separator] : pair.Key;
                SaveIfDueLocked(botName, pair.Value, DateTime.UtcNow, force: true);
            }
        }
    }

    internal static string LandingKey(float centerX, float footY, string moveKind)
        => $"{(int)MathF.Round(centerX / 8f)}:{(int)MathF.Round(footY / 8f)}:{moveKind}";

    // The failed source and next graph node can shift by a few pixels after
    // replanning from live telemetry. Use the destination tile plus travel
    // direction and movement kind so nearby stances share a stable failure area.
    internal static string TransitionKey(
        float fromCenterX, float fromFootY,
        float toCenterX, float toFootY, string moveKind)
    {
        int destinationTileX = (int)MathF.Floor(toCenterX / 16f);
        int destinationTileY = (int)MathF.Floor(toFootY / 16f);
        int directionX = Math.Sign(toCenterX - fromCenterX);
        int directionY = Math.Sign(toFootY - fromFootY);
        return $"{destinationTileX}:{destinationTileY}:{directionX}:{directionY}:{moveKind}";
    }

    private static string FrontierKey(int tileX, int tileY) => $"{tileX}:{tileY}";

    private NavigationLearningDocument GetDocumentLocked(string botName, string worldKey)
    {
        string name = Sanitize(botName);
        string normalizedWorldKey = worldKey ?? "";
        string cacheKey = name + CacheKeySeparator + normalizedWorldKey;
        if (_documents.TryGetValue(cacheKey, out NavigationLearningDocument? cached))
            return cached;

        NavigationLearningDocument document = NewDocument(normalizedWorldKey);
        string? worldPath = GetPath(name, normalizedWorldKey);
        string? legacyPath = GetLegacyPath(name);
        string? path = worldPath != null && File.Exists(worldPath)
            ? worldPath
            : legacyPath != null && File.Exists(legacyPath) ? legacyPath : null;
        if (path != null)
        {
            try
            {
                NavigationLearningDocument? loaded =
                    JsonSerializer.Deserialize<NavigationLearningDocument>(File.ReadAllText(path), JsonOptions);
                if (loaded != null && loaded.SchemaVersion == 1 &&
                    string.Equals(loaded.WorldKey, normalizedWorldKey, StringComparison.Ordinal))
                {
                    document = loaded;
                    document.Landings ??= new();
                    document.Transitions ??= new();
                    document.Frontiers ??= new();
                    document.Exploration ??= new NavigationExplorationMemory();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"[navigation-memory] failed to read '{name}' world='{normalizedWorldKey}': {ex}");
            }
        }

        _documents[cacheKey] = document;
        return document;
    }

    private static NavigationLearningDocument NewDocument(string worldKey)
        => new() { SchemaVersion = 1, WorldKey = worldKey ?? "" };

    private string? GetPath(string safeName, string worldKey)
    {
        if (_rootPath == null)
            return null;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(worldKey ?? ""));
        string worldSuffix = Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
        return Path.Combine(_rootPath, $"{safeName}.{worldSuffix}.json");
    }

    private string? GetLegacyPath(string safeName)
        => _rootPath == null ? null : Path.Combine(_rootPath, safeName + ".json");

    private void SaveIfDueLocked(string botName, NavigationLearningDocument document, DateTime now, bool force)
    {
        if (_rootPath == null)
            return;
        if (!force && document.LastSavedUtc != DateTime.MinValue &&
            now - document.LastSavedUtc < TimeSpan.FromSeconds(5))
            return;

        try
        {
            Directory.CreateDirectory(_rootPath);
            string path = GetPath(Sanitize(botName), document.WorldKey)!;
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(document, JsonOptions));
            File.Move(temporary, path, overwrite: true);
            document.LastSavedUtc = now;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"[navigation-memory] failed to save '{botName}': {ex}");
        }
    }

    private static void TrimLandings(NavigationLearningDocument document)
    {
        const int limit = 2048;
        if (document.Landings.Count <= limit)
            return;
        foreach (string key in document.Landings
                     .OrderBy(pair => MaxDate(pair.Value.LastSuccessUtc, pair.Value.LastFailureUtc))
                     .Take(document.Landings.Count - limit)
                     .Select(pair => pair.Key).ToArray())
            document.Landings.Remove(key);
    }

    private static void TrimTransitions(NavigationLearningDocument document)
    {
        const int limit = 4096;
        if (document.Transitions.Count <= limit)
            return;
        foreach (string key in document.Transitions
                     .OrderBy(pair => MaxDate(pair.Value.LastSuccessUtc, pair.Value.LastFailureUtc))
                     .Take(document.Transitions.Count - limit)
                     .Select(pair => pair.Key).ToArray())
            document.Transitions.Remove(key);
    }

    private static void TrimFrontiers(NavigationLearningDocument document)
    {
        const int limit = 4096;
        if (document.Frontiers.Count <= limit)
            return;
        foreach (string key in document.Frontiers
                     .OrderBy(pair => MaxDate(
                         pair.Value.LastVisitedUtc,
                         MaxDate(pair.Value.LastAttemptUtc, pair.Value.LastFailureUtc)))
                     .Take(document.Frontiers.Count - limit)
                     .Select(pair => pair.Key).ToArray())
            document.Frontiers.Remove(key);
    }

    private static DateTime MaxDate(DateTime a, DateTime b) => a >= b ? a : b;

    private static string Sanitize(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "unknown";
        char[] chars = name.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray();
        string safe = new string(chars).Trim('_');
        return safe.Length == 0 ? "unknown" : safe;
    }
}

internal static class NavigationLearning
{
    private static readonly object Gate = new();
    private static NavigationLearningStore _store = new(rootPath: null);

    internal static void Initialize(string rootPath)
    {
        lock (Gate)
        {
            _store.SaveAll();
            _store = new NavigationLearningStore(rootPath);
        }
    }

    internal static NavigationLearningSnapshot GetSnapshot(string botName, string worldKey)
    {
        lock (Gate)
            return _store.GetSnapshot(botName, worldKey);
    }

    internal static IReadOnlyList<NavigationFrontierCandidate> GetFrontierCandidates(
        string botName, string worldKey, int centerTileX, int centerTileY)
    {
        lock (Gate)
            return _store.GetFrontierCandidates(botName, worldKey, centerTileX, centerTileY);
    }

    internal static IReadOnlyList<NavigationSafeSpot> GetSafeSpots(
        string botName, string worldKey, int maxCount = 16)
    {
        lock (Gate)
            return _store.GetSafeSpots(botName, worldKey, maxCount);
    }

    internal static NavigationTripProgress BeginOrResumeTrip(
        string botName, string worldKey, string orderKind,
        int targetX, int targetY, long orderSequence,
        float currentCenterX, float currentFootY)
    {
        lock (Gate)
            return _store.BeginOrResumeTrip(
                botName, worldKey, orderKind, targetX, targetY,
                orderSequence, currentCenterX, currentFootY);
    }

    internal static bool TryGetTripProgress(
        string botName, string worldKey, out NavigationTripProgress progress)
    {
        lock (Gate)
            return _store.TryGetTripProgress(botName, worldKey, out progress);
    }

    internal static void RecordTripObservation(
        string botName, string worldKey, long orderSequence,
        float currentCenterX, float currentFootY,
        bool confirmedWaypoint = false, bool completedSegment = false,
        bool replanned = false, bool recovered = false)
    {
        lock (Gate)
            _store.RecordTripObservation(
                botName, worldKey, orderSequence, currentCenterX, currentFootY,
                confirmedWaypoint, completedSegment, replanned, recovered);
    }

    internal static void MarkTripBlocked(
        string botName, string worldKey, long orderSequence)
    {
        lock (Gate)
            _store.MarkTripBlocked(botName, worldKey, orderSequence);
    }

    internal static void CompleteTrip(
        string botName, string worldKey, long orderSequence)
    {
        lock (Gate)
            _store.CompleteTrip(botName, worldKey, orderSequence);
    }

    internal static bool TryGetLastSafeSpot(
        string botName, string worldKey, out NavigationSafeSpot safeSpot)
    {
        lock (Gate)
            return _store.TryGetLastSafeSpot(botName, worldKey, out safeSpot);
    }

    internal static void RecordLandingOutcome(
        string botName, string worldKey, float centerX, float footY,
        string moveKind, bool success, bool grounded = true,
        string? failureReason = null,
        float? failureCenterX = null, float? failureFootY = null)
    {
        lock (Gate)
            _store.RecordLandingOutcome(
                botName, worldKey, centerX, footY, moveKind, success,
                grounded: grounded, failureReason: failureReason,
                failureCenterX: failureCenterX, failureFootY: failureFootY);
    }

    internal static void RecordTransitionOutcome(
        string botName, string worldKey,
        float fromCenterX, float fromFootY,
        float toCenterX, float toFootY,
        string moveKind, bool success,
        string? failureReason = null,
        float? failureCenterX = null, float? failureFootY = null)
    {
        lock (Gate)
            _store.RecordTransitionOutcome(
                botName, worldKey, fromCenterX, fromFootY,
                toCenterX, toFootY, moveKind, success,
                failureReason: failureReason,
                failureCenterX: failureCenterX, failureFootY: failureFootY);
    }

    internal static void RecordFrontierAttempt(
        string botName, string worldKey, int tileX, int tileY, bool routeFound)
    {
        lock (Gate)
            _store.RecordFrontierAttempt(botName, worldKey, tileX, tileY, routeFound);
    }

    internal static void RecordFrontierVisited(string botName, string worldKey, int tileX, int tileY)
    {
        lock (Gate)
            _store.RecordFrontierVisited(botName, worldKey, tileX, tileY);
    }

    internal static void RecordFrontierFailure(string botName, string worldKey, int tileX, int tileY)
    {
        lock (Gate)
            _store.RecordFrontierFailure(botName, worldKey, tileX, tileY);
    }

    internal static void SaveAll()
    {
        lock (Gate)
            _store.SaveAll();
    }

    internal static string WorldKey(string worldName, int width, int height)
        => $"{worldName ?? ""}|{width}x{height}";
}
