namespace VXChat.Models;

/// <summary>
/// Recursive space tree node. Top-level nodes are tenant-spaces.
/// Any node can have child spaces and rooms.
/// </summary>
public partial record SpaceNode(
    string Id,
    string Name,
    string AvatarInitial,
    string AvatarColor,
    int Depth,
    IImmutableList<SpaceNode> Children,
    IImmutableList<MatrixRoom> Rooms
);

public partial record MatrixRoom(
    string Id,
    string Name,
    string AvatarInitial,
    string AvatarColor,
    int UnreadCount,
    string SpaceId,
    bool IsDirect
);

public partial record TimelineEvent(
    string Id,
    string RoomId,
    string SenderId,
    string SenderName,
    string SenderAvatarInitial,
    string SenderAvatarColor,
    DateTimeOffset Timestamp,
    TimelineEventType EventType,
    string Content,
    string? ThreadId,
    int ThreadReplyCount,
    string? ThreadLastReply,
    string? FileName,
    string? FileUrl,
    string? MediaSourceJson
);

public enum TimelineEventType
{
    Message,
    RoomCreated,
    RoomNameChanged,
    TopicChanged,
    MemberJoined,
    FileAttachment,
    PinnedMessage,
    EncryptionEnabled
}
