using Microsoft.UI.Xaml.Data;

namespace VXChat.Models;

[Bindable]
public partial record TabItem(
    string Id,
    string Title,
    string RoomId,
    bool IsThread,
    string? ParentEventId
);
