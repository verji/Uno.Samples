using VXChat.Models;

namespace VXChat.Services;

public interface IRoomDataProvider : IAsyncDisposable
{
    Task InitializeAsync();
    Task<IImmutableList<MatrixRoom>> GetRoomsAsync(CancellationToken ct);
    Task<IImmutableList<TimelineEvent>> GetTimelineEventsAsync(string roomId, CancellationToken ct);
    event Action<IImmutableList<MatrixRoom>>? RoomListChanged;
    event Action<string, IImmutableList<TimelineEvent>>? TimelineUpdated;
    event Func<Task<string?>>? RecoveryKeyRequired;

    /// <summary>
    /// Returns the thread messages for a given thread root event, filtered from the room timeline.
    /// The result includes the root event itself plus all replies.
    /// </summary>
    Task<IImmutableList<TimelineEvent>> GetThreadMessagesAsync(string roomId, string threadRootEventId, CancellationToken ct);

    /// <summary>
    /// Fired when a thread's timeline updates (new reply, decryption, etc.)
    /// Parameters: roomId, threadRootEventId, updated thread messages.
    /// </summary>
    event Action<string, string, IImmutableList<TimelineEvent>>? ThreadTimelineUpdated;

    /// <summary>
    /// Downloads media via the Matrix SDK (handles auth + decryption), saves to a temp file,
    /// and returns the local file path. Returns null on failure.
    /// </summary>
    Task<string?> DownloadMediaToFileAsync(string mediaSourceJson, string? fileName);
}
