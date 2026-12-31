using System.Security.Cryptography;
using Limiar.Persistence;
using Limiar.Server.Tables;

namespace Limiar.Server.Social;

public enum RoomStatus
{
    Ok, Unauthorized, Suspended, NotFound, AlreadyInRoom, Seated, NotHost, Full, NicknameRequired, RulesRequired, SameDevice, BlockedPresent,
    RateLimited,
}

/// <summary>Quem pede: a conta e o aparelho da sessão, os dois do JWT.</summary>
internal readonly record struct RoomCaller(Guid User, string Device);

internal sealed record RoomMemberView(Guid MemberId, string? Nickname, string AvatarSku, bool IsHost);
internal sealed record RoomLinkView(string Code, long ExpiresAt);
internal sealed record RoomPreviewView(bool FillWithBots, int Members, long ExpiresAt);
internal sealed record RoomInviteView(Guid InviteId, string? HostNickname, string AvatarSku, bool FillWithBots, long ExpiresAt, bool Muted);

/// <summary>Convite que chegou, para a notificação. Não vai na resposta.</summary>
internal sealed record DeliveredInvite(Guid Id, Guid Guest, Guid Group);

/// <summary>A sala vista por uma pessoa dela (03 §3.11.2). Link e bloqueios são só de quem lê.</summary>
internal sealed record RoomView(Guid RoomId, bool YouAreHost, bool FillWithBots, int MinHumans, bool CanStart, string? StartBlockedReason,
    List<RoomMemberView> Members, long ExpiresAt, Guid YourMemberId, int Version, int RefreshAfterMs, int BlockedPresent, RoomLinkView? Link,
    string Tier, int BuyIn);

/// <summary>
/// Salas de espera (03 §3.11.1), só na memória: reiniciar encerra todas. Não senta ninguém e não conhece carteira, escrow nem fila; de
/// mesa, só pergunta se a conta está sentada. Uma operação por vez, com o banco relido dentro dela: a ordem é sempre esta trava e
/// depois as do banco, e nada no banco espera por ela.
/// </summary>
internal sealed class WaitingRooms(PgRoomStore store, RoomLimits limits, TableRegistry tables, TimeProvider clock) : IDisposable
{
    public const int Capacity = 6;

    // D-317: só Novato, com entrada fixa.
    private const string Tier = "rookie";
    private const int BuyIn = 200;

    private sealed class Member(RoomCaller caller, Guid id, DateTimeOffset seen)
    {
        public Guid User { get; } = caller.User;
        public Guid Id { get; } = id;
        public HashSet<string> Devices { get; } = [caller.Device];
        public DateTimeOffset Seen { get; set; } = seen;
    }

    private sealed class Room(bool fillWithBots)
    {
        public Guid Id { get; } = Guid.NewGuid();
        /// <summary>Agrupa as notificações sem levar o id da sala ao provedor.</summary>
        public Guid PushGroup { get; } = Guid.NewGuid();
        public bool FillWithBots { get; set; } = fillWithBots;
        /// <summary>Por ordem de chegada: o primeiro é o anfitrião.</summary>
        public List<Member> Members { get; } = [];
        public Guid Host => Members[0].User;
        public HashSet<Guid> Kicked { get; } = [];
        /// <summary>Quem volta à sala continua com o mesmo id.</summary>
        public Dictionary<Guid, Guid> MemberIds { get; } = [];
        public string? Code { get; set; }
        public DateTimeOffset CodeExpires { get; set; }
        public int Version { get; set; } = 1;
    }

    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<Guid, Room> _rooms = [];
    private readonly Dictionary<Guid, Room> _byUser = [];
    private readonly Dictionary<string, Room> _byCode = [];

    private DateTimeOffset Now => clock.GetUtcNow();
    private TimeSpan Idle => TimeSpan.FromMinutes(limits.IdleMinutes);

    public void Dispose() => _gate.Dispose();

    // ------------------------------------------------------------------ operações

    public Task<(RoomStatus Status, RoomView? Room)> CreateAsync(RoomCaller caller, bool fillWithBots, CancellationToken ct) =>
        RunAsync<(RoomStatus, RoomView?)>(async () =>
        {
            foreach (var old in _rooms.Values.Where(r => !Alive(r)).ToArray()) End(old);
            var (room, people) = await LoadAsync(caller, ct);
            if (Refusal(caller, people) is { } refused) return (refused, null);
            if (room != null) return (RoomStatus.AlreadyInRoom, null);
            if (CannotEnter(people[caller.User]) is { } missing) return (missing, null);

            room = new Room(fillWithBots);
            _rooms[room.Id] = room;
            Add(room, caller, Guid.NewGuid());
            return (RoomStatus.Ok, View(room, caller.User, people));
        }, ct);

    public Task<(RoomStatus Status, RoomView? Room)> CurrentAsync(RoomCaller caller, CancellationToken ct) =>
        RunAsync<(RoomStatus, RoomView?)>(async () =>
        {
            var (room, people) = await LoadAsync(caller, ct);
            if (Refusal(caller, people) is RoomStatus.Unauthorized) return (RoomStatus.Unauthorized, null);
            return room == null ? (RoomStatus.NotFound, null) : (RoomStatus.Ok, View(room, caller.User, people));
        }, ct);

    public Task<RoomStatus> LeaveAsync(RoomCaller caller, CancellationToken ct) => RunAsync(async () =>
    {
        var (room, people) = await LoadAsync(caller, ct);
        if (Refusal(caller, people) is RoomStatus.Unauthorized) return RoomStatus.Unauthorized;
        if (room != null) await RemoveAsync(room, Find(room, caller.User)!, ct);
        return RoomStatus.Ok;
    }, ct);

    public Task<(RoomStatus Status, RoomView? Room)> SetOptionsAsync(RoomCaller caller, bool fillWithBots, CancellationToken ct) =>
        AsHostAsync<RoomView>(caller, (room, people) =>
        {
            if (room.FillWithBots != fillWithBots) room.Version++;
            room.FillWithBots = fillWithBots;
            return Task.FromResult<(RoomStatus, RoomView?)>((RoomStatus.Ok, View(room, caller.User, people)));
        }, ct);

    public Task<(RoomStatus Status, RoomLinkView? Link)> CreateLinkAsync(RoomCaller caller, CancellationToken ct) =>
        AsHostAsync<RoomLinkView>(caller, (room, _) =>
        {
            NewLink(room);
            return Task.FromResult<(RoomStatus, RoomLinkView?)>((RoomStatus.Ok, Link(room)));
        }, ct);

    public Task<(RoomStatus Status, object? None)> CancelLinkAsync(RoomCaller caller, CancellationToken ct) =>
        AsHostAsync<object>(caller, (room, _) =>
        {
            if (room.Code != null) room.Version++;
            DropLink(room);
            return Task.FromResult<(RoomStatus, object?)>((RoomStatus.Ok, null));
        }, ct);

    public Task<(RoomStatus Status, object? None)> KickAsync(RoomCaller caller, Guid memberId, CancellationToken ct) =>
        AsHostAsync<object>(caller, async (room, _) =>
        {
            if (room.Members.Find(m => m.Id == memberId) is not { } member || member.User == caller.User) return (RoomStatus.NotFound, null);
            await RemoveAsync(room, member, ct);
            room.Kicked.Add(member.User);
            return (RoomStatus.Ok, null);
        }, ct);

    public Task<(RoomStatus Status, RoomPreviewView? Preview)> PreviewAsync(RoomCaller caller, string code, CancellationToken ct) =>
        RunAsync<(RoomStatus, RoomPreviewView?)>(async () =>
        {
            var (_, mine) = await LoadAsync(caller, ct);
            if (Refusal(caller, mine) is { } refused) return (refused, null);
            if (ByCode(code) is not { } room) return (RoomStatus.NotFound, null);
            var people = await SweepAsync(room, caller.User, ct);
            // A varredura pode ter trocado o anfitrião, e o link com ele.
            return ByCode(code) != room || Unwelcome(room, caller.User, people)
                ? (RoomStatus.NotFound, null)
                : (RoomStatus.Ok, new RoomPreviewView(room.FillWithBots, room.Members.Count, room.CodeExpires.ToUnixTimeMilliseconds()));
        }, ct);

    public Task<(RoomStatus Status, RoomView? Room)> JoinAsync(RoomCaller caller, string code, bool confirmBlocked, CancellationToken ct) =>
        EnterAsync(caller, () => Task.FromResult(ByCode(code)), (room, _) => Task.FromResult(ByCode(code) == room), null, confirmBlocked, ct);

    public Task<(RoomStatus Status, RoomView? Room)> AcceptAsync(RoomCaller caller, Guid invite, bool confirmBlocked, CancellationToken ct) =>
        EnterAsync(caller,
            async () => (await store.InvitesAsync(caller.User, invite, ct)).SingleOrDefault() is { } i ? _rooms.GetValueOrDefault(i.RoomId) : null,
            // De novo com as contas travadas: bloquear, remover ou suspender ao mesmo tempo ou espera a entrada ou a impede.
            async (room, entry) => await entry.InviteAsync(invite, ct) is { } i && i.RoomId == room.Id && i.Host == room.Host,
            invite, confirmBlocked, ct);

    /// <summary>Convida um amigo. Quem convida só sabe que foi "enviado"; o id volta apenas para a notificação.</summary>
    public Task<(RoomStatus Status, DeliveredInvite? Delivered)> InviteAsync(RoomCaller caller, Guid friendId, CancellationToken ct) =>
        RunAsync<(RoomStatus, DeliveredInvite?)>(async () =>
        {
            var (room, people) = await LoadAsync(caller, ct);
            if (Refusal(caller, people) is { } refused) return (refused, null);
            if (room == null || room.Host != caller.User) return (RoomStatus.NotHost, null);
            if (room.Members.Count >= Capacity) return (RoomStatus.Full, null);
            var (status, id) = await store.InviteAsync(caller.User, friendId, room.Id, [.. room.Kicked, .. room.Members.Select(m => m.User)], ct);
            return (status switch
            {
                InviteStatus.Sent => RoomStatus.Ok,
                InviteStatus.NotFound => RoomStatus.NotFound,
                InviteStatus.RateLimited => RoomStatus.RateLimited,
                InviteStatus.Suspended => RoomStatus.Suspended,
                _ => RoomStatus.Unauthorized,
            }, id is { } sent ? new DeliveredInvite(sent.Id, sent.Guest, room.PushGroup) : null);
        }, ct);

    public Task<List<RoomInviteView>?> InvitesAsync(RoomCaller caller, CancellationToken ct) => RunAsync<List<RoomInviteView>?>(async () =>
    {
        var (_, people) = await LoadAsync(caller, ct);
        if (Refusal(caller, people) is RoomStatus.Unauthorized) return null;
        return [.. (await store.InvitesAsync(caller.User, null, ct)).Where(StillOpen).Select(i => new RoomInviteView(i.Id, i.HostNickname,
            i.AvatarSku, _rooms[i.RoomId].FillWithBots, i.ExpiresAt.ToUnixTimeMilliseconds(), i.Muted))];
    }, ct);

    /// <summary>O convite relido no banco e na sala, logo antes de cada envio; nulo se não vale mais.</summary>
    public Task<OpenInvite?> ReadForPushAsync(Guid guest, Guid invite, CancellationToken ct) => RunAsync(async () =>
        (await store.InvitesAsync(guest, invite, ct)).SingleOrDefault() is { Muted: false } i && StillOpen(i) ? i : null, ct);

    // ------------------------------------------------------------------ regras

    private async Task<(RoomStatus, RoomView?)> EnterAsync(RoomCaller caller, Func<Task<Room?>> find, Func<Room, PgRoomStore.Entry, Task<bool>> valid,
        Guid? invite, bool confirmBlocked, CancellationToken ct) => await RunAsync<(RoomStatus, RoomView?)>(async () =>
        {
            var (mine, me) = await LoadAsync(caller, ct);
            if (Refusal(caller, me) is { } refused) return (refused, null);
            if (await find() is not { } room) return (RoomStatus.NotFound, null);
            await SweepAsync(room, caller.User, ct);
            if (room.Members.Count == 0) return (RoomStatus.NotFound, null);

            await using var entry = await store.BeginEntryAsync(caller.User, room.Members.Select(m => m.User), ct);
            var people = entry.People;
            if (Refusal(caller, people) is { } late) return (late, null);
            // Bloqueado pelo anfitrião ou tirado da sala: o mesmo 404 de link vencido, antes de qualquer outra resposta.
            if (!await valid(room, entry) || Unwelcome(room, caller.User, people)) return (RoomStatus.NotFound, null);
            if (mine != null) return (RoomStatus.AlreadyInRoom, null);
            if (CannotEnter(people[caller.User]) is { } missing) return (missing, null);
            if (room.Members.Count >= Capacity) return (RoomStatus.Full, null);
            if (room.Members.Exists(m => m.Devices.Contains(caller.Device))) return (RoomStatus.SameDevice, null);
            if (await entry.TooManyAsync(ct)) return (RoomStatus.RateLimited, null);
            if (!confirmBlocked && BlockedPresent(room, people) > 0) return (RoomStatus.BlockedPresent, null);

            var id = room.MemberIds.GetValueOrDefault(caller.User, Guid.NewGuid());
            // Conta que deixou de valer nesta janela sai na próxima leitura; nada novo é gravado sobre ela.
            await entry.CommitAsync(id, [.. room.Members.Where(m => people[m.User].Active).Select(m => (m.User, m.Id))], invite);
            Add(room, caller, id);
            return (RoomStatus.Ok, View(room, caller.User, people));
        }, ct);

    private Task<(RoomStatus Status, T? Value)> AsHostAsync<T>(RoomCaller caller,
        Func<Room, Dictionary<Guid, RoomPerson>, Task<(RoomStatus, T?)>> act, CancellationToken ct) where T : class =>
        RunAsync<(RoomStatus, T?)>(async () =>
        {
            var (room, people) = await LoadAsync(caller, ct);
            if (Refusal(caller, people) is { } refused) return (refused, null);
            return room == null || room.Host != caller.User ? (RoomStatus.NotHost, null) : await act(room, people);
        }, ct);

    private static RoomStatus? Refusal(RoomCaller caller, Dictionary<Guid, RoomPerson> people) =>
        !people.TryGetValue(caller.User, out var me) || !me.Active ? RoomStatus.Unauthorized : me.Suspended ? RoomStatus.Suspended : null;

    private RoomStatus? CannotEnter(RoomPerson me) =>
        tables.TryGetSeat(me.User.ToString("D"), out _) ? RoomStatus.Seated
        : me.Nickname == null ? RoomStatus.NicknameRequired
        : me.RulesAccepted ? null : RoomStatus.RulesRequired;

    private static bool Unwelcome(Room room, Guid user, Dictionary<Guid, RoomPerson> people) =>
        room.Kicked.Contains(user) || people.TryGetValue(room.Host, out var host) && host.BlocksMe;

    private static int BlockedPresent(Room room, Dictionary<Guid, RoomPerson> people) =>
        room.Members.Count(m => people.TryGetValue(m.User, out var p) && p.BlockedByMe);

    private bool StillOpen(OpenInvite i) =>
        _rooms.TryGetValue(i.RoomId, out var room) && Alive(room) && room.Host == i.Host && !room.Kicked.Contains(i.Guest);

    // ------------------------------------------------------------------ estado

    /// <summary>A sala de quem pede, já relida no banco, e a presença dele marcada.</summary>
    private async Task<(Room? Room, Dictionary<Guid, RoomPerson> People)> LoadAsync(RoomCaller caller, CancellationToken ct)
    {
        var room = _byUser.GetValueOrDefault(caller.User);
        var people = await SweepAsync(room, caller.User, ct);
        if (room == null || Find(room, caller.User) is not { } me) return (null, people);
        // Voltou por um aparelho em que outra pessoa da sala também entrou: duas contas no mesmo aparelho não ficam juntas.
        if (room.Members.Exists(m => m != me && m.Devices.Contains(caller.Device)))
        {
            await RemoveAsync(room, me, ct);
            return (null, people);
        }
        me.Devices.Add(caller.Device);
        me.Seen = Now;
        return (room, people);
    }

    /// <summary>Tira quem parou de pedir e quem, no banco, não pode mais estar na sala (SEC-S1-49).</summary>
    private async Task<Dictionary<Guid, RoomPerson>> SweepAsync(Room? room, Guid me, CancellationToken ct)
    {
        if (room != null && !Alive(room)) End(room);
        if (room is not { Members.Count: > 0 }) return await store.PeopleAsync(me, [], ct);
        foreach (var gone in room.Members.Where(m => m.Seen + Idle <= Now).ToArray()) await RemoveAsync(room, gone, ct);
        var people = await store.PeopleAsync(me, room.Members.Select(m => m.User), ct);
        foreach (var gone in room.Members.Where(m => !people.TryGetValue(m.User, out var p) || !p.Ok).ToArray()) await RemoveAsync(room, gone, ct);
        return people;
    }

    private bool Alive(Room room) => room.Members.Exists(m => m.Seen + Idle > Now);

    private void Add(Room room, RoomCaller caller, Guid id)
    {
        room.Members.Add(new Member(caller, id, Now));
        room.MemberIds[caller.User] = id;
        _byUser[caller.User] = room;
        room.Version++;
    }

    /// <summary>O banco antes da memória: se ele falhar, a pessoa continua na sala e a próxima operação repete.</summary>
    private async Task RemoveAsync(Room room, Member member, CancellationToken ct)
    {
        var host = room.Host == member.User;
        if (host) await store.CancelInvitesAsync(member.User, ct);
        room.Members.Remove(member);
        _byUser.Remove(member.User);
        room.Version++;
        if (room.Members.Count == 0) End(room);
        else if (host && room.Code != null)
        {
            if (room.CodeExpires > Now) NewLink(room);
            else DropLink(room);
        }
    }

    private void End(Room room)
    {
        DropLink(room);
        foreach (var m in room.Members) _byUser.Remove(m.User);
        room.Members.Clear();
        _rooms.Remove(room.Id);
    }

    private static Member? Find(Room room, Guid user) => room.Members.Find(m => m.User == user);

    private Room? ByCode(string code) => _byCode.TryGetValue(code, out var room) && room.CodeExpires > Now && Alive(room) ? room : null;

    private void NewLink(Room room)
    {
        DropLink(room);
        string code;
        do code = RandomNumberGenerator.GetString(PgSocialStore.Alphabet, 10); while (!_byCode.TryAdd(code, room));
        (room.Code, room.CodeExpires) = (code, Now.AddMinutes(limits.LinkMinutes));
        room.Version++;
    }

    private void DropLink(Room room)
    {
        if (room.Code != null) _byCode.Remove(room.Code);
        room.Code = null;
    }

    private RoomLinkView? Link(Room room) =>
        room.Code != null && room.CodeExpires > Now ? new(room.Code, room.CodeExpires.ToUnixTimeMilliseconds()) : null;

    private RoomView View(Room room, Guid reader, Dictionary<Guid, RoomPerson> people)
    {
        var host = room.Host == reader;
        return new(room.Id, host, room.FillWithBots, MinHumans: room.FillWithBots ? 2 : 4,
            // O veto a fichas na sala continua (03 §3.10.8): nada aqui começa um jogo.
            CanStart: false, StartBlockedReason: "NOT_AVAILABLE",
            [.. room.Members.Select(m => new RoomMemberView(m.Id, people[m.User].Nickname, people[m.User].AvatarSku, m.User == room.Host))],
            (room.Members.Max(m => m.Seen) + Idle).ToUnixTimeMilliseconds(), Find(room, reader)!.Id, room.Version, limits.RefreshSeconds * 1000,
            BlockedPresent(room, people), host ? Link(room) : null, Tier, BuyIn);
    }

    private async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await work(); }
        finally { _gate.Release(); }
    }
}
