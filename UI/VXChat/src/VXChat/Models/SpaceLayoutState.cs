namespace VXChat.Models;

/// <summary>
/// Snapshot of dock/tab layout for a space, persisted across space switches and app restarts.
/// </summary>
public record SpaceLayoutState(
    MatrixRoom? SelectedRoom,
    IImmutableList<TabItem> OpenTabs,
    TabItem? ActiveTab,
    IImmutableList<TabItem> OpenThreadTabs,
    TabItem? ActiveThreadTab,
    double SplitterLeftRatio,
    double SplitterRightRatio
);
