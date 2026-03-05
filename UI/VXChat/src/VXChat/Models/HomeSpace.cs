namespace VXChat.Models;

public static class HomeSpace
{
    public const string Id = "space-home";

    public static readonly SpaceNode Node = new(
        Id, "Home", "H", "#10B981", Depth: 0,
        ImmutableList<SpaceNode>.Empty,
        ImmutableList<MatrixRoom>.Empty);
}
