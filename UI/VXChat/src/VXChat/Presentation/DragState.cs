using VXChat.Models;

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
    public static double SplitterLeftRatio { get; set; } = 1.0;
    public static double SplitterRightRatio { get; set; }
}
