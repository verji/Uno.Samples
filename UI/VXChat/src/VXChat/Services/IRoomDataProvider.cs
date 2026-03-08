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
    /// Downloads media via the Matrix SDK (handles auth + decryption), saves to a temp file,
    /// and returns the local file path. Returns null on failure.
    /// </summary>
    Task<string?> DownloadMediaToFileAsync(string mediaSourceJson, string? fileName);
}
