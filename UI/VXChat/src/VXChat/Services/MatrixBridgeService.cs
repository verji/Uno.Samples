#if !__WASM__
using System.Collections.Concurrent;
using System.Text.Json;
using uniffi.matrix_sdk_ffi;
using VXChat.Models;
using AppTimelineEvent = VXChat.Models.TimelineEvent;
using AppTimelineEventType = VXChat.Models.TimelineEventType;

namespace VXChat.Services;

public sealed class MatrixBridgeService : IRoomDataProvider
{
    private readonly string _homeserverUrl;
    private readonly string _username;
    private readonly string _password;
    private readonly string _sessionDir;

    private Client? _client;
    private SyncService? _syncService;
    private RoomListService? _roomListService;
    private RoomList? _allRooms;
    private TaskHandle? _syncStateHandle;
    private TaskHandle? _loadingStateHandle;
    private readonly List<TaskHandle> _roomInfoHandles = new();
    private TaskHandle? _roomListEntriesHandle;
    private RoomListDynamicEntriesController? _roomListController;
    private TaskHandle? _timelineListenerHandle;
    private TimelineCollector? _activeCollector;
    private string? _subscribedRoomId;
    private string? _activeThreadRootId;
    private readonly ConcurrentDictionary<string, RoomSnapshot> _roomState = new();
    private System.Threading.Timer? _debounceTimer;

    public event Action<IImmutableList<MatrixRoom>>? RoomListChanged;
    public event Action<string, IImmutableList<AppTimelineEvent>>? TimelineUpdated;
    public event Action<string, string, IImmutableList<AppTimelineEvent>>? ThreadTimelineUpdated;
    public event Func<Task<string?>>? RecoveryKeyRequired;

    public MatrixBridgeService(string homeserverUrl, string username, string password)
    {
        _homeserverUrl = homeserverUrl;
        _username = username;
        _password = password;
        _sessionDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VXChat", "matrix");
    }

    public async Task InitializeAsync()
    {
        var dataPath = Path.Combine(_sessionDir, "data");
        var cachePath = Path.Combine(_sessionDir, "cache");
        Directory.CreateDirectory(dataPath);
        Directory.CreateDirectory(cachePath);

        _client = await new ClientBuilder()
            .SessionPaths(dataPath, cachePath)
            .HomeserverUrl(_homeserverUrl)
            .SlidingSyncVersionBuilder(SlidingSyncVersionBuilder.DiscoverNative)
            .AutoEnableBackups(true)
            .AutoEnableCrossSigning(true)
            .ThreadsEnabled(true, false)
            .Build();

        // Login or restore session
        var sessionFile = Path.Combine(_sessionDir, "session.json");
        if (File.Exists(sessionFile))
        {
            var json = File.ReadAllText(sessionFile);
            var saved = JsonSerializer.Deserialize<SavedSession>(json)!;
            var session = new Session(
                AccessToken: saved.AccessToken,
                RefreshToken: saved.RefreshToken,
                UserId: saved.UserId,
                DeviceId: saved.DeviceId,
                HomeserverUrl: saved.HomeserverUrl,
                OidcData: saved.OidcData,
                SlidingSyncVersion: saved.SlidingSyncVersionValue == 1
                    ? SlidingSyncVersion.Native : SlidingSyncVersion.None);
            await _client.RestoreSession(session);
        }
        else
        {
            await _client.Login(_username, _password, "VXChat", null);
            var session = _client.Session();
            var saved = new SavedSession(
                session.AccessToken, session.RefreshToken,
                session.UserId, session.DeviceId,
                session.HomeserverUrl, session.OidcData,
                (int)session.SlidingSyncVersion);
            File.WriteAllText(sessionFile, JsonSerializer.Serialize(saved));
        }

        // Start sync
        using var syncBuilder = _client.SyncService();
        _syncService = await syncBuilder.Finish();

        var syncWaiter = new SyncStateWaiter();
        _syncStateHandle = _syncService.State(syncWaiter);
        await _syncService.Start();
        await syncWaiter.WaitForRunning(TimeSpan.FromSeconds(30));

        // Wait for e2ee initialization (cross-signing bootstrap, backup setup, recovery setup)
        System.Diagnostics.Debug.WriteLine("[VXChat] Waiting for e2ee initialization...");
        await _client.Encryption().WaitForE2eeInitializationTasks();
        System.Diagnostics.Debug.WriteLine("[VXChat] E2EE initialization complete");

        // Set up encryption recovery — download key backup to decrypt old messages
        await SetupEncryptionRecovery();

        // Wait for room list
        _roomListService = _syncService.RoomListService();
        _allRooms = await _roomListService.AllRooms();

        var loadingWaiter = new LoadingStateWaiter();
        var loadingResult = _allRooms.LoadingState(loadingWaiter);
        _loadingStateHandle = loadingResult.StateStream;

        if (loadingResult.State is not RoomListLoadingState.Loaded)
            await loadingWaiter.WaitForLoaded(TimeSpan.FromSeconds(30));

        // Snapshot all joined rooms and subscribe to updates
        Log("Initial room snapshot...");
        SnapshotAndSubscribeRooms();

        // Listen for new rooms arriving via sync (sliding sync delivers incrementally)
        var entriesListener = new RoomEntriesChangeListener(this);
        var entriesResult = _allRooms.EntriesWithDynamicAdapters(200, entriesListener);
        _roomListEntriesHandle = entriesResult.EntriesStream();
        _roomListController = entriesResult.Controller();

        // Delayed re-snapshot: sliding sync may deliver rooms after initial load
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000);
            var before = _roomState.Count;
            SnapshotAndSubscribeRooms();
            var after = _roomState.Count;
            Log($"Delayed re-snapshot: {before} → {after} rooms");
            if (after != before)
                NotifyRoomListChanged();
        });
    }

    private void SnapshotAndSubscribeRooms()
    {
        if (_client is null) return;
        var allRooms = _client.Rooms();
        int total = allRooms.Count(), joined = 0, newRooms = 0, spaces = 0;
        foreach (var room in allRooms)
        {
            if (room.Membership() != Membership.Joined) continue;
            joined++;
            try
            {
                var roomId = room.Id();
                if (_roomState.ContainsKey(roomId)) continue; // already tracked

                var info = room.RoomInfo().GetAwaiter().GetResult();
                if (info.IsSpace) { spaces++; continue; }

                newRooms++;
                _roomState[info.Id] = SnapshotRoom(info);
                var listener = new RoomUpdateListener(info.Id, this);
                var handle = room.SubscribeToRoomInfoUpdates(listener);
                _roomInfoHandles.Add(handle);
            }
            catch { }
        }
        Log($"SnapshotAndSubscribeRooms: total={total}, joined={joined}, newRooms={newRooms}, spaces={spaces}, tracked={_roomState.Count}");
    }

    private async Task SetupEncryptionRecovery()
    {
        if (_client is null) return;

        try
        {
            var encryption = _client.Encryption();
            var recoveryState = encryption.RecoveryState();
            System.Diagnostics.Debug.WriteLine($"[VXChat] Recovery state: {recoveryState}");

            if (recoveryState == RecoveryState.Enabled)
            {
                // Recovery exists and we have access — backups auto-enabled via ClientBuilder
                System.Diagnostics.Debug.WriteLine("[VXChat] Recovery already enabled, key backup accessible.");
                return;
            }

            if (recoveryState is RecoveryState.Incomplete or RecoveryState.Disabled or RecoveryState.Unknown)
            {
                // Recovery key exists on server but we don't have it — check if backup exists
                var backupExists = await encryption.BackupExistsOnServer();
                System.Diagnostics.Debug.WriteLine($"[VXChat] Backup exists on server: {backupExists}, recovery state: {recoveryState}");

                if (backupExists)
                {
                    // We need the recovery key to access the backup
                    var recoveryKey = await RequestRecoveryKey();
                    if (recoveryKey is { Length: > 0 })
                    {
                        await encryption.Recover(recoveryKey);
                        System.Diagnostics.Debug.WriteLine("[VXChat] Recovery successful — key backup accessible.");
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine("[VXChat] No recovery key provided — encrypted messages will remain unreadable.");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VXChat] Encryption recovery setup failed: {ex.Message}");
        }
    }

    private async Task<string?> RequestRecoveryKey()
    {
        if (RecoveryKeyRequired is { } handler)
        {
            try { return await handler(); }
            catch { return null; }
        }
        return null;
    }

    public Task<IImmutableList<MatrixRoom>> GetRoomsAsync(CancellationToken ct)
    {
        var rooms = _roomState.Values
            .OrderByDescending(r => r.UnreadCount)
            .ThenBy(r => r.Name)
            .Select(r => new MatrixRoom(
                r.RoomId, r.Name, r.AvatarInitial, r.AvatarColor,
                r.UnreadCount, HomeSpace.Id, r.IsDirect))
            .ToImmutableList();
        Log($"GetRoomsAsync: _roomState={_roomState.Count}, returning={rooms.Count}");

        return Task.FromResult<IImmutableList<MatrixRoom>>(rooms);
    }

    public async Task<IImmutableList<AppTimelineEvent>> GetTimelineEventsAsync(string roomId, CancellationToken ct)
    {
        if (_client is null) return ImmutableList<AppTimelineEvent>.Empty;

        // Dispose previous timeline listener
        _timelineListenerHandle?.Dispose();
        _timelineListenerHandle = null;
        _subscribedRoomId = roomId;

        try
        {
            var room = _client.GetRoom(roomId);
            if (room is null) return ImmutableList<AppTimelineEvent>.Empty;

            var timeline = await room.Timeline();

            // Collect initial items and keep listening for updates (decryption, new messages)
            var collector = new TimelineCollector(roomId, events =>
            {
                TimelineUpdated?.Invoke(roomId, events);

                // If a thread is being viewed, also forward filtered thread updates
                if (_activeThreadRootId is { } threadId)
                {
                    var threadEvents = FilterThreadEvents(events, threadId);
                    ThreadTimelineUpdated?.Invoke(roomId, threadId, threadEvents);
                }
            });
            _activeCollector = collector;
            _timelineListenerHandle = await timeline.AddListener(collector);

            // Paginate backwards to get history — SDK may return partial batches
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var countBefore = collector.ItemCount;
                try
                {
                    var hitStart = await timeline.PaginateBackwards(50);
                    Log($"PaginateBackwards[{attempt}]: hitStart={hitStart}, items={collector.ItemCount}");
                    if (hitStart || collector.ItemCount >= 60) break;
                }
                catch { break; }
                await Task.Delay(200, ct);
                if (collector.ItemCount == countBefore) break; // no new items
            }

            // Final settle delay for last batch of diffs
            await Task.Delay(300, ct);

            return collector.BuildEvents(roomId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VXChat] GetTimelineEvents failed for {roomId}: {ex.Message}");
            return ImmutableList<AppTimelineEvent>.Empty;
        }
    }

    public Task<IImmutableList<AppTimelineEvent>> GetThreadMessagesAsync(string roomId, string threadRootEventId, CancellationToken ct)
    {
        _activeThreadRootId = threadRootEventId;

        if (_activeCollector is null || _subscribedRoomId != roomId)
            return Task.FromResult<IImmutableList<AppTimelineEvent>>(ImmutableList<AppTimelineEvent>.Empty);

        var allEvents = _activeCollector.BuildEvents(roomId);
        var threadEvents = FilterThreadEvents(allEvents, threadRootEventId);
        return Task.FromResult(threadEvents);
    }

    private static IImmutableList<AppTimelineEvent> FilterThreadEvents(IImmutableList<AppTimelineEvent> allEvents, string threadRootEventId)
    {
        return allEvents
            .Where(e => e.Id == threadRootEventId || e.ThreadId == threadRootEventId)
            .OrderBy(e => e.Timestamp)
            .Select(e => e.Id == threadRootEventId
                ? e with { ThreadReplyCount = 0, ThreadLastReply = null }  // Hide thread indicator on root inside thread view
                : e)
            .ToImmutableList();
    }

    private static AppTimelineEvent? MapTimelineItem(TimelineItem item, string roomId)
    {
        var evt = item.AsEvent();
        if (evt is null) return null;

        var content = evt.Content;
        string body;
        var eventType = AppTimelineEventType.Message;
        string? fileName = null;
        string? fileUrl = null;
        string? mediaSourceJson = null;

        switch (content)
        {
            case TimelineItemContent.MsgLike { Content.Kind: MsgLikeKind.Message msg }:
                body = msg.Content.Body;
                if (msg.Content.MsgType is MessageType.File f)
                {
                    eventType = AppTimelineEventType.FileAttachment;
                    fileName = f.Content.Filename ?? msg.Content.Body;
                    try { fileUrl = f.Content.Source.Url(); } catch { }
                    try { mediaSourceJson = f.Content.Source.ToJson(); } catch { }
                }
                else if (msg.Content.MsgType is MessageType.Image img)
                {
                    eventType = AppTimelineEventType.FileAttachment;
                    fileName = msg.Content.Body;
                    try { fileUrl = img.Content.Source.Url(); } catch { }
                    try { mediaSourceJson = img.Content.Source.ToJson(); } catch { }
                }
                else if (msg.Content.MsgType is MessageType.Audio aud)
                {
                    eventType = AppTimelineEventType.FileAttachment;
                    fileName = msg.Content.Body;
                    try { fileUrl = aud.Content.Source.Url(); } catch { }
                    try { mediaSourceJson = aud.Content.Source.ToJson(); } catch { }
                }
                else if (msg.Content.MsgType is MessageType.Video vid)
                {
                    eventType = AppTimelineEventType.FileAttachment;
                    fileName = msg.Content.Body;
                    try { fileUrl = vid.Content.Source.Url(); } catch { }
                    try { mediaSourceJson = vid.Content.Source.ToJson(); } catch { }
                }
                break;

            case TimelineItemContent.MsgLike { Content.Kind: MsgLikeKind.Sticker s }:
                body = $"[sticker: {s.Body}]";
                break;

            case TimelineItemContent.MsgLike { Content.Kind: MsgLikeKind.Poll p }:
                body = $"[poll: {p.Question}]";
                break;

            case TimelineItemContent.MsgLike { Content.Kind: MsgLikeKind.Redacted }:
                body = "[message deleted]";
                break;

            case TimelineItemContent.MsgLike { Content.Kind: MsgLikeKind.UnableToDecrypt }:
                body = "[encrypted message]";
                eventType = AppTimelineEventType.EncryptionEnabled;
                break;

            // Filter out state events — only show messages
            case TimelineItemContent.RoomMembership:
            case TimelineItemContent.State:
            case TimelineItemContent.CallInvite:
                return null;

            default:
                body = $"[{content.GetType().Name}]";
                break;
        }

        var senderId = evt.Sender;
        var senderName = senderId;
        var senderInitial = "?";
        var senderColor = "#64748B";

        if (evt.SenderProfile is ProfileDetails.Ready ready)
        {
            senderName = ready.DisplayName ?? senderId;
            senderInitial = senderName.Length > 0 ? senderName[0].ToString().ToUpperInvariant() : "?";
        }
        {
            var hash = Math.Abs(senderId.GetHashCode());
            var colors = new[] { "#E91E63", "#9C27B0", "#673AB7", "#3F51B5", "#2196F3", "#00BCD4", "#009688", "#4CAF50", "#FF9800", "#FF5722" };
            senderColor = colors[hash % colors.Length];
        }

        var eventId = evt.EventOrTransactionId switch
        {
            EventOrTransactionId.EventId eid => eid.EventIdValue,
            EventOrTransactionId.TransactionId tid => tid.TransactionIdValue,
            _ => Guid.NewGuid().ToString()
        };

        var timestamp = DateTimeOffset.FromUnixTimeMilliseconds((long)evt.Timestamp);

        string? threadId = null;
        int threadReplyCount = 0;
        string? threadLastReply = null;
        if (content is TimelineItemContent.MsgLike msgLike)
        {
            threadId = msgLike.Content.ThreadRoot;
            if (msgLike.Content.ThreadSummary is { } summary)
                threadReplyCount = (int)summary.NumReplies();
        }

        return new AppTimelineEvent(
            eventId, roomId, senderId, senderName, senderInitial, senderColor,
            timestamp, eventType, body, threadId, threadReplyCount, threadLastReply, fileName, fileUrl, mediaSourceJson);
    }

    private sealed class TimelineCollector : TimelineListener
    {
        private readonly List<TimelineItem> _items = new();
        private readonly object _lock = new();
        private readonly string _roomId;
        private readonly Action<IImmutableList<AppTimelineEvent>>? _onUpdate;
        private bool _initialLoadComplete;

        public int ItemCount { get { lock (_lock) return _items.Count; } }

        public TimelineCollector(string roomId, Action<IImmutableList<AppTimelineEvent>>? onUpdate)
        {
            _roomId = roomId;
            _onUpdate = onUpdate;
        }

        public void OnUpdate(TimelineDiff[] diffs)
        {
            bool hasStructuralChange = false;
            lock (_lock)
            {
                foreach (var diff in diffs)
                {
                    switch (diff)
                    {
                        case TimelineDiff.Append a:
                            _items.AddRange(a.Values);
                            hasStructuralChange = true;
                            break;
                        case TimelineDiff.PushBack pb:
                            _items.Add(pb.Value);
                            hasStructuralChange = true;
                            break;
                        case TimelineDiff.PushFront pf:
                            _items.Insert(0, pf.Value);
                            hasStructuralChange = true;
                            break;
                        case TimelineDiff.Set s:
                            if ((int)s.Index < _items.Count)
                                _items[(int)s.Index] = s.Value;
                            hasStructuralChange = true; // Set = decryption update
                            break;
                        case TimelineDiff.Insert ins:
                            if ((int)ins.Index <= _items.Count)
                                _items.Insert((int)ins.Index, ins.Value);
                            hasStructuralChange = true;
                            break;
                        case TimelineDiff.Reset r:
                            _items.Clear();
                            _items.AddRange(r.Values);
                            hasStructuralChange = true;
                            break;
                        case TimelineDiff.Clear:
                            _items.Clear();
                            hasStructuralChange = true;
                            break;
                        case TimelineDiff.Remove rem:
                            if ((int)rem.Index < _items.Count)
                                _items.RemoveAt((int)rem.Index);
                            hasStructuralChange = true;
                            break;
                    }
                }
            }

            // After initial load, forward updates to the UI
            if (_initialLoadComplete && hasStructuralChange)
            {
                _onUpdate?.Invoke(BuildEvents(_roomId));
            }
        }

        public IImmutableList<AppTimelineEvent> BuildEvents(string roomId)
        {
            lock (_lock)
            {
                _initialLoadComplete = true;
                return _items
                    .Select(item => MapTimelineItem(item, roomId))
                    .Where(e => e is not null)
                    .Cast<AppTimelineEvent>()
                    .ToImmutableList();
            }
        }
    }

    internal void OnRoomInfoChanged(string roomId, RoomInfo info)
    {
        if (info.IsSpace) return;
        _roomState[roomId] = SnapshotRoom(info);
        // Room info updates (unread counts, typing, etc.) update the snapshot but
        // do NOT trigger a full list replacement — that causes ListView to reset
        // scroll position and flicker. Only structural changes (room added/removed)
        // trigger RoomListChanged.
    }

    private void NotifyRoomListChanged()
    {
        _debounceTimer?.Dispose();
        _debounceTimer = new System.Threading.Timer(_ =>
        {
            var rooms = GetRoomsAsync(CancellationToken.None).Result;
            Log($"NotifyRoomListChanged: firing with {rooms.Count} rooms");
            RoomListChanged?.Invoke(rooms);
        }, null, 500, Timeout.Infinite);
    }

    private static RoomSnapshot SnapshotRoom(RoomInfo info)
    {
        var name = info.DisplayName ?? "(unnamed)";
        var initial = name.Length > 0 ? name[0].ToString().ToUpperInvariant() : "?";
        var color = info.IsDirect ? "#8B5CF6" : "#3B82F6";
        var unread = (int)Math.Min(info.NumUnreadMessages, int.MaxValue);

        return new RoomSnapshot(info.Id, name, initial, color, unread, info.IsDirect);
    }

    public async Task<string?> DownloadMediaToFileAsync(string mediaSourceJson, string? fileName)
    {
        if (_client is null) return null;

        try
        {
            var source = MediaSource.FromJson(mediaSourceJson);

            // Determine MIME type from file extension (best effort)
            var ext = Path.GetExtension(fileName)?.ToLowerInvariant() ?? "";
            var mimeType = ext switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".mp4" => "video/mp4",
                ".mp3" => "audio/mpeg",
                ".ogg" => "audio/ogg",
                ".wav" => "audio/wav",
                ".txt" => "text/plain",
                ".html" => "text/html",
                ".doc" or ".docx" => "application/msword",
                ".xls" or ".xlsx" => "application/vnd.ms-excel",
                _ => "application/octet-stream"
            };

            var tempDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VXChat", "media");
            Directory.CreateDirectory(tempDir);

            // Build a unique filename using the media ID from the mxc URL
            string? stableFileName = null;
            try
            {
                var mxcUrl = source.Url(); // e.g. mxc://server/mediaId
                var mediaId = mxcUrl[(mxcUrl.LastIndexOf('/') + 1)..];
                var fileExt = Path.GetExtension(fileName);
                var baseName = Path.GetFileNameWithoutExtension(fileName);
                stableFileName = $"{baseName}_{mediaId}{fileExt}";
            }
            catch { }

            // If we already downloaded this exact media, return the cached path
            if (stableFileName is not null)
            {
                var existingPath = System.IO.Path.Combine(tempDir, stableFileName);
                if (File.Exists(existingPath))
                    return existingPath;
            }

            var handle = await _client.GetMediaFile(source, fileName, mimeType, true, tempDir);
            var tempPath = handle.Path();

            // Persist with stable name
            if (stableFileName is not null && !string.IsNullOrEmpty(tempPath))
            {
                var targetPath = System.IO.Path.Combine(tempDir, stableFileName);
                if (tempPath != targetPath)
                {
                    handle.Persist(targetPath);
                    return targetPath;
                }
            }

            return tempPath;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VXChat] DownloadMediaToFile failed: {ex.Message}");
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _debounceTimer?.Dispose();
        _timelineListenerHandle?.Dispose();
        _roomListEntriesHandle?.Dispose();
        _roomListController?.Dispose();
        foreach (var h in _roomInfoHandles) try { h.Dispose(); } catch { }
        _loadingStateHandle?.Dispose();
        _syncStateHandle?.Dispose();

        if (_syncService is not null)
        {
            try { await _syncService.Stop(); } catch { }
            _syncService.Dispose();
        }

        _allRooms?.Dispose();
        _roomListService?.Dispose();
        _client?.Dispose();
    }

    private static void Log(string message)
    {
#if __ANDROID__
        Android.Util.Log.Info("VXChat", message);
#else
        System.Diagnostics.Debug.WriteLine($"[VXChat] {message}");
#endif
    }

    private record RoomSnapshot(string RoomId, string Name, string AvatarInitial, string AvatarColor, int UnreadCount, bool IsDirect);

    private record SavedSession(
        string AccessToken, string? RefreshToken,
        string UserId, string DeviceId,
        string HomeserverUrl, string? OidcData,
        int SlidingSyncVersionValue);

    private sealed class RoomUpdateListener : RoomInfoListener
    {
        private readonly string _roomId;
        private readonly MatrixBridgeService _service;

        public RoomUpdateListener(string roomId, MatrixBridgeService service)
        {
            _roomId = roomId;
            _service = service;
        }

        public void Call(RoomInfo info) => _service.OnRoomInfoChanged(_roomId, info);
    }

    private sealed class SyncStateWaiter : SyncServiceStateObserver
    {
        private readonly TaskCompletionSource<bool> _tcs = new();

        public void OnUpdate(SyncServiceState state)
        {
            if (state == SyncServiceState.Running) _tcs.TrySetResult(true);
            if (state is SyncServiceState.Error or SyncServiceState.Terminated) _tcs.TrySetResult(false);
        }

        public async Task<bool> WaitForRunning(TimeSpan timeout)
        {
            var completed = await Task.WhenAny(_tcs.Task, Task.Delay(timeout));
            return completed == _tcs.Task && await _tcs.Task;
        }
    }

    private sealed class RoomEntriesChangeListener : RoomListEntriesListener
    {
        private readonly MatrixBridgeService _service;

        public RoomEntriesChangeListener(MatrixBridgeService service) => _service = service;

        public void OnUpdate(RoomListEntriesUpdate[] roomEntriesUpdate)
        {
            var beforeCount = _service._roomState.Count;
            _service.SnapshotAndSubscribeRooms();
            var afterCount = _service._roomState.Count;
            Log($"RoomEntriesChangeListener.OnUpdate: {roomEntriesUpdate.Length} updates, rooms {beforeCount} → {afterCount}");
            // Always notify — entries listener fires infrequently (structural changes only)
            _service.NotifyRoomListChanged();
        }
    }

    private sealed class LoadingStateWaiter : RoomListLoadingStateListener
    {
        private readonly TaskCompletionSource<bool> _tcs = new();

        public void OnUpdate(RoomListLoadingState state)
        {
            if (state is RoomListLoadingState.Loaded) _tcs.TrySetResult(true);
        }

        public async Task<bool> WaitForLoaded(TimeSpan timeout)
        {
            var completed = await Task.WhenAny(_tcs.Task, Task.Delay(timeout));
            return completed == _tcs.Task;
        }
    }
}
#endif
