using VXChat.Models;

namespace VXChat.Services;

public class MockDataService : IMockDataService
{
    private readonly IImmutableList<SpaceNode> _spaces;
    private readonly Dictionary<string, IImmutableList<MatrixRoom>> _roomsBySpace;
    private readonly Dictionary<string, IImmutableSet<string>> _roomIdsBySpace;
    private readonly Dictionary<string, IImmutableList<TimelineEvent>> _eventsByRoom;
    private readonly Dictionary<string, IImmutableList<TimelineEvent>> _threadMessages;

    public MockDataService()
    {
        // --- Rooms ---

        // Kongsvinger <=> DOT
        var kongTann = new MatrixRoom("room-kong-tann", "Tannhelse", "T", "#0EA5E9", 0, "space-kong-dot", false);
        var kongPas3 = new MatrixRoom("room-kong-pas3", "Pas. 3", "P", "#8B5CF6", 0, "space-kong-pas-aktive", false);
        var kongPas4 = new MatrixRoom("room-kong-pas4", "Pas. 4", "P", "#8B5CF6", 0, "space-kong-pas-aktive", false);
        var kongPasArk = new MatrixRoom("room-kong-pas-ark", "Pas. 1 (arkivert)", "P", "#64748B", 0, "space-kong-pas-arkiv", false);
        var kongVarsel = new MatrixRoom("room-kong-varsel1", "121168 - Varsel #1", "1", "#EF4444", 1, "space-kong-saker", false);
        var kongVarsel2 = new MatrixRoom("room-kong-varsel2", "030590 - Varsel #2", "0", "#EF4444", 0, "space-kong-saker", false);
        var kongOppl = new MatrixRoom("room-kong-oppl", "Opplæring", "O", "#06B6D4", 0, "space-kong-oppl", false);
        var kongRutiner = new MatrixRoom("room-kong-rutiner", "Rutiner", "R", "#06B6D4", 0, "space-kong-oppl", false);

        // Eidskog <=> DOT
        var eidsPas1 = new MatrixRoom("room-eids-pas1", "Pas. 7", "P", "#8B5CF6", 0, "space-eids-pas", false);
        var eidsHenvisning = new MatrixRoom("room-eids-henv", "Henvisning #4", "H", "#F59E0B", 2, "space-eids-saker", false);

        // SFK - Barnevern
        var barnPas1 = new MatrixRoom("room-barn-pas1", "Barn 12", "B", "#A855F7", 0, "space-barn-pas", false);
        var barnSak1 = new MatrixRoom("room-barn-sak1", "Sak 2024-103", "S", "#EF4444", 1, "space-barn-saker", false);
        var barnOppl = new MatrixRoom("room-barn-oppl", "Opplæring BV", "O", "#06B6D4", 0, "space-sfk-barn", false);
        var barnMelding1 = new MatrixRoom("room-barn-meld1", "Melding 24-07", "M", "#F59E0B", 0, "space-barn-meldinger", false);

        // SFK - FysioErgo
        var fysioThor = new MatrixRoom("room-fysio-thor", "121168 - Thor A. Jo...", "1", "#EF4444", 1, "space-fysio-pas", false);
        var fysioKari = new MatrixRoom("room-fysio-kari", "MMDDYY-Kari Nor...", "M", "#F59E0B", 0, "space-fysio-pas", false);
        var fysioHans = new MatrixRoom("room-fysio-hans", "MMDDYY - Hans H...", "M", "#F59E0B", 0, "space-fysio-pas", false);

        // SFK - Boligtjenesten
        var boligSak1 = new MatrixRoom("room-bolig-sak1", "Boligsøknad #7", "B", "#F97316", 0, "space-sfk-bolig", false);

        // Robius
        var robiusGen = new MatrixRoom("room-robius-gen", "General", "G", "#EF4444", 0, "space-robius", false);
        var robiusDev = new MatrixRoom("room-robius-dev", "Development", "D", "#3B82F6", 0, "space-robius-dev", false);
        var robiusFront = new MatrixRoom("room-robius-front", "Frontend", "F", "#22C55E", 0, "space-robius-front", false);
        var robiusBack = new MatrixRoom("room-robius-back", "Backend", "B", "#F97316", 0, "space-robius-back", false);

        // --- Space tree (up to 3 levels deep) ---
        _spaces = ImmutableList.Create(
            new SpaceNode("space-kong-dot", "Kongsvinger <=> DOT", "K", "#22C55E", 0,
                ImmutableList.Create(
                    new SpaceNode("space-kong-pas", "Pasienter", "P", "#8B5CF6", 1,
                        ImmutableList.Create(
                            new SpaceNode("space-kong-pas-aktive", "Aktive", "A", "#8B5CF6", 2,
                                ImmutableList<SpaceNode>.Empty,
                                ImmutableList.Create(kongPas3, kongPas4)),
                            new SpaceNode("space-kong-pas-arkiv", "Arkiv", "A", "#64748B", 2,
                                ImmutableList<SpaceNode>.Empty,
                                ImmutableList.Create(kongPasArk))
                        ),
                        ImmutableList<MatrixRoom>.Empty),
                    new SpaceNode("space-kong-saker", "Saker", "S", "#EF4444", 1,
                        ImmutableList<SpaceNode>.Empty,
                        ImmutableList.Create(kongVarsel, kongVarsel2)),
                    new SpaceNode("space-kong-oppl", "Opplæring", "O", "#06B6D4", 1,
                        ImmutableList<SpaceNode>.Empty,
                        ImmutableList.Create(kongOppl, kongRutiner))
                ),
                ImmutableList.Create(kongTann)),

            new SpaceNode("space-eids-dot", "Eidskog <=> DOT", "E", "#3B82F6", 0,
                ImmutableList.Create(
                    new SpaceNode("space-eids-pas", "Pasienter", "P", "#8B5CF6", 1,
                        ImmutableList<SpaceNode>.Empty,
                        ImmutableList.Create(eidsPas1)),
                    new SpaceNode("space-eids-saker", "Saker", "S", "#EF4444", 1,
                        ImmutableList<SpaceNode>.Empty,
                        ImmutableList.Create(eidsHenvisning))
                ),
                ImmutableList<MatrixRoom>.Empty),

            new SpaceNode("space-sfk-barn", "SFK - Barnevern", "S", "#A855F7", 0,
                ImmutableList.Create(
                    new SpaceNode("space-barn-pas", "Pasienter", "P", "#8B5CF6", 1,
                        ImmutableList<SpaceNode>.Empty,
                        ImmutableList.Create(barnPas1)),
                    new SpaceNode("space-barn-saker", "Saker", "S", "#EF4444", 1,
                        ImmutableList.Create(
                            new SpaceNode("space-barn-meldinger", "Meldinger", "M", "#F59E0B", 2,
                                ImmutableList<SpaceNode>.Empty,
                                ImmutableList.Create(barnMelding1))
                        ),
                        ImmutableList.Create(barnSak1))
                ),
                ImmutableList.Create(barnOppl)),

            new SpaceNode("space-sfk-fysio", "SFK - FysioErgo", "S", "#EC4899", 0,
                ImmutableList.Create(
                    new SpaceNode("space-fysio-pas", "Pasienter", "P", "#8B5CF6", 1,
                        ImmutableList<SpaceNode>.Empty,
                        ImmutableList.Create(fysioThor, fysioKari, fysioHans))
                ),
                ImmutableList<MatrixRoom>.Empty),

            new SpaceNode("space-sfk-bolig", "SFK - Boligtjenesten", "S", "#F97316", 0,
                ImmutableList<SpaceNode>.Empty,
                ImmutableList.Create(boligSak1)),

            new SpaceNode("space-robius", "Robius", "R", "#EF4444", 0,
                ImmutableList.Create(
                    new SpaceNode("space-robius-dev", "Development", "D", "#3B82F6", 1,
                        ImmutableList.Create(
                            new SpaceNode("space-robius-front", "Frontend", "F", "#22C55E", 2,
                                ImmutableList<SpaceNode>.Empty,
                                ImmutableList.Create(robiusFront)),
                            new SpaceNode("space-robius-back", "Backend", "B", "#F97316", 2,
                                ImmutableList<SpaceNode>.Empty,
                                ImmutableList.Create(robiusBack))
                        ),
                        ImmutableList.Create(robiusDev))
                ),
                ImmutableList.Create(robiusGen))
        );

        // Index rooms by top-level space (collecting from all descendants)
        _roomsBySpace = new Dictionary<string, IImmutableList<MatrixRoom>>();
        _roomIdsBySpace = new Dictionary<string, IImmutableSet<string>>();
        foreach (var space in _spaces)
        {
            var rooms = new List<MatrixRoom>();
            CollectRooms(space, rooms);
            _roomsBySpace[space.Id] = rooms.ToImmutableList();
            _roomIdsBySpace[space.Id] = rooms.Select(r => r.Id).ToImmutableHashSet();
        }

        // Timeline events for Tannhelse room (Kongsvinger)
        var now = DateTimeOffset.Now;
        var tannEvents = ImmutableList.Create(
            new TimelineEvent("evt-enc", "room-kong-tann", "system", "System", "S", "#64748B",
                now.AddDays(-120), TimelineEventType.EncryptionEnabled,
                "Encryption enabled. Messages in this room are end-to-end encrypted.", null, 0, null, null, null, null),
            new TimelineEvent("evt-create", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-120), TimelineEventType.RoomCreated,
                "You created this room. This is the start of Tannhelse.", null, 0, null, null, null, null),
            new TimelineEvent("evt-topic", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-120), TimelineEventType.TopicChanged,
                "Thor Arne Johansen changed the topic to \"Helse og pleie\".", null, 0, null, null, null, null),
            new TimelineEvent("evt-rename", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-17), TimelineEventType.RoomNameChanged,
                "Thor Arne Johansen changed the room name from Beredskap to Tannhelse.", null, 0, null, null, null, null),
            new TimelineEvent("evt-msg1", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-17), TimelineEventType.Message,
                "Message deleted", null, 0, null, null, null, null),
            new TimelineEvent("evt-file1", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-17), TimelineEventType.FileAttachment,
                "pleieplan-26021...pdf", null, 0, null, "pleieplan-26021...pdf (25 KB)", null, null),
            new TimelineEvent("evt-pin1", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-17), TimelineEventType.PinnedMessage,
                "Thor Arne Johansen pinned a message to this room.", null, 0, null, null, null, null),
            new TimelineEvent("evt-msg2", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-1), TimelineEventType.Message,
                "La oss diskutere endringer i siste pleieplan", null, 1,
                "De viktigste endringene er... Hvordan skal vi sørge ...", null, null, null),
            new TimelineEvent("evt-msg3", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now, TimelineEventType.Message,
                "Hendelse 2602014", null, 2,
                "P. sier selv at det går bra, men hva synes dere andre. Skal vi henvise til tannlege?", null, null, null)
        );

        var pas3Events = ImmutableList.Create(
            new TimelineEvent("evt-p3-enc", "room-kong-pas3", "system", "System", "S", "#64748B",
                now.AddDays(-60), TimelineEventType.EncryptionEnabled,
                "Encryption enabled. Messages in this room are end-to-end encrypted.", null, 0, null, null, null, null),
            new TimelineEvent("evt-p3-create", "room-kong-pas3", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-60), TimelineEventType.RoomCreated,
                "Room created by Thor Arne Johansen.", null, 0, null, null, null, null),
            new TimelineEvent("evt-p3-msg1", "room-kong-pas3", "user-kari", "Kari Nordmann", "K", "#EC4899",
                now.AddDays(-5), TimelineEventType.Message,
                "Hei, har vi fått oppdatert journalen for denne pasienten?", null, 0, null, null, null, null),
            new TimelineEvent("evt-p3-msg2", "room-kong-pas3", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-5), TimelineEventType.Message,
                "Ja, alt er oppdatert. Sjekk vedleggene.", null, 0, null, null, null, null),
            new TimelineEvent("evt-p3-file", "room-kong-pas3", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                now.AddDays(-4), TimelineEventType.FileAttachment,
                "journal-oppdatering.pdf", null, 0, null, "journal-oppdatering.pdf (42 KB)", null, null),
            new TimelineEvent("evt-p3-msg3", "room-kong-pas3", "user-hans", "Hans Hansen", "H", "#F59E0B",
                now.AddDays(-2), TimelineEventType.Message,
                "Takk for oppdateringen. Jeg ser gjennom det i morgen.", null, 0, null, null, null, null)
        );

        _eventsByRoom = new Dictionary<string, IImmutableList<TimelineEvent>>
        {
            ["room-kong-tann"] = tannEvents,
            ["room-kong-pas3"] = pas3Events,
        };

        _threadMessages = new Dictionary<string, IImmutableList<TimelineEvent>>
        {
            ["evt-msg2"] = ImmutableList.Create(
                new TimelineEvent("evt-msg2", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                    now.AddDays(-1), TimelineEventType.Message,
                    "La oss diskutere endringer i siste pleieplan", null, 0, null, null, null, null),
                new TimelineEvent("thr-msg2-1", "room-kong-tann", "user-kari", "Kari Nordmann", "K", "#EC4899",
                    now.AddDays(-1).AddHours(2), TimelineEventType.Message,
                    "De viktigste endringene er at medisineringen er justert. Hvordan skal vi sørge for oppfølging?", null, 0, null, null, null, null)
            ),
            ["evt-msg3"] = ImmutableList.Create(
                new TimelineEvent("evt-msg3", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                    now, TimelineEventType.Message,
                    "Hendelse 2602014", null, 0, null, null, null, null),
                new TimelineEvent("thr-msg3-1", "room-kong-tann", "user-thor", "Thor Arne Johansen", "T", "#0EA5E9",
                    now.AddMinutes(5), TimelineEventType.Message,
                    "Pasienten falt og skadet seg i ansiktet. Se bildet.", null, 0, null, null, null, null),
                new TimelineEvent("thr-msg3-2", "room-kong-tann", "user-kari", "Kari Nordmann", "K", "#EC4899",
                    now.AddMinutes(15), TimelineEventType.Message,
                    "P. sier selv at det går bra, men hva synes dere andre. Skal vi henvise til tannlege?", null, 0, null, null, null, null)
            )
        };
    }

    private static void CollectRooms(SpaceNode node, List<MatrixRoom> rooms)
    {
        rooms.AddRange(node.Rooms);
        foreach (var child in node.Children)
            CollectRooms(child, rooms);
    }

    public ValueTask<IImmutableList<SpaceNode>> GetSpaces(CancellationToken ct)
        => new(_spaces);

    public ValueTask<IImmutableList<MatrixRoom>> GetRoomsForSpace(string spaceId, CancellationToken ct)
        => new(_roomsBySpace.TryGetValue(spaceId, out var rooms) ? rooms : ImmutableList<MatrixRoom>.Empty);

    public IImmutableSet<string> GetRoomIdsForSpace(string spaceId)
        => _roomIdsBySpace.TryGetValue(spaceId, out var ids) ? ids : ImmutableHashSet<string>.Empty;

    public ValueTask<IImmutableList<TimelineEvent>> GetTimelineEvents(string roomId, CancellationToken ct)
        => new(_eventsByRoom.TryGetValue(roomId, out var events) ? events : ImmutableList<TimelineEvent>.Empty);

    public ValueTask<IImmutableList<TimelineEvent>> GetThreadMessages(string threadRootEventId, CancellationToken ct)
        => new(_threadMessages.TryGetValue(threadRootEventId, out var msgs) ? msgs : ImmutableList<TimelineEvent>.Empty);
}
