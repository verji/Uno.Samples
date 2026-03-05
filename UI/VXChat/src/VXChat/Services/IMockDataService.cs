using VXChat.Models;

namespace VXChat.Services;

public interface IMockDataService
{
    ValueTask<IImmutableList<SpaceNode>> GetSpaces(CancellationToken ct);

    /// <summary>
    /// Returns all rooms for a space and all its descendant sub-spaces.
    /// </summary>
    ValueTask<IImmutableList<MatrixRoom>> GetRoomsForSpace(string spaceId, CancellationToken ct);

    /// <summary>
    /// Returns the set of room IDs belonging to a space and all descendants.
    /// Used for isolation checks.
    /// </summary>
    IImmutableSet<string> GetRoomIdsForSpace(string spaceId);

    ValueTask<IImmutableList<TimelineEvent>> GetTimelineEvents(string roomId, CancellationToken ct);
    ValueTask<IImmutableList<TimelineEvent>> GetThreadMessages(string threadRootEventId, CancellationToken ct);
}
