using VXChat.Presentation;
using VXChat.Services;

namespace VXChat.Models;

public partial record MainModel(IMockDataService DataService, SettingsService Settings, IRoomDataProvider? MatrixProvider)
{
    // Layout persistence per tenant space
    private readonly Dictionary<string, SpaceLayoutState> _spaceLayouts = new();
    private string? _currentTenantId;
    private bool _initialized;

    public IListState<SpaceNode> Spaces => ListState.Async(this, DataService.GetSpaces);

    public IState<SpaceNode> SelectedSpace => State<SpaceNode>.Empty(this);

    public IState<MatrixRoom> SelectedRoom => State<MatrixRoom>.Empty(this);

    public IListState<MatrixRoom> Rooms => ListState.Value(this, () => ImmutableList<MatrixRoom>.Empty);

    // Left dock: room timeline tabs
    public IListState<TabItem> OpenTabs => ListState.Value(this, () => ImmutableList<TabItem>.Empty);
    public IState<TabItem> ActiveTab => State<TabItem>.Empty(this);

    // Timeline is rendered via ObservableCollection (SpaceState.TimelineItems) for incremental updates.
    // This IListState is kept only so MVUX code generation doesn't break — not bound in XAML.
    public IListState<TimelineEvent> Timeline => ListState.Value(this, () => ImmutableList<TimelineEvent>.Empty);

    // Right dock: thread tabs
    public IListState<TabItem> OpenThreadTabs => ListState.Value(this, () => ImmutableList<TabItem>.Empty);
    public IState<TabItem> ActiveThreadTab => State<TabItem>.Empty(this);
    public IListState<TimelineEvent> ThreadTimeline => ListState.Value(this, () => ImmutableList<TimelineEvent>.Empty);

    private async ValueTask<IImmutableList<TimelineEvent>> GetTimelineForRoom(string roomId, CancellationToken ct)
    {
        if (_currentTenantId == HomeSpace.Id && MatrixProvider is not null)
            return await MatrixProvider.GetTimelineEventsAsync(roomId, ct);
        return await DataService.GetTimelineEvents(roomId, ct);
    }

    private async ValueTask<IImmutableList<TimelineEvent>> GetThreadMessagesForRoom(string roomId, string threadRootEventId, CancellationToken ct)
    {
        if (_currentTenantId == HomeSpace.Id && MatrixProvider is not null)
            return await MatrixProvider.GetThreadMessagesAsync(roomId, threadRootEventId, ct);
        return await DataService.GetThreadMessages(threadRootEventId, ct);
    }

    private void EnsureInitialized()
    {
        if (_initialized) return;
        _initialized = true;

        // Subscribe to live room list updates from Matrix provider
        if (MatrixProvider is not null)
        {
            MatrixProvider.RoomListChanged += rooms =>
            {
                Console.WriteLine($"[MainModel] RoomListChanged: {rooms.Count} rooms, currentTenant={_currentTenantId}");
                if (_currentTenantId == HomeSpace.Id)
                    _ = Rooms.UpdateAsync(_ => rooms, CancellationToken.None);
            };

            // Subscribe to live timeline updates (async diffs from SDK listener)
            MatrixProvider.TimelineUpdated += (roomId, events) =>
            {
                // Only update if this is the currently active room
                _ = ActiveTab.UpdateAsync(tab =>
                {
                    if (tab?.RoomId == roomId && !tab.IsThread)
                    {
                        var currentCount = SpaceState.TimelineItems.Count;
                        if (currentCount == events.Count && currentCount > 0)
                        {
                            Console.WriteLine($"[MainModel] Skipping redundant timeline update ({events.Count} events)");
                        }
                        else
                        {
                            Console.WriteLine($"[MainModel] Timeline update: {currentCount} → {events.Count} events");
                            SpaceState.SetTimeline(events);
                        }
                    }
                    return tab;
                }, CancellationToken.None);
            };

            // Subscribe to live thread timeline updates
            MatrixProvider.ThreadTimelineUpdated += (roomId, threadRootId, threadEvents) =>
            {
                _ = ActiveThreadTab.UpdateAsync(tab =>
                {
                    if (tab?.ParentEventId == threadRootId && tab.RoomId == roomId)
                    {
                        Console.WriteLine($"[MainModel] Thread update for {threadRootId}: {threadEvents.Count} events");
                        _ = ThreadTimeline.UpdateAsync(_ => threadEvents, CancellationToken.None);
                    }
                    return tab;
                }, CancellationToken.None);
            };
        }

        // Load persisted layouts from disk
        var persisted = Settings.LoadLayouts();
        foreach (var (spaceId, layout) in persisted)
        {
            var openTabs = layout.OpenTabs
                .Select(t => new TabItem(t.Id, t.Title, t.RoomId, t.IsThread, t.ParentEventId))
                .ToImmutableList();
            var activeTab = openTabs.FirstOrDefault(t => t.Id == layout.ActiveTabId);

            var openThreadTabs = layout.OpenThreadTabs
                .Select(t => new TabItem(t.Id, t.Title, t.RoomId, t.IsThread, t.ParentEventId))
                .ToImmutableList();
            var activeThreadTab = openThreadTabs.FirstOrDefault(t => t.Id == layout.ActiveThreadTabId);

            _spaceLayouts[spaceId] = new SpaceLayoutState(
                SelectedRoom: null,
                openTabs,
                activeTab,
                openThreadTabs,
                activeThreadTab,
                layout.SplitterLeftRatio,
                layout.SplitterRightRatio
            );
        }
    }

    /// <summary>
    /// Selects a top-level tenant space. Saves current layout, restores saved layout for target tenant.
    /// </summary>
    public async ValueTask SelectSpace(SpaceNode space, CancellationToken ct)
    {
        EnsureInitialized();

        var tenantId = space.Id;

        // Don't re-select the same tenant
        if (tenantId == _currentTenantId) return;

        // Save current tenant layout before switching (includes splitter from SpaceState)
        await SaveCurrentSpaceLayout(ct);

        _currentTenantId = tenantId;
        SpaceState.CurrentTenantId = tenantId;
        await SelectedSpace.UpdateAsync(_ => space, ct);

        IImmutableList<MatrixRoom> rooms;
        if (tenantId == HomeSpace.Id && MatrixProvider is not null)
            rooms = await MatrixProvider.GetRoomsAsync(ct);
        else
            rooms = await DataService.GetRoomsForSpace(tenantId, ct);
        Console.WriteLine($"[MainModel] SelectSpace: tenantId={tenantId}, rooms from provider={rooms.Count}");
        await Rooms.UpdateAsync(_ => rooms, ct);

        // Restore saved layout for the target tenant (or empty if none)
        if (_spaceLayouts.TryGetValue(tenantId, out var saved))
        {
            var selectedRoom = saved.SelectedRoom
                ?? (saved.ActiveTab is { IsThread: false } at
                    ? rooms.FirstOrDefault(r => r.Id == at.RoomId)
                    : null);

            await SelectedRoom.UpdateAsync(_ => selectedRoom, ct);
            await OpenTabs.UpdateAsync(_ => saved.OpenTabs, ct);
            await ActiveTab.UpdateAsync(_ => saved.ActiveTab, ct);
            await OpenThreadTabs.UpdateAsync(_ => saved.OpenThreadTabs, ct);
            await ActiveThreadTab.UpdateAsync(_ => saved.ActiveThreadTab, ct);

            SpaceState.SplitterLeftRatio = saved.SplitterLeftRatio;
            SpaceState.SplitterRightRatio = saved.SplitterRightRatio;

            // Reload timeline for active tab
            if (saved.ActiveTab is { } activeTab)
            {
                var events = await GetTimelineForRoom(activeTab.RoomId, ct);
                SpaceState.SetTimeline(events);
            }
            else
            {
                SpaceState.ClearTimeline();
            }

            // Reload thread timeline for active thread tab
            if (saved.ActiveThreadTab is { ParentEventId: { } parentId, RoomId: { } threadRoomId })
            {
                var msgs = await GetThreadMessagesForRoom(threadRoomId, parentId, ct);
                await ThreadTimeline.UpdateAsync(_ => msgs, ct);
            }
            else
            {
                await ThreadTimeline.UpdateAsync(_ => ImmutableList<TimelineEvent>.Empty, ct);
            }
        }
        else
        {
            await SelectedRoom.UpdateAsync(_ => null, ct);
            await OpenTabs.UpdateAsync(_ => ImmutableList<TabItem>.Empty, ct);
            await ActiveTab.UpdateAsync(_ => null, ct);
            SpaceState.ClearTimeline();
            await OpenThreadTabs.UpdateAsync(_ => ImmutableList<TabItem>.Empty, ct);
            await ActiveThreadTab.UpdateAsync(_ => null, ct);
            await ThreadTimeline.UpdateAsync(_ => ImmutableList<TimelineEvent>.Empty, ct);

            SpaceState.SplitterLeftRatio = 1.0;
            SpaceState.SplitterRightRatio = 0.0;
        }
    }

    private async ValueTask SaveCurrentSpaceLayout(CancellationToken ct)
    {
        if (_currentTenantId is null) return;

        MatrixRoom? selectedRoom = null;
        await SelectedRoom.UpdateAsync(r => { selectedRoom = r; return r; }, ct);

        IImmutableList<TabItem> openTabs = ImmutableList<TabItem>.Empty;
        await OpenTabs.UpdateAsync(t => { openTabs = t; return t; }, ct);

        TabItem? activeTab = null;
        await ActiveTab.UpdateAsync(t => { activeTab = t; return t; }, ct);

        IImmutableList<TabItem> openThreadTabs = ImmutableList<TabItem>.Empty;
        await OpenThreadTabs.UpdateAsync(t => { openThreadTabs = t; return t; }, ct);

        TabItem? activeThreadTab = null;
        await ActiveThreadTab.UpdateAsync(t => { activeThreadTab = t; return t; }, ct);

        var splitterLeft = SpaceState.SplitterLeftRatio;
        var splitterRight = SpaceState.SplitterRightRatio;

        _spaceLayouts[_currentTenantId] = new SpaceLayoutState(
            selectedRoom, openTabs, activeTab, openThreadTabs, activeThreadTab,
            splitterLeft, splitterRight);

        PersistAllLayouts();
    }

    private void PersistAllLayouts()
    {
        var persisted = new Dictionary<string, PersistedSpaceLayout>();
        foreach (var (spaceId, state) in _spaceLayouts)
        {
            persisted[spaceId] = new PersistedSpaceLayout
            {
                SelectedRoomId = state.SelectedRoom?.Id,
                OpenTabs = state.OpenTabs.Select(ToPersistedTab).ToList(),
                ActiveTabId = state.ActiveTab?.Id,
                OpenThreadTabs = state.OpenThreadTabs.Select(ToPersistedTab).ToList(),
                ActiveThreadTabId = state.ActiveThreadTab?.Id,
                SplitterLeftRatio = state.SplitterLeftRatio,
                SplitterRightRatio = state.SplitterRightRatio
            };
        }
        Settings.SaveLayouts(persisted);
    }

    private static PersistedTabInfo ToPersistedTab(TabItem t) => new()
    {
        Id = t.Id,
        Title = t.Title,
        RoomId = t.RoomId,
        IsThread = t.IsThread,
        ParentEventId = t.ParentEventId
    };

    /// <summary>
    /// Click-to-select: REPLACES the active tab.
    /// </summary>
    public async ValueTask SelectRoom(MatrixRoom room, CancellationToken ct)
    {
        Console.WriteLine($"[MainModel] SelectRoom: {room.Name} ({room.Id}), tenant={_currentTenantId}");
        await SelectedRoom.UpdateAsync(_ => room, ct);

        // Set up tab and ActiveTab BEFORE subscribing to timeline,
        // so TimelineUpdated events can match on ActiveTab.RoomId
        var tab = new TabItem(room.Id, room.Name, room.Id, IsThread: false, ParentEventId: null);

        TabItem? activeTab = null;
        await ActiveTab.UpdateAsync(a => { activeTab = a; return a; }, ct);

        await OpenTabs.UpdateAsync(tabs =>
        {
            if (tabs.Any(t => t.Id == tab.Id))
                return tabs;

            if (activeTab is not null)
            {
                var idx = tabs.IndexOf(activeTab);
                if (idx >= 0)
                    return tabs.SetItem(idx, tab);
            }

            if (tabs.Count == 0)
                return ImmutableList.Create(tab);

            return tabs.SetItem(tabs.Count - 1, tab);
        }, ct);

        await ActiveTab.UpdateAsync(_ => tab, ct);

        // Now subscribe — any TimelineUpdated events will match the ActiveTab
        IImmutableList<TimelineEvent> events;
        try
        {
            Console.WriteLine($"[MainModel] Calling GetTimelineForRoom...");
            events = await GetTimelineForRoom(room.Id, ct);
            Console.WriteLine($"[MainModel] Got {events.Count} timeline events");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MainModel] GetTimelineForRoom FAILED: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine($"[MainModel] Stack: {ex.StackTrace}");
            events = ImmutableList<TimelineEvent>.Empty;
        }
        SpaceState.SetTimeline(events);
    }

    /// <summary>
    /// Drag-to-dock: ADDS a new tab for the room.
    /// </summary>
    public async ValueTask DockRoom(MatrixRoom room, CancellationToken ct)
    {
        await SelectedRoom.UpdateAsync(_ => room, ct);

        var events = await DataService.GetTimelineEvents(room.Id, ct);
        SpaceState.SetTimeline(events);

        var tab = new TabItem(room.Id, room.Name, room.Id, IsThread: false, ParentEventId: null);
        await OpenTabs.UpdateAsync(tabs =>
            tabs.Any(t => t.Id == tab.Id) ? tabs : tabs.Add(tab), ct);
        await ActiveTab.UpdateAsync(_ => tab, ct);
    }

    public async ValueTask OpenThread(TimelineEvent threadRoot, CancellationToken ct)
    {
        Console.WriteLine($"[MainModel] OpenThread: rootId={threadRoot.Id}, roomId={threadRoot.RoomId}, threadId={threadRoot.ThreadId}, replyCount={threadRoot.ThreadReplyCount}");
        var tabId = $"thread-{threadRoot.Id}";
        var title = threadRoot.Content.Length > 25
            ? threadRoot.Content[..25] + "..."
            : threadRoot.Content;
        var tab = new TabItem(tabId, title, threadRoot.RoomId, IsThread: true, ParentEventId: threadRoot.Id);

        await OpenThreadTabs.UpdateAsync(tabs =>
            tabs.Any(t => t.Id == tabId) ? tabs : tabs.Add(tab), ct);
        await ActiveThreadTab.UpdateAsync(_ => tab, ct);

        var msgs = await GetThreadMessagesForRoom(threadRoot.RoomId, threadRoot.Id, ct);
        Console.WriteLine($"[MainModel] OpenThread: got {msgs.Count} thread messages");
        await ThreadTimeline.UpdateAsync(_ => msgs, ct);
    }

    /// <summary>
    /// Opens a thread as a tab in the main (left) tab strip — used when thread side panel is unavailable.
    /// </summary>
    public async ValueTask OpenThreadAsTab(TimelineEvent threadRoot, CancellationToken ct)
    {
        Console.WriteLine($"[MainModel] OpenThreadAsTab: rootId={threadRoot.Id}, roomId={threadRoot.RoomId}, threadId={threadRoot.ThreadId}, replyCount={threadRoot.ThreadReplyCount}");
        var tabId = $"thread-{threadRoot.Id}";
        var title = threadRoot.Content.Length > 25
            ? threadRoot.Content[..25] + "..."
            : threadRoot.Content;
        var tab = new TabItem(tabId, title, threadRoot.RoomId, IsThread: true, ParentEventId: threadRoot.Id);

        // Keep the room tab and add/replace the thread tab
        await OpenTabs.UpdateAsync(tabs =>
        {
            if (tabs.Any(t => t.Id == tabId)) return tabs;
            var withoutThreads = tabs.Where(t => !t.IsThread).ToImmutableList();
            return withoutThreads.Add(tab);
        }, ct);
        await ActiveTab.UpdateAsync(_ => tab, ct);

        var msgs = await GetThreadMessagesForRoom(threadRoot.RoomId, threadRoot.Id, ct);
        Console.WriteLine($"[MainModel] OpenThreadAsTab: got {msgs.Count} thread messages");
        SpaceState.SetTimeline(msgs);
    }

    public async ValueTask SwitchTab(TabItem tab, CancellationToken ct)
    {
        await ActiveTab.UpdateAsync(_ => tab, ct);
        var events = await GetTimelineForRoom(tab.RoomId, ct);
        SpaceState.SetTimeline(events);
    }

    public async ValueTask SwitchThreadTab(TabItem tab, CancellationToken ct)
    {
        await ActiveThreadTab.UpdateAsync(_ => tab, ct);
        if (tab.ParentEventId is not null)
        {
            var msgs = await GetThreadMessagesForRoom(tab.RoomId, tab.ParentEventId, ct);
            await ThreadTimeline.UpdateAsync(_ => msgs, ct);
        }
    }

    /// <summary>
    /// Closes the currently active tab if it's a thread tab. Used for back navigation.
    /// </summary>
    public async ValueTask CloseActiveThreadTab(CancellationToken ct)
    {
        TabItem? active = null;
        await ActiveTab.UpdateAsync(t => { active = t; return t; }, ct);
        if (active is { IsThread: true })
            await CloseTab(active, ct);
    }

    public async ValueTask CloseTab(TabItem tab, CancellationToken ct)
    {
        IImmutableList<TabItem>? remaining = null;
        await OpenTabs.UpdateAsync(tabs =>
        {
            remaining = tabs.Remove(tab);
            return remaining;
        }, ct);

        if (remaining is { Count: > 0 })
            await SwitchTab(remaining[^1], ct);
        else
        {
            await ActiveTab.UpdateAsync(_ => null, ct);
            SpaceState.ClearTimeline();
        }
    }

    public async ValueTask CloseThreadTab(TabItem tab, CancellationToken ct)
    {
        IImmutableList<TabItem>? remaining = null;
        await OpenThreadTabs.UpdateAsync(tabs =>
        {
            remaining = tabs.Remove(tab);
            return remaining;
        }, ct);

        if (remaining is { Count: > 0 })
            await SwitchThreadTab(remaining[^1], ct);
        else
        {
            await ActiveThreadTab.UpdateAsync(_ => null, ct);
            await ThreadTimeline.UpdateAsync(_ => ImmutableList<TimelineEvent>.Empty, ct);
        }
    }
}
