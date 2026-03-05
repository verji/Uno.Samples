using VXChat.Models;

namespace VXChat.Services;

public interface IRoomDataProvider : IAsyncDisposable
{
    Task InitializeAsync();
    Task<IImmutableList<MatrixRoom>> GetRoomsAsync(CancellationToken ct);
    event Action<IImmutableList<MatrixRoom>>? RoomListChanged;
}
