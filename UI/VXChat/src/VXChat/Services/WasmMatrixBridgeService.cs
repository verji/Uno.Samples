#if __WASM__
using System.Text.Json;
using Uno.Foundation;
using VXChat.Models;

namespace VXChat.Services;

public sealed partial class WasmMatrixBridgeService : IRoomDataProvider
{
    private readonly string _homeserverUrl;
    private readonly string _username;
    private readonly string _password;
    private string? _subscribedRoomId;
    private CancellationTokenSource? _updateLoopCts;
    private CancellationTokenSource? _roomListLoopCts;

    public event Action<IImmutableList<MatrixRoom>>? RoomListChanged;
    public event Func<Task<string?>>? RecoveryKeyRequired;

    public WasmMatrixBridgeService(string homeserverUrl, string username, string password)
    {
        _homeserverUrl = homeserverUrl;
        _username = username;
        _password = password;
    }

    public async Task InitializeAsync()
    {
        // Ensure MatrixInterop.js is loaded (Uno 6.x doesn't auto-bundle WasmScripts)
        await WebAssemblyRuntime.InvokeAsync(
            @"(function() {
                if (typeof globalThis.MatrixInterop !== 'undefined') return Promise.resolve('already loaded');
                return new Promise(function(resolve, reject) {
                    var s = document.createElement('script');
                    s.src = '/MatrixInterop.js';
                    s.onload = function() { resolve('loaded'); };
                    s.onerror = function() { reject(new Error('Failed to load MatrixInterop.js')); };
                    document.head.appendChild(s);
                });
            })()");

        var escaped = EscapeJs(_homeserverUrl);
        var userEsc = EscapeJs(_username);
        var passEsc = EscapeJs(_password);
        var result = await WebAssemblyRuntime.InvokeAsync(
            $"MatrixInterop.initialize('{escaped}', '{userEsc}', '{passEsc}')");
        Console.WriteLine($"[VXChat-WASM] Initialize: {result}");

        await SetupEncryptionRecovery();
        StartRoomListUpdateLoop();
    }

    private void StartRoomListUpdateLoop()
    {
        _roomListLoopCts?.Cancel();
        _roomListLoopCts = new CancellationTokenSource();
        var ct = _roomListLoopCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var result = await WebAssemblyRuntime.InvokeAsync(
                        "MatrixInterop.waitForRoomListUpdate()");

                    if (ct.IsCancellationRequested) break;

                    if (result == "true")
                    {
                        // Small delay to let sliding sync deliver more rooms in batch
                        await Task.Delay(500, ct);

                        var rooms = await GetRoomsAsync(ct);
                        Console.WriteLine($"[VXChat-WASM] Room list updated: {rooms.Count} rooms");
                        RoomListChanged?.Invoke(rooms);
                    }
                }
                catch (TaskCanceledException) { break; }
                catch (Exception ex)
                {
                    Console.WriteLine($"[VXChat-WASM] Room list loop error: {ex.Message}");
                    await Task.Delay(3000, ct);
                }
            }
        }, ct);
    }

    private async Task SetupEncryptionRecovery()
    {
        try
        {
            var recoveryState = WebAssemblyRuntime.InvokeJS("MatrixInterop.getRecoveryState()");
            Console.WriteLine($"[VXChat-WASM] Recovery state: {recoveryState}");

            if (recoveryState == "Enabled") return;

            if (recoveryState is "Incomplete" or "Disabled" or "Unknown")
            {
                var backupResult = await WebAssemblyRuntime.InvokeAsync(
                    "MatrixInterop.backupExistsOnServer()");
                var backupExists = backupResult == "true";

                if (backupExists && RecoveryKeyRequired is { } handler)
                {
                    var key = await handler();
                    if (key is { Length: > 0 })
                    {
                        var ok = await WebAssemblyRuntime.InvokeAsync(
                            $"MatrixInterop.recover('{EscapeJs(key)}')");
                        Console.WriteLine($"[VXChat-WASM] Recovery: {ok}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VXChat-WASM] Recovery setup failed: {ex.Message}");
        }
    }

    private static readonly JsonSerializerOptions _jsonOptions = WasmJsonContext.Default.Options;

    public Task<IImmutableList<MatrixRoom>> GetRoomsAsync(CancellationToken ct)
    {
        var json = WebAssemblyRuntime.InvokeJS("MatrixInterop.getRooms()");
        try
        {
            var dtos = JsonSerializer.Deserialize<List<WasmRoomDto>>(json ?? "[]", _jsonOptions) ?? new();

            var rooms = dtos
                .OrderByDescending(r => r.unreadCount)
                .ThenBy(r => r.name)
                .Select(r =>
                {
                    var initial = r.name.Length > 0 ? r.name[0].ToString().ToUpperInvariant() : "?";
                    var color = r.isDirect ? "#8B5CF6" : "#3B82F6";
                    return new MatrixRoom(r.id, r.name, initial, color, r.unreadCount, HomeSpace.Id, r.isDirect);
                })
                .ToImmutableList();

            return Task.FromResult<IImmutableList<MatrixRoom>>(rooms);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VXChat-WASM] GetRoomsAsync FAILED: {ex.GetType().Name}: {ex.Message}");
            return Task.FromResult<IImmutableList<MatrixRoom>>(ImmutableList<MatrixRoom>.Empty);
        }
    }

    /// <summary>
    /// Subscribes to the room's timeline via the Rust SDK listener.
    /// Returns the initial snapshot (may be empty if sync hasn't delivered yet).
    /// All updates — including the first events after sync — flow through TimelineUpdated.
    /// No races: one channel, one flow.
    /// </summary>
    public async Task<IImmutableList<TimelineEvent>> GetTimelineEventsAsync(string roomId, CancellationToken ct)
    {
        // Cancel previous update loop
        _updateLoopCts?.Cancel();
        _updateLoopCts = new CancellationTokenSource();
        var loopCt = _updateLoopCts.Token;

        // Unsubscribe from previous room
        if (_subscribedRoomId is not null && _subscribedRoomId != roomId)
        {
            WebAssemblyRuntime.InvokeJS($"MatrixInterop.unsubscribeFromRoom('{EscapeJs(_subscribedRoomId)}')");
        }
        _subscribedRoomId = roomId;

        // Subscribe — returns whatever's in the event cache right now
        var json = await WebAssemblyRuntime.InvokeAsync(
            $"MatrixInterop.subscribeToRoom('{EscapeJs(roomId)}')");
        var initialEvents = DeserializeEvents(json);
        _lastTimelineSnapshot = initialEvents;
        _lastTimelineRoomId = roomId;
        Console.WriteLine($"[VXChat-WASM] Subscribed to {roomId}: {initialEvents.Count} initial events");
        var initialCount = initialEvents.Count;

        // Start the update loop. Drains first result to avoid redundant re-render.
        _ = Task.Run(async () =>
        {
            // Clear any diffs that accumulated during initial load
            // by doing one "drain" call before entering the real loop.
            try
            {
                var drainJson = await WebAssemblyRuntime.InvokeAsync(
                    $"MatrixInterop.waitForTimelineUpdate('{EscapeJs(roomId)}')");
                if (!loopCt.IsCancellationRequested && !string.IsNullOrEmpty(drainJson) && drainJson != "[]")
                {
                    var drainEvents = DeserializeEvents(drainJson);
                    // Only forward if actually new content (not the same data we already returned)
                    if (drainEvents.Count != initialCount)
                    {
                        Console.WriteLine($"[VXChat-WASM] Post-init update: {drainEvents.Count} events (was {initialCount})");
                        TimelineUpdated?.Invoke(roomId, drainEvents);
                    }
                    else
                    {
                        Console.WriteLine($"[VXChat-WASM] Drained redundant update ({drainEvents.Count} events)");
                    }
                }
            }
            catch (TaskCanceledException) { return; }
            catch (Exception ex)
            {
                Console.WriteLine($"[VXChat-WASM] Drain error: {ex.Message}");
            }

            while (!loopCt.IsCancellationRequested)
            {
                try
                {
                    var updateJson = await WebAssemblyRuntime.InvokeAsync(
                        $"MatrixInterop.waitForTimelineUpdate('{EscapeJs(roomId)}')");

                    if (loopCt.IsCancellationRequested) break;

                    if (string.IsNullOrEmpty(updateJson) || updateJson == "[]")
                    {
                        await Task.Delay(2000, loopCt);
                        continue;
                    }

                    var events = DeserializeEvents(updateJson);
                    _lastTimelineSnapshot = events;
                    Console.WriteLine($"[VXChat-WASM] Timeline update for {roomId}: {events.Count} events");

                    TimelineUpdated?.Invoke(roomId, events);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[VXChat-WASM] Update loop error: {ex.Message}");
                    await Task.Delay(1000, loopCt);
                }
            }
        }, loopCt);

        return initialEvents;
    }

    /// <summary>
    /// Fired when the timeline updates asynchronously (new messages, decryption, etc.)
    /// The MainModel can subscribe to this to update the ListState.
    /// </summary>
    public event Action<string, IImmutableList<TimelineEvent>>? TimelineUpdated;
    public event Action<string, string, IImmutableList<TimelineEvent>>? ThreadTimelineUpdated;

    // Cache the latest timeline snapshot per room so thread filtering works
    private IImmutableList<TimelineEvent> _lastTimelineSnapshot = ImmutableList<TimelineEvent>.Empty;
    private string? _lastTimelineRoomId;

    public Task<IImmutableList<TimelineEvent>> GetThreadMessagesAsync(string roomId, string threadRootEventId, CancellationToken ct)
    {
        // Filter from the latest timeline snapshot for this room
        if (_lastTimelineRoomId != roomId || _lastTimelineSnapshot.Count == 0)
            return Task.FromResult<IImmutableList<TimelineEvent>>(ImmutableList<TimelineEvent>.Empty);

        var threadEvents = _lastTimelineSnapshot
            .Where(e => e.Id == threadRootEventId || e.ThreadId == threadRootEventId)
            .OrderBy(e => e.Timestamp)
            .Select(e => e.Id == threadRootEventId
                ? e with { ThreadReplyCount = 0, ThreadLastReply = null }
                : e)
            .ToImmutableList();
        return Task.FromResult<IImmutableList<TimelineEvent>>(threadEvents);
    }

    private static IImmutableList<TimelineEvent> DeserializeEvents(string? json)
    {
        if (string.IsNullOrEmpty(json) || json == "[]")
            return ImmutableList<TimelineEvent>.Empty;

        var dtos = JsonSerializer.Deserialize<List<WasmTimelineDto>>(json, _jsonOptions) ?? new();
        return dtos.Select(DtoToEvent).Where(e => e is not null).Cast<TimelineEvent>().ToImmutableList();
    }

    private static TimelineEvent? DtoToEvent(WasmTimelineDto d)
    {
        var evtType = d.eventType switch
        {
            "FileAttachment" => TimelineEventType.FileAttachment,
            "EncryptionEnabled" => TimelineEventType.EncryptionEnabled,
            _ => TimelineEventType.Message
        };

        return new TimelineEvent(
            d.id, d.roomId, d.senderId, d.senderName, d.senderInitial, d.senderColor,
            DateTimeOffset.FromUnixTimeMilliseconds(d.timestamp), evtType,
            d.content, d.threadId, d.threadReplyCount, d.threadLastReply, d.fileName, d.fileUrl, d.mediaSourceJson);
    }

    public async Task<string?> DownloadMediaToFileAsync(string mediaSourceJson, string? fileName)
    {
        try
        {
            var escapedJson = EscapeJs(mediaSourceJson);
            var escapedName = EscapeJs(fileName ?? "download");
            var result = await WebAssemblyRuntime.InvokeAsync(
                $"MatrixInterop.downloadMedia('{escapedJson}', '{escapedName}')");
            // Returns "true" on success — but the file is downloaded by the browser, not to a path
            return result == "true" ? "browser-download" : null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VXChat-WASM] DownloadMedia failed: {ex.Message}");
            return null;
        }
    }

    public ValueTask DisposeAsync()
    {
        _roomListLoopCts?.Cancel();
        _updateLoopCts?.Cancel();
        if (_subscribedRoomId is not null)
        {
            WebAssemblyRuntime.InvokeJS($"MatrixInterop.unsubscribeFromRoom('{EscapeJs(_subscribedRoomId)}')");
        }
        return ValueTask.CompletedTask;
    }

    private static string EscapeJs(string s) =>
        s.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", "\\n").Replace("\r", "\\r");

    [Uno.Extensions.Equality.ImplicitKeys(IsEnabled = false)]
    private record WasmRoomDto(string id, string name, bool isDirect, int unreadCount);
    [Uno.Extensions.Equality.ImplicitKeys(IsEnabled = false)]
    private record WasmTimelineDto(string id, string roomId, string senderId, string senderName,
        string senderInitial, string senderColor, long timestamp, string eventType,
        string content, string? fileName, string? fileUrl, string? mediaSourceJson,
        string? threadId = null, int threadReplyCount = 0, string? threadLastReply = null);

    [System.Text.Json.Serialization.JsonSerializable(typeof(List<WasmRoomDto>))]
    [System.Text.Json.Serialization.JsonSerializable(typeof(List<WasmTimelineDto>))]
    [System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    private partial class WasmJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
}
#endif
