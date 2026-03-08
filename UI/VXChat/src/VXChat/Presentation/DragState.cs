using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using VXChat.Models;
using VXChat.Services;

namespace VXChat.Presentation;

/// <summary>
/// Static holder for drag-and-drop state since DataPackage can't serialize our records.
/// </summary>
internal static class DragState
{
    public static MatrixRoom? DraggedRoom { get; set; }
}

/// <summary>
/// Static holder for the active tenant space ID and splitter state,
/// shared between MainModel and DockArea.
/// </summary>
internal static class SpaceState
{
    public static string? CurrentTenantId { get; set; }
    public static string? HomeserverUrl { get; set; }
    public static IRoomDataProvider? MatrixProvider { get; set; }
    public static double SplitterLeftRatio { get; set; } = 1.0;
    public static double SplitterRightRatio { get; set; }

    /// <summary>
    /// Observable timeline collection for the active room.
    /// ListView binds directly to this — incremental Add/Remove/Clear
    /// avoids the full DOM rebuild caused by ImmutableList replacement.
    /// </summary>
    public static ObservableCollection<TimelineEvent> TimelineItems { get; } = new();

    private static DispatcherQueue? _dispatcher;

    /// <summary>
    /// Must be called once from the UI thread (e.g. DockArea constructor).
    /// </summary>
    public static void InitDispatcher(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

    /// <summary>
    /// Replaces all items, ensuring UI thread access.
    /// </summary>
    public static void SetTimeline(IEnumerable<TimelineEvent> events)
    {
        if (_dispatcher is not null && !_dispatcher.HasThreadAccess)
        {
            // Materialize to avoid deferred enumeration across threads
            var list = events.ToList();
            _dispatcher.TryEnqueue(() => SetTimelineCore(list));
        }
        else
        {
            SetTimelineCore(events);
        }
    }

    /// <summary>
    /// Clears the timeline, ensuring UI thread access.
    /// </summary>
    public static void ClearTimeline()
    {
        if (_dispatcher is not null && !_dispatcher.HasThreadAccess)
            _dispatcher.TryEnqueue(() => TimelineItems.Clear());
        else
            TimelineItems.Clear();
    }

    private static void SetTimelineCore(IEnumerable<TimelineEvent> events)
    {
        TimelineItems.Clear();
        foreach (var e in events)
            TimelineItems.Add(e);
    }
}
