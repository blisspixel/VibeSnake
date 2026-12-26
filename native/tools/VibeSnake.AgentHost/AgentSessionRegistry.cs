using System.Globalization;
using System.Security.Cryptography;
using VibeSnake.AgentPlay;
using VibeSnake.Persistence;
using VibeSnake.Rules;

namespace VibeSnake.AgentHost;

public sealed class AgentSessionRegistry : IDisposable
{
    public const int MaximumRetainedMatches = 8;
    public const int MaximumHandleGenerationAttempts = 16;
    public const int LiveMatchIdleLeaseMinutes = 30;
    public const string RetentionPolicy =
        "Up to eight matches are retained in this host process. Completed matches are evicted first when capacity is needed. At capacity, a live match idle for at least 30 minutes may be reclaimed without a result or replay. Viewer activity never refreshes this lease, and all handles expire when the process exits.";

    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ReplayStore _replayStore;
    private readonly AgentExhibitionArchiveStore? _archiveStore;
    private readonly AgentPassportStore? _passportStore;
    private readonly Func<string> _handleGenerator;
    private readonly Func<ulong> _seedGenerator;
    private readonly TimeProvider _timeProvider;
    private long _nextOrder;
    private bool _disposed;

    public AgentSessionRegistry(
        ReplayStore replayStore,
        Func<string>? handleGenerator = null,
        Func<ulong>? seedGenerator = null,
        TimeProvider? timeProvider = null,
        AgentExhibitionArchiveStore? archiveStore = null,
        AgentPassportStore? passportStore = null)
    {
        ArgumentNullException.ThrowIfNull(replayStore);
        _replayStore = replayStore;
        _archiveStore = archiveStore;
        _passportStore = passportStore;
        _handleGenerator = handleGenerator ?? GenerateHandle;
        _seedGenerator = seedGenerator ?? GenerateSeed;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public StartAgentMatchV5 StartMatch(
        string modeId,
        AgentSeedVisibility seedVisibility,
        string? gameplaySeed,
        int? maximumSteps,
        string? styleContractId = null,
        string? rivalPersonalityId = null,
        bool watchEnabled = false,
        AgentPassportV4? passport = null,
        string actionProfile = AgentPassportV4.FourDirectionActionProfile) =>
        StartMatchCore(
            modeId,
            seedVisibility,
            gameplaySeed,
            maximumSteps,
            styleContractId,
            rivalPersonalityId,
            watchEnabled,
            passport,
            actionProfile,
            lessonId: null);

    public StartAgentMatchV5 StartLesson(
        string lessonId,
        bool watchEnabled = false,
        AgentPassportV4? passport = null,
        string actionProfile = AgentPassportV4.FourDirectionActionProfile)
    {
        var lesson = AgentSignalSchoolCatalog.Get(lessonId);
        return StartMatchCore(
            lesson.ModeId,
            AgentSeedVisibility.Open,
            lesson.PracticeSeed.ToString(CultureInfo.InvariantCulture),
            lesson.MaximumSteps,
            styleContractId: null,
            rivalPersonalityId: null,
            watchEnabled,
            passport,
            actionProfile,
            lesson.Id);
    }

    private StartAgentMatchV5 StartMatchCore(
        string modeId,
        AgentSeedVisibility seedVisibility,
        string? gameplaySeed,
        int? maximumSteps,
        string? styleContractId,
        string? rivalPersonalityId,
        bool watchEnabled,
        AgentPassportV4? passport,
        string actionProfile,
        string? lessonId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modeId);
        if (!RunModeCatalog.IsSupportedIdentity(
            modeId,
            RunModeCatalog.CurrentModeVersion))
        {
            throw new ArgumentException(
                "modeId must be classic or vibe.",
                nameof(modeId));
        }

        if (!Enum.IsDefined(seedVisibility))
        {
            throw new ArgumentOutOfRangeException(nameof(seedVisibility));
        }

        if (seedVisibility == AgentSeedVisibility.Blind && gameplaySeed is not null)
        {
            throw new ArgumentException(
                "A blind-seed match cannot accept a caller-selected seed. "
                + "Omit gameplaySeed, or set seedVisibility to open. "
                + "No match state changed.");
        }

        var seed = gameplaySeed is null
            ? _seedGenerator()
            : ParseSeed(gameplaySeed);
        var stepLimit = maximumSteps ?? AgentMatchOptions.DefaultMaximumSteps;
        AgentViewerServer? evictedViewer = null;
        try
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                EnsureCapacityAvailable();
                var handle = MintUniqueHandle();
                var options = new AgentMatchOptions(
                    handle,
                    modeId,
                    RunModeCatalog.CurrentModeVersion,
                    seed,
                    seedVisibility,
                    stepLimit,
                    styleContractId,
                    rivalPersonalityId,
                    passport,
                    actionProfile,
                    lessonId);
                AgentViewerServer? viewer = null;
                try
                {
                    viewer = watchEnabled ? AgentViewerServer.Create() : null;
                    var session = new AgentMatchSession(options, viewer);
                    evictedViewer = MakeCapacity();
                    _entries.Add(
                        handle,
                        new Entry(
                            session,
                            _nextOrder++,
                            _timeProvider.GetTimestamp(),
                            viewer));
                    return new StartAgentMatchV5(
                        StartAgentMatchV5.Contract,
                        handle,
                        RetentionPolicy,
                        session.Observe(),
                        viewer?.Connection);
                }
                catch
                {
                    viewer?.Dispose();
                    throw;
                }
            }
        }
        finally
        {
            evictedViewer?.Dispose();
        }
    }

    public AgentObservationV5 Observe(string matchHandle) =>
        GetSession(matchHandle).Observe();

    public AgentActionResponseV5 PlayMove(
        string matchHandle,
        string idempotencyKey,
        int expectedTick,
        string expectedStateHash,
        AgentAction action,
        AgentPublicIntent declaredIntent = AgentPublicIntent.Undeclared) =>
        AgentActionResponseV5.FromResponse(
            GetSession(matchHandle).SubmitAction(new AgentActionRequest(
                idempotencyKey,
                expectedTick,
                expectedStateHash,
                action,
                declaredIntent)));

    public AgentBurstResponseV5 PlayBurst(
        string matchHandle,
        string idempotencyKey,
        int expectedTick,
        string expectedStateHash,
        AgentAction initialAction,
        int maximumSteps,
        AgentPublicIntent declaredIntent = AgentPublicIntent.Undeclared) =>
        AgentBurstResponseV5.FromResponse(
            GetSession(matchHandle).SubmitBurst(new AgentBurstRequest(
                idempotencyKey,
                expectedTick,
                expectedStateHash,
                initialAction,
                maximumSteps,
                declaredIntent)));

    public AgentMatchSummaryV5 Finish(string matchHandle) =>
        AgentMatchSummaryV5.FromResult(GetSession(matchHandle).Finish());

    public AgentMatchResultStatusV5 GetResult(string matchHandle)
    {
        var result = GetSession(matchHandle).GetResult();
        return new AgentMatchResultStatusV5(
            AgentMatchResultStatusV5.Contract,
            matchHandle,
            result is not null,
            result is null ? null : AgentMatchSummaryV5.FromResult(result));
    }

    public AgentExhibitionReceiptStatusV1 GetExhibitionReceipt(string matchHandle)
    {
        var receipt = GetSession(matchHandle).TryCreateExhibitionReceipt();
        return new AgentExhibitionReceiptStatusV1(
            AgentExhibitionReceiptStatusV1.Contract,
            matchHandle,
            receipt is not null,
            receipt);
    }

    /// <summary>
    /// Archives one verified exhibition beside the lane replays this host
    /// already saved. Archiving is explicit and separate from playing: a match
    /// is ephemeral until a caller asks for it to be kept, and an exhibition
    /// cannot be kept until both of its lanes exist as saved replay files.
    /// </summary>
    public AgentExhibitionArchiveStatusV2 ArchiveExhibition(string matchHandle)
    {
        var store = RequireArchiveStore();
        var receipt = GetSession(matchHandle).TryCreateExhibitionReceipt();
        if (receipt is null)
        {
            return ArchiveStatus(
                matchHandle,
                Refusal(
                    store,
                    AgentExhibitionArchiveCode.NoVerifiedReceipt,
                    "A live, unverified, or failed-closed match has no exhibition receipt to archive."),
                receipt);
        }

        var saved = ReadSavedReplayNames(matchHandle);
        if (saved.AgentFileName is null
            || (receipt.RivalReplayPayloadHash is not null && saved.RivalFileName is null))
        {
            return ArchiveStatus(
                matchHandle,
                Refusal(
                    store,
                    AgentExhibitionArchiveCode.ReplayNotSaved,
                    "Call save_verified_replay first. An archived exhibition names the saved replay file for every lane it contains."),
                receipt);
        }

        return ArchiveStatus(
            matchHandle,
            store.Archive(
                receipt,
                saved.AgentFileName,
                receipt.RivalReplayPayloadHash is null ? null : saved.RivalFileName),
            receipt);
    }

    /// <summary>
    /// Lists the archive without writing to it, optionally narrowed to one
    /// walked line. The same line replayed on a later match keeps its route
    /// identity, so this is how a caller recognises an exhibition they have
    /// already produced.
    /// </summary>
    public AgentExhibitionArchiveListingV1 ListExhibitions(string? routeIdentityHash)
    {
        if (routeIdentityHash is not null && string.IsNullOrWhiteSpace(routeIdentityHash))
        {
            throw new ArgumentException(
                "routeIdentityHash must be absent or non-empty.",
                nameof(routeIdentityHash));
        }

        var read = RequireArchiveStore().Inspect();
        var matched = routeIdentityHash is null
            ? read.Archive.Entries
            : read.Archive.Entries
                .Where(entry => string.Equals(
                    entry.RouteIdentityHash,
                    routeIdentityHash,
                    StringComparison.Ordinal))
                .ToArray();
        return new AgentExhibitionArchiveListingV1(
            AgentExhibitionArchiveListingV1.Contract,
            routeIdentityHash,
            matched.Count,
            AgentExhibitionArchiveIndexV3.Create(
                read.Archive,
                read.BytesUsed,
                read.BytesProjected,
                read.StoredSchemaVersion,
                read.RecoveredFromCorruption,
                read.MigratedFromLegacySchema,
                ReplayFileExists,
                matched));
    }

    /// <summary>
    /// Builds the recorded-first story for one archived exhibition. The named
    /// lane files must still be present and must recompute the receipt hashes,
    /// because a missing or disagreeing tape is not a story.
    /// </summary>
    public AgentExhibitionStoryReportV1 GetExhibitionStory(string receiptHash)
    {
        if (string.IsNullOrWhiteSpace(receiptHash))
        {
            throw new ArgumentException(
                "receiptHash must be a non-empty receipt identity.",
                nameof(receiptHash));
        }

        var archived = RequireArchiveStore().Inspect().Archive.Entries.FirstOrDefault(entry =>
            string.Equals(entry.ReceiptHash, receiptHash, StringComparison.Ordinal));
        return AgentExhibitionStoryReportV1.FromArchive(archived, LoadReplayOrNull);
    }

    /// <summary>
    /// Builds the local qualification report from the archive. The division
    /// manifest and public decks are catalogs; the rows are facts about
    /// receipts already kept. Voluntary finish_match is never a standing.
    /// </summary>
    public AgentQualificationReportV1 GetQualificationReport(string? agentId)
    {
        var archived = RequireArchiveStore().Inspect().Archive.Entries;
        return AgentQualificationReportV1.FromArchive(archived, agentId);
    }

    /// <summary>
    /// Removes one archived exhibition, or clears the archive. Eviction alone
    /// left a caller with no way to drop a run they did not want to keep.
    /// </summary>
    public AgentExhibitionForgetStatusV1 ForgetExhibition(string? receiptHash)
    {
        var result = RequireArchiveStore().Forget(receiptHash);
        return new AgentExhibitionForgetStatusV1(
            AgentExhibitionForgetStatusV1.Contract,
            result.Code == AgentExhibitionForgetCode.Forgotten,
            result.Code,
            result.Message,
            result.Forgotten,
            AgentExhibitionArchiveIndexV3.Create(
                result.Archive,
                result.BytesUsed,
                result.BytesProjected,
                result.StoredSchemaVersion,
                result.RecoveredFromCorruption,
                result.MigratedFromLegacySchema,
                ReplayFileExists));
    }

    /// <summary>
    /// Records one verified exhibition against its agent's public identity.
    /// Supply a live match handle or an archived receipt hash, never both.
    /// A receipt is enough; a missing replay file does not block the public record.
    /// </summary>
    public AgentPassportWriteStatusV1 RecordPassport(string? matchHandle, string? receiptHash)
    {
        var hasHandle = matchHandle is not null;
        var hasHash = receiptHash is not null;
        if (hasHandle == hasHash)
        {
            throw new ArgumentException(
                "Supply exactly one of matchHandle or receiptHash.");
        }

        if (matchHandle is not null && string.IsNullOrWhiteSpace(matchHandle))
        {
            throw new ArgumentException(
                "matchHandle must be absent or non-empty.",
                nameof(matchHandle));
        }

        if (receiptHash is not null && string.IsNullOrWhiteSpace(receiptHash))
        {
            throw new ArgumentException(
                "receiptHash must be absent or non-empty.",
                nameof(receiptHash));
        }

        var store = RequirePassportStore();
        if (matchHandle is not null)
        {
            var receipt = GetSession(matchHandle).TryCreateExhibitionReceipt();
            if (receipt is null)
            {
                return PassportStatus(
                    matchHandle,
                    store.Inspect(),
                    AgentPassportWriteCode.NoVerifiedReceipt,
                    "A live, unverified, or failed-closed match has no exhibition receipt to record.",
                    recorded: false,
                    agentId: null,
                    Array.Empty<AgentPassportDropV1>());
            }

            return PassportWrite(matchHandle, store.Record(receipt));
        }

        var archived = RequireArchiveStore().Inspect().Archive.Entries.FirstOrDefault(entry =>
            string.Equals(entry.ReceiptHash, receiptHash, StringComparison.Ordinal));
        if (archived is null)
        {
            return PassportStatus(
                matchHandle: null,
                store.Inspect(),
                AgentPassportWriteCode.NotArchived,
                "No archived exhibition carries that receipt hash.",
                recorded: false,
                agentId: null,
                Array.Empty<AgentPassportDropV1>());
        }

        return PassportWrite(null, store.Record(archived.Receipt));
    }

    private static AgentPassportWriteStatusV1 PassportWrite(
        string? matchHandle,
        AgentPassportWriteResultV1 written) =>
        new(
            AgentPassportWriteStatusV1.Contract,
            matchHandle,
            written.Recorded,
            written.Code,
            written.Message,
            written.AgentId,
            written.Evicted,
            AgentPassportIndexV1.Create(
                written.Document,
                written.BytesUsed,
                written.BytesProjected,
                written.StoredSchemaVersion,
                written.RecoveredFromCorruption));

    /// <summary>
    /// Lists public agent records without writing to the store, optionally
    /// narrowed to one agent id.
    /// </summary>
    public AgentPassportListingV1 ListPassports(string? agentId)
    {
        if (agentId is not null && string.IsNullOrWhiteSpace(agentId))
        {
            throw new ArgumentException(
                "agentId must be absent or non-empty.",
                nameof(agentId));
        }

        var read = RequirePassportStore().Inspect();
        var matched = agentId is null
            ? read.Document.Records
            : read.Document.Records
                .Where(record => string.Equals(
                    record.AgentId,
                    agentId,
                    StringComparison.Ordinal))
                .ToArray();
        return new AgentPassportListingV1(
            AgentPassportListingV1.Contract,
            agentId,
            matched.Count,
            AgentPassportIndexV1.Create(
                read.Document,
                read.BytesUsed,
                read.BytesProjected,
                read.StoredSchemaVersion,
                read.RecoveredFromCorruption,
                matched));
    }

    /// <summary>
    /// Removes one public record, or clears the store. Forgetting a passport
    /// never touches the exhibition archive, saved replays, or human data.
    /// </summary>
    public AgentPassportForgetStatusV1 ForgetPassport(string? agentId)
    {
        var result = RequirePassportStore().Forget(agentId);
        return new AgentPassportForgetStatusV1(
            AgentPassportForgetStatusV1.Contract,
            result.Code == AgentPassportForgetCode.Forgotten,
            result.Code,
            result.Message,
            result.Forgotten,
            AgentPassportIndexV1.Create(
                result.Document,
                result.BytesUsed,
                result.BytesProjected,
                result.StoredSchemaVersion,
                result.RecoveredFromCorruption));
    }

    private AgentExhibitionArchiveStore RequireArchiveStore() =>
        _archiveStore
            ?? throw new InvalidOperationException(
                "This host was started without an exhibition archive.");

    private AgentPassportStore RequirePassportStore() =>
        _passportStore
            ?? throw new InvalidOperationException(
                "This host was started without a passport store.");

    private static AgentPassportWriteStatusV1 PassportStatus(
        string? matchHandle,
        AgentPassportReadV1 read,
        AgentPassportWriteCode code,
        string message,
        bool recorded,
        string? agentId,
        IReadOnlyList<AgentPassportDropV1> evicted) =>
        new(
            AgentPassportWriteStatusV1.Contract,
            matchHandle,
            recorded,
            code,
            message,
            agentId,
            evicted,
            AgentPassportIndexV1.Create(
                read.Document,
                read.BytesUsed,
                read.BytesProjected,
                read.StoredSchemaVersion,
                read.RecoveredFromCorruption));

    private static AgentExhibitionArchiveWriteV1 Refusal(
        AgentExhibitionArchiveStore store,
        AgentExhibitionArchiveCode code,
        string message)
    {
        var read = store.Inspect();
        return new AgentExhibitionArchiveWriteV1(
            code,
            message,
            Archived: false,
            Array.Empty<AgentExhibitionArchiveDropV1>(),
            read.RecoveredFromCorruption,
            read.MigratedFromLegacySchema,
            read.BytesUsed,
            read.BytesProjected,
            read.StoredSchemaVersion,
            read.Archive);
    }

    /// <summary>
    /// Whether a named lane replay is still on disk. An archived entry names a
    /// file rather than embedding it, so a caller choosing what to open has to
    /// be told when that file was deleted after archiving.
    /// </summary>
    private bool ReplayFileExists(string fileName)
    {
        if (!AgentArchivedExhibitionV2.IsSafeReplayFileName(fileName))
        {
            return false;
        }

        var root = Path.GetFullPath(_replayStore.ReplayDirectory).TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(_replayStore.ReplayDirectory, fileName));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!candidate.StartsWith(root, comparison) || !File.Exists(candidate))
        {
            return false;
        }

        try
        {
            return (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private RunReplay? LoadReplayOrNull(string fileName)
    {
        if (!ReplayFileExists(fileName))
        {
            return null;
        }

        var loaded = _replayStore.Load(fileName);
        return loaded.IsSuccess ? loaded.Replay : null;
    }

    private AgentExhibitionArchiveStatusV2 ArchiveStatus(
        string matchHandle,
        AgentExhibitionArchiveWriteV1 write,
        AgentExhibitionReceiptV2? receipt) =>
        new(
            AgentExhibitionArchiveStatusV2.Contract,
            matchHandle,
            write.Archived,
            write.Code,
            write.Message,
            receipt?.ReceiptHash,
            receipt?.RouteIdentityHash,
            write.Evicted,
            AgentExhibitionArchiveIndexV3.Create(
                write.Archive,
                write.BytesUsed,
                write.BytesProjected,
                write.StoredSchemaVersion,
                write.RecoveredFromCorruption,
                write.MigratedFromLegacySchema,
                ReplayFileExists));

    private (string? AgentFileName, string? RivalFileName) ReadSavedReplayNames(
        string matchHandle)
    {
        ValidateHandle(matchHandle);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _entries.TryGetValue(matchHandle, out var entry)
                ? (entry.SavedAgentReplayFileName, entry.SavedRivalReplayFileName)
                : (null, null);
        }
    }

    private void RecordSavedReplayNames(
        string matchHandle,
        string? agentFileName,
        string? rivalFileName)
    {
        lock (_sync)
        {
            if (_disposed || !_entries.TryGetValue(matchHandle, out var entry))
            {
                return;
            }

            entry.SavedAgentReplayFileName = agentFileName ?? entry.SavedAgentReplayFileName;
            entry.SavedRivalReplayFileName = rivalFileName ?? entry.SavedRivalReplayFileName;
        }
    }

    public AgentReplaySaveV1 SaveVerifiedReplay(string matchHandle)
    {
        var result = GetSession(matchHandle).GetResult();
        if (result is null)
        {
            return new AgentReplaySaveV1(
                AgentReplaySaveV1.Contract,
                matchHandle,
                IsSuccess: false,
                ReplaySaveCode.MatchNotFinished,
                "Complete or explicitly finish the match before saving its replay. No replay was written.",
                FileName: null,
                ReplayVerificationCode: null,
                RivalCode: null,
                RivalMessage: null,
                RivalFileName: null,
                RivalReplayVerificationCode: null);
        }

        var saved = _replayStore.Save(result.VerifiedReplay);
        var rivalSaved = result.VerifiedRivalReplay is null
            ? null
            : _replayStore.Save(result.VerifiedRivalReplay);
        RecordSavedReplayNames(
            matchHandle,
            saved.IsSuccess ? saved.FileName : null,
            rivalSaved is { IsSuccess: true } ? rivalSaved.FileName : null);
        var allSucceeded = saved.IsSuccess && (rivalSaved?.IsSuccess ?? true);
        var effectiveCode = saved.IsSuccess && rivalSaved is { IsSuccess: false }
            ? rivalSaved.Code
            : saved.Code;
        var message = rivalSaved is null
            ? saved.Message
            : $"Agent replay: {saved.Message} Rival replay: {rivalSaved.Message}";
        return new AgentReplaySaveV1(
            AgentReplaySaveV1.Contract,
            matchHandle,
            allSucceeded,
            effectiveCode,
            message,
            saved.FileName,
            saved.Verification?.Code,
            rivalSaved?.Code,
            rivalSaved?.Message,
            rivalSaved?.FileName,
            rivalSaved?.Verification?.Code);
    }

    public void Dispose()
    {
        AgentViewerServer?[] viewers;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            viewers = _entries.Values
                .Select(entry => entry.Viewer)
                .Where(viewer => viewer is not null)
                .ToArray();
            _entries.Clear();
        }

        foreach (var viewer in viewers)
        {
            viewer?.Dispose();
        }
    }

    internal bool RetainsHandle(string matchHandle)
    {
        // Retention is a read. It must not refresh the idle lease or throw,
        // because the call-tool filter uses it before any match code runs.
        lock (_sync)
        {
            return !_disposed && _entries.ContainsKey(matchHandle);
        }
    }

    internal string? TryDescribeLiveCapacity()
    {
        // Capacity preflight is a read. It must not refresh any idle lease or throw,
        // because the call-tool filter returns the clean recoverable capacity message
        // without the MCP SDK's generic invocation wrapper.
        lock (_sync)
        {
            return _disposed
                || _entries.Count < MaximumRetainedMatches
                || FindEvictableKey() is not null
                    ? null
                    : DescribeLiveCapacity();
        }
    }

    private AgentMatchSession GetSession(string matchHandle)
    {
        ValidateHandle(matchHandle);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryGetValue(matchHandle, out var entry))
            {
                throw new KeyNotFoundException(
                    "The match handle is unknown or expired. "
                    + "Start a new match; handles die when the host process exits. "
                    + "No match state changed.");
            }

            entry.LastActivityTimestamp = _timeProvider.GetTimestamp();
            return entry.Session;
        }
    }

    private AgentViewerServer? MakeCapacity()
    {
        if (_entries.Count < MaximumRetainedMatches)
        {
            return null;
        }

        var evictableKey = FindEvictableKey();
        if (evictableKey is null)
        {
            throw new InvalidOperationException(DescribeLiveCapacity());
        }

        var evictable = _entries[evictableKey];
        _entries.Remove(evictableKey);
        return evictable.Viewer;
    }

    private void EnsureCapacityAvailable()
    {
        if (_entries.Count >= MaximumRetainedMatches && FindEvictableKey() is null)
        {
            throw new InvalidOperationException(DescribeLiveCapacity());
        }
    }

    /// <summary>
    /// Caller holds <c>_sync</c>. Names the live count and the whole seconds
    /// until the oldest idle lease can be reclaimed. A lost handle cannot be
    /// listed; only the client that still holds it can finish it.
    /// </summary>
    private string DescribeLiveCapacity()
    {
        var live = _entries.Values.Count(entry =>
            entry.Session.Lifecycle == AgentMatchLifecycle.AwaitingAction);
        var now = _timeProvider.GetTimestamp();
        var oldestActivity = _entries.Values
            .Where(entry => entry.Session.Lifecycle == AgentMatchLifecycle.AwaitingAction)
            .Select(entry => entry.LastActivityTimestamp)
            .DefaultIfEmpty(now)
            .Min();
        var elapsed = _timeProvider.GetElapsedTime(oldestActivity, now);
        var remainingTicks = TimeSpan.FromMinutes(LiveMatchIdleLeaseMinutes).Ticks - elapsed.Ticks;
        if (remainingTicks < 0)
        {
            remainingTicks = 0;
        }

        var seconds = (remainingTicks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond;
        return "The host reached its live-match capacity. "
            + live.ToString(CultureInfo.InvariantCulture)
            + " of "
            + MaximumRetainedMatches.ToString(CultureInfo.InvariantCulture)
            + " retained matches are live. The oldest idle lease can be reclaimed in "
            + seconds.ToString(CultureInfo.InvariantCulture)
            + " seconds. Finish a match this client still holds to free a slot now. "
            + "Handles are recoverable only by the client that holds them; "
            + "this host cannot list a handle the client has lost. "
            + "Wait for that lease, or restart the host. No match was started.";
    }

    private string? FindEvictableKey()
    {
        var finalized = _entries
            .Where(pair => pair.Value.Session.Lifecycle != AgentMatchLifecycle.AwaitingAction)
            .OrderBy(pair => pair.Value.Order)
            .FirstOrDefault();
        if (finalized.Key is not null)
        {
            return finalized.Key;
        }

        var now = _timeProvider.GetTimestamp();
        return _entries
            .Where(pair =>
                pair.Value.Session.Lifecycle == AgentMatchLifecycle.AwaitingAction
                && _timeProvider.GetElapsedTime(
                    pair.Value.LastActivityTimestamp,
                    now) >= TimeSpan.FromMinutes(LiveMatchIdleLeaseMinutes))
            .OrderBy(pair => pair.Value.LastActivityTimestamp)
            .ThenBy(pair => pair.Value.Order)
            .Select(pair => pair.Key)
            .FirstOrDefault();
    }

    private string MintUniqueHandle()
    {
        for (var attempt = 0; attempt < MaximumHandleGenerationAttempts; attempt++)
        {
            var candidate = _handleGenerator();
            ValidateHandle(candidate);
            if (!_entries.ContainsKey(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            "The host could not mint a unique match handle.");
    }

    private static ulong ParseSeed(string value)
    {
        if (value.Length == 0 || value.Length > 20
            || !ulong.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var seed))
        {
            throw new ArgumentException(
                "gameplaySeed must be an unsigned 64-bit decimal string.",
                nameof(value));
        }

        return seed;
    }

    private static void ValidateHandle(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > AgentMatchOptions.MaximumMatchIdLength
            || !value.StartsWith("match_", StringComparison.Ordinal)
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '-' or '_')))
        {
            throw new ArgumentException("The match handle is invalid.", nameof(value));
        }
    }

    private static string GenerateHandle()
    {
        Span<byte> bytes = stackalloc byte[18];
        RandomNumberGenerator.Fill(bytes);
        return "match_" + Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static ulong GenerateSeed()
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        RandomNumberGenerator.Fill(bytes);
        return BitConverter.ToUInt64(bytes);
    }

    private sealed class Entry
    {
        public Entry(
            AgentMatchSession session,
            long order,
            long lastActivityTimestamp,
            AgentViewerServer? viewer)
        {
            Session = session;
            Order = order;
            LastActivityTimestamp = lastActivityTimestamp;
            Viewer = viewer;
        }

        public AgentMatchSession Session { get; }

        public long Order { get; }

        public long LastActivityTimestamp { get; set; }

        /// <summary>
        /// The replay file names this host actually wrote for the match, so an
        /// archived exhibition names a file that exists instead of a hash it
        /// hopes someone kept.
        /// </summary>
        public string? SavedAgentReplayFileName { get; set; }

        public string? SavedRivalReplayFileName { get; set; }

        public AgentViewerServer? Viewer { get; }
    }
}
