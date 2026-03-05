namespace VXChat.Models;

public partial record TabItem(
    string Id,
    string Title,
    string RoomId,
    bool IsThread,
    string? ParentEventId
);
