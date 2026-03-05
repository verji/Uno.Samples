#if !__WASM__ && !__ANDROID__
using System.Collections.Concurrent;
using System.Text.Json;
using uniffi.matrix_sdk_ffi;
using VXChat.Models;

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
    private readonly ConcurrentDictionary<string, RoomSnapshot> _roomState = new();
    private System.Threading.Timer? _debounceTimer;

    public event Action<IImmutableList<MatrixRoom>>? RoomListChanged;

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

        // Wait for room list
        _roomListService = _syncService.RoomListService();
        _allRooms = await _roomListService.AllRooms();

        var loadingWaiter = new LoadingStateWaiter();
        var loadingResult = _allRooms.LoadingState(loadingWaiter);
        _loadingStateHandle = loadingResult.StateStream;

        if (loadingResult.State is not RoomListLoadingState.Loaded)
            await loadingWaiter.WaitForLoaded(TimeSpan.FromSeconds(30));

        // Snapshot all joined rooms and subscribe to updates
        foreach (var room in _client.Rooms())
        {
            if (room.Membership() != Membership.Joined) continue;
            try
            {
                var info = await room.RoomInfo();
                if (info.IsSpace) continue;

                _roomState[info.Id] = SnapshotRoom(info);
                var listener = new RoomUpdateListener(info.Id, this);
                var handle = room.SubscribeToRoomInfoUpdates(listener);
                _roomInfoHandles.Add(handle);
            }
            catch { }
        }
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

        return Task.FromResult<IImmutableList<MatrixRoom>>(rooms);
    }

    internal void OnRoomInfoChanged(string roomId, RoomInfo info)
    {
        if (info.IsSpace) return;
        _roomState[roomId] = SnapshotRoom(info);
        DebouncedNotify();
    }

    private void DebouncedNotify()
    {
        _debounceTimer?.Dispose();
        _debounceTimer = new System.Threading.Timer(_ =>
        {
            var rooms = GetRoomsAsync(CancellationToken.None).Result;
            RoomListChanged?.Invoke(rooms);
        }, null, 200, Timeout.Infinite);
    }

    private static RoomSnapshot SnapshotRoom(RoomInfo info)
    {
        var name = info.DisplayName ?? "(unnamed)";
        var initial = name.Length > 0 ? name[0].ToString().ToUpperInvariant() : "?";
        var color = info.IsDirect ? "#8B5CF6" : "#3B82F6";
        var unread = (int)Math.Min(info.NumUnreadMessages, int.MaxValue);

        return new RoomSnapshot(info.Id, name, initial, color, unread, info.IsDirect);
    }

    public async ValueTask DisposeAsync()
    {
        _debounceTimer?.Dispose();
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
