using System.Security.Cryptography;
using Limiar.Persistence;
using Limiar.Server.Tables;

namespace Limiar.Server.Social;

public enum RoomStatus
{
    Ok, Unauthorized, Suspended, NotFound, AlreadyInRoom, Seated, NotHost, Full, NicknameRequired, RulesRequired, SameDevice, BlockedPresent,
    RateLimited, NoRoomLeft,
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
/// mesa, só pergunta se a conta está sentada.
/// <para>Travas (SEC-S1-82): cada sala tem a sua, segurada durante o banco, e ninguém segura a de duas salas. <c>_sync</c> guarda os
/// índices e o estado lido de fora da sala; nunca há espera dentro dela. A ordem é sala, banco, <c>_sync</c>, e a espera por linha no
/// banco tem prazo (<see cref="PgRoomStore"/>).</para>
/// </summary>
internal sealed class WaitingRooms(PgRoomStore store, RoomLimits limits, TableRegistry tables, TimeProvider clock)
{
    public const int Capacity = 6;

    // D-317: só Novato, com entrada fixa.
    private const string Tier = "rookie";
    private const int BuyIn = 200;

    private sealed class Member(RoomCaller caller, Guid id, DateTimeOffset seen)
    {
        public Guid User { get; } = caller.User;
        public Guid Id { get; } = id;
        /// <summary>Aparelhos que esta pessoa usou na sala. Os do cadastro e das sessões vivas vêm do banco.</summary>
        public HashSet<string> Devices { get; } = [caller.Device];
        public DateTimeOffset Seen { get; set; } = seen;
    }

    /// <summary>Só quem está com <see cref="Gate"/> muda a sala, e muda dentro de <c>_sync</c>.</summary>
    private sealed class Room(bool fillWithBots)
    {
        public SemaphoreSlim Gate { get; } = new(1);
        public Guid Id { get; } = Guid.NewGuid();
        /// <summary>Agrupa as notificações sem levar o id da sala ao provedor.</summary>
        public Guid PushGroup { get; } = Guid.NewGuid();
        public bool FillWithBots { get; set; } = fillWithBots;
        /// <summary>Por ordem de chegada: o primeiro é o anfitrião.</summary>
        public List<Member> Members { get; } = [];
        public Guid Host => Members[0].User;
        public HashSet<Guid> Kicked { get; } = [];
        /// <summary>Quem volta à sala continua com o mesmo id. Tem teto, e quem saiu ou foi tirado continua contando (SEC-S1-85).</summary>
        public Dictionary<Guid, Guid> MemberIds { get; } = [];
        public string? Code { get; set; }
        public DateTimeOffset CodeExpires { get; set; }
        public int Version { get; set; } = 1;
    }

    private readonly Lock _sync = new();
    private readonly Dictionary<Guid, Room> _rooms = [];
    /// <summary>Uma sala por pessoa. Quem está entrando já conta: a vaga é marcada antes de gravar no banco.</summary>
    private readonly Dictionary<Guid, Room> _byUser = [];
    private readonly Dictionary<string, Room> _byCode = [];

    private DateTimeOffset Now => clock.GetUtcNow();
    private TimeSpan Idle => TimeSpan.FromMinutes(limits.IdleMinutes);

    // ------------------------------------------------------------------ operações

    public Task<(RoomStatus Status, RoomView? Room)> CreateAsync(RoomCaller caller, bool fillWithBots, CancellationToken ct) =>
        WithMineAsync<(RoomStatus, RoomView?)>(caller, async (mine, people) =>
        {
            if (Refusal(caller, people) is { } refused) return (refused, null);
            if (mine != null) return (RoomStatus.AlreadyInRoom, null);
            if (CannotEnter(people[caller.User]) is { } missing) return (missing, null);
            if (!HasSpace()) return (RoomStatus.NoRoomLeft, null);
            if (await UseAsync(caller, 1, 0, ct) is { } over) return (over, null);

            var room = new Room(fillWithBots);
            lock (_sync)
            {
                if (_rooms.Count >= limits.MaxRooms) return (RoomStatus.NoRoomLeft, null);
                if (!_byUser.TryAdd(caller.User, room)) return (RoomStatus.AlreadyInRoom, null);
                _rooms[room.Id] = room;
                Add(room, caller, Guid.NewGuid());
                return (RoomStatus.Ok, View(room, caller.User, people));
            }
        }, ct);

    public Task<(RoomStatus Status, RoomView? Room)> CurrentAsync(RoomCaller caller, CancellationToken ct) =>
        WithMineAsync<(RoomStatus, RoomView?)>(caller, (room, people) => Task.FromResult<(RoomStatus, RoomView?)>(
            Refusal(caller, people) is RoomStatus.Unauthorized ? (RoomStatus.Unauthorized, null)
            : room == null ? (RoomStatus.NotFound, null) : (RoomStatus.Ok, View(room, caller.User, people))), ct);

    public Task<RoomStatus> LeaveAsync(RoomCaller caller, CancellationToken ct) => WithMineAsync(caller, async (room, people) =>
    {
        if (Refusal(caller, people) is RoomStatus.Unauthorized) return RoomStatus.Unauthorized;
        if (room != null) await RemoveAsync(room, Find(room, caller.User)!, ct);
        return RoomStatus.Ok;
    }, ct);

    public Task<(RoomStatus Status, RoomView? Room)> SetOptionsAsync(RoomCaller caller, bool fillWithBots, CancellationToken ct) =>
        AsHostAsync<RoomView>(caller, (room, people) =>
        {
            lock (_sync)
            {
                if (room.FillWithBots != fillWithBots) room.Version++;
                room.FillWithBots = fillWithBots;
            }
            return Task.FromResult<(RoomStatus, RoomView?)>((RoomStatus.Ok, View(room, caller.User, people)));
        }, ct);

    public Task<(RoomStatus Status, RoomLinkView? Link)> CreateLinkAsync(RoomCaller caller, CancellationToken ct) =>
        AsHostAsync<RoomLinkView>(caller, async (room, _) =>
        {
            if (await UseAsync(caller, 0, 1, ct) is { } over) return (over, null);
            lock (_sync) NewLink(room);
            return (RoomStatus.Ok, Link(room));
        }, ct);

    public Task<(RoomStatus Status, object? None)> CancelLinkAsync(RoomCaller caller, CancellationToken ct) =>
        AsHostAsync<object>(caller, (room, _) =>
        {
            lock (_sync)
            {
                if (room.Code != null) room.Version++;
                DropLink(room);
            }
            return Task.FromResult<(RoomStatus, object?)>((RoomStatus.Ok, null));
        }, ct);

    public Task<(RoomStatus Status, object? None)> KickAsync(RoomCaller caller, Guid memberId, CancellationToken ct) =>
        AsHostAsync<object>(caller, async (room, _) =>
        {
            if (room.Members.Find(m => m.Id == memberId) is not { } member || member.User == caller.User) return (RoomStatus.NotFound, null);
            await RemoveAsync(room, member, ct);
            lock (_sync) room.Kicked.Add(member.User);
            return (RoomStatus.Ok, null);
        }, ct);

    public async Task<(RoomStatus Status, RoomPreviewView? Preview)> PreviewAsync(RoomCaller caller, string code, CancellationToken ct)
    {
        var mine = await WithMineAsync(caller, (_, people) => Task.FromResult(people), ct);
        if (Refusal(caller, mine) is { } refused) return (refused, null);
        if (ByCode(code) is not { } room) return (await MissAsync(caller, ct), null);
        return await HoldAsync<(RoomStatus, RoomPreviewView?)>(room, async () =>
        {
            var people = await SweepAsync(room, caller.User, ct);
            // A varredura pode ter trocado o anfitrião, e o link com ele.
            return ByCode(code) != room || Unwelcome(room, caller, people)
                ? (RoomStatus.NotFound, null)
                : (RoomStatus.Ok, new RoomPreviewView(room.FillWithBots, room.Members.Count, room.CodeExpires.ToUnixTimeMilliseconds()));
        }, ct);
    }

    public Task<(RoomStatus Status, RoomView? Room)> JoinAsync(RoomCaller caller, string code, bool confirmBlocked, CancellationToken ct) =>
        EnterAsync(caller, () => Task.FromResult(ByCode(code)), (room, _) => Task.FromResult(ByCode(code) == room), null, confirmBlocked, ct);

    public Task<(RoomStatus Status, RoomView? Room)> AcceptAsync(RoomCaller caller, Guid invite, bool confirmBlocked, CancellationToken ct) =>
        EnterAsync(caller,
            async () =>
            {
                if ((await store.InvitesAsync(caller.User, invite, ct)).SingleOrDefault() is not { } i) return null;
                lock (_sync) return _rooms.GetValueOrDefault(i.RoomId);
            },
            // Só com as contas travadas: bloquear, remover ou suspender ao mesmo tempo ou espera a entrada ou a impede.
            async (room, entry) => entry == null || await entry.InviteAsync(invite, ct) is { } i && i.RoomId == room.Id && i.Host == room.Host,
            invite, confirmBlocked, ct);

    /// <summary>Convida um amigo. Quem convida só sabe que foi "enviado"; o id volta apenas para a notificação.</summary>
    public Task<(RoomStatus Status, DeliveredInvite? Delivered)> InviteAsync(RoomCaller caller, Guid friendId, CancellationToken ct) =>
        AsHostAsync<DeliveredInvite>(caller, async (room, _) =>
        {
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

    public async Task<List<RoomInviteView>?> InvitesAsync(RoomCaller caller, CancellationToken ct)
    {
        var people = await WithMineAsync(caller, (_, people) => Task.FromResult(people), ct);
        if (Refusal(caller, people) is RoomStatus.Unauthorized) return null;
        var list = new List<RoomInviteView>();
        foreach (var i in await store.InvitesAsync(caller.User, null, ct))
            if (StillOpen(i) is { } fillWithBots)
                list.Add(new(i.Id, i.HostNickname, i.AvatarSku, fillWithBots, i.ExpiresAt.ToUnixTimeMilliseconds(), i.Muted));
        return list;
    }

    /// <summary>O convite relido no banco e na sala, logo antes de cada envio; nulo se não vale mais. Não espera sala nenhuma.</summary>
    public async Task<OpenInvite?> ReadForPushAsync(Guid guest, Guid invite, CancellationToken ct) =>
        (await store.InvitesAsync(guest, invite, ct)).SingleOrDefault() is { Muted: false } i && StillOpen(i) != null ? i : null;

    // ------------------------------------------------------------------ regras

    private async Task<(RoomStatus, RoomView?)> EnterAsync(RoomCaller caller, Func<Task<Room?>> find, Func<Room, PgRoomStore.Entry?, Task<bool>> valid,
        Guid? invite, bool confirmBlocked, CancellationToken ct)
    {
        // A sala de quem pede é solta antes de esperar a outra.
        var mine = await WithMineAsync(caller, (_, people) => Task.FromResult(people), ct);
        if (Refusal(caller, mine) is { } refused) return (refused, null);
        if (await find() is not { } room) return (await MissAsync(caller, ct), null);
        return await HoldAsync<(RoomStatus, RoomView?)>(room, async () =>
        {
            var before = await SweepAsync(room, caller.User, ct);
            while (room.Members.Count > 0)
            {
                // Sem transação para quem não vai entrar (SEC-S1-86).
                if (!await valid(room, null) || Unwelcome(room, caller, before)) break;

                await using var entry = await store.BeginEntryAsync(caller.User, room.Members.Select(m => m.User), ct);
                var people = entry.People;
                if (Refusal(caller, people) is { } late) return (late, null);
                // Alguém deixou de valer enquanto as travas eram esperadas: sai agora, com o link se era o anfitrião, e tudo recomeça
                // (SEC-S1-81). Cada volta tira ao menos uma pessoa.
                if (Invalid(room, people) is { Count: > 0 } gone)
                {
                    await entry.DisposeAsync();
                    foreach (var m in gone) await RemoveAsync(room, m, ct);
                    continue;
                }
                // Bloqueado pelo anfitrião ou tirado da sala: o mesmo 404 de link vencido, antes de qualquer outra resposta.
                if (!await valid(room, entry) || Unwelcome(room, caller, people)) break;
                if (RoomOf(caller.User) != null) return (RoomStatus.AlreadyInRoom, null);
                if (CannotEnter(people[caller.User]) is { } missing) return (missing, null);
                var known = room.MemberIds.TryGetValue(caller.User, out var id);
                if (room.Members.Count >= Capacity || !known && room.MemberIds.Count >= limits.PeoplePerRoom) return (RoomStatus.Full, null);
                if (room.Members.Exists(m => SharesDevice(m, caller, people))) return (RoomStatus.SameDevice, null);
                if (await entry.TooManyAsync(ct)) return (RoomStatus.RateLimited, null);
                if (!confirmBlocked && BlockedPresent(room, people) > 0) return (RoomStatus.BlockedPresent, null);

                if (!known) id = Guid.NewGuid();
                lock (_sync)
                    if (!_byUser.TryAdd(caller.User, room)) return (RoomStatus.AlreadyInRoom, null);
                var saved = false;
                try { saved = await entry.CommitAsync(id, [.. room.Members.Select(m => (m.User, m.Id))], invite); }
                finally
                {
                    lock (_sync)
                        if (saved) Add(room, caller, id);
                        else _byUser.Remove(caller.User);
                }
                if (!saved) break;
                return (RoomStatus.Ok, View(room, caller.User, people));
            }
            return (RoomStatus.NotFound, null);
        }, ct);
    }

    /// <summary>Código morto faz a mesma consulta que o de quem foi bloqueado ou tirado, para o tempo não os separar (SEC-S1-86).</summary>
    private async Task<RoomStatus> MissAsync(RoomCaller caller, CancellationToken ct)
    {
        await store.PeopleAsync(caller.User, [], ct);
        return RoomStatus.NotFound;
    }

    private Task<(RoomStatus Status, T? Value)> AsHostAsync<T>(RoomCaller caller,
        Func<Room, Dictionary<Guid, RoomPerson>, Task<(RoomStatus, T?)>> act, CancellationToken ct) where T : class =>
        WithMineAsync<(RoomStatus, T?)>(caller, async (room, people) =>
        {
            if (Refusal(caller, people) is { } refused) return (refused, null);
            return room == null || room.Host != caller.User ? (RoomStatus.NotHost, null) : await act(room, people);
        }, ct);

    private async Task<RoomStatus?> UseAsync(RoomCaller caller, int rooms, int links, CancellationToken ct) =>
        await store.UseQuotaAsync(caller.User, rooms, links, ct) switch
        {
            true => null,
            false => RoomStatus.RateLimited,
            null => RoomStatus.Unauthorized,
        };

    private static RoomStatus? Refusal(RoomCaller caller, Dictionary<Guid, RoomPerson> people) =>
        !people.TryGetValue(caller.User, out var me) || !me.Active ? RoomStatus.Unauthorized : me.Suspended ? RoomStatus.Suspended : null;

    private RoomStatus? CannotEnter(RoomPerson me) =>
        tables.TryGetSeat(me.User.ToString("D"), out _) ? RoomStatus.Seated
        : me.Nickname == null ? RoomStatus.NicknameRequired
        : me.RulesAccepted ? null : RoomStatus.RulesRequired;

    /// <summary>
    /// Tirado, ou bloqueado pelo anfitrião. Também quem divide aparelho com alguém da sala que o bloqueou: <c>SAME_DEVICE</c>, ou um
    /// <c>preview</c> que abre quando a entrada não, diria que essa pessoa está ali (SEC-S1-83).
    /// </summary>
    private static bool Unwelcome(Room room, RoomCaller caller, Dictionary<Guid, RoomPerson> people) =>
        room.Kicked.Contains(caller.User) || room.Members.Exists(m => m.User != caller.User && people.TryGetValue(m.User, out var p) && p.BlocksMe
            && (m.User == room.Host || SharesDevice(m, caller, people)));

    private static bool SharesDevice(Member m, RoomCaller caller, Dictionary<Guid, RoomPerson> people) =>
        DevicesOf(m, people).Overlaps(people[caller.User].Devices.Append(caller.Device));

    /// <summary>Cadastro, sessões vivas e o que a pessoa usou na sala (SEC-S1-80).</summary>
    private static HashSet<string> DevicesOf(Member m, Dictionary<Guid, RoomPerson> people) => [.. people[m.User].Devices, .. m.Devices];

    private static int BlockedPresent(Room room, Dictionary<Guid, RoomPerson> people) =>
        room.Members.Count(m => people.TryGetValue(m.User, out var p) && p.BlockedByMe);

    /// <summary>A sala do convite ainda é do anfitrião que convidou, e ele está ativo? Devolve o <c>fillWithBots</c> dela.</summary>
    private bool? StillOpen(OpenInvite i)
    {
        lock (_sync)
            return _rooms.TryGetValue(i.RoomId, out var room) && room.Host == i.Host && room.Members[0].Seen + Idle > Now && !room.Kicked.Contains(i.Guest)
                ? room.FillWithBots : null;
    }

    // ------------------------------------------------------------------ travas

    private static async Task<T> HoldAsync<T>(Room room, Func<Task<T>> work, CancellationToken ct)
    {
        await room.Gate.WaitAsync(ct);
        try { return await work(); }
        finally { room.Gate.Release(); }
    }

    /// <summary>
    /// Roda com a sala de quem pede segurada, já relida no banco, e a presença dele marcada; nula se ele não está em nenhuma. Não pode
    /// esperar outra sala lá dentro.
    /// </summary>
    private async Task<T> WithMineAsync<T>(RoomCaller caller, Func<Room?, Dictionary<Guid, RoomPerson>, Task<T>> act, CancellationToken ct)
    {
        while (true)
        {
            if (RoomOf(caller.User) is not { } room) return await act(null, await store.PeopleAsync(caller.User, [], ct));
            await room.Gate.WaitAsync(ct);
            try
            {
                if (RoomOf(caller.User) != room) continue; // saiu ou trocou de sala durante a espera
                Find(room, caller.User)!.Devices.Add(caller.Device);
                var people = await SweepAsync(room, caller.User, ct);
                if (Find(room, caller.User) is not { } me) return await act(null, people);
                lock (_sync) me.Seen = Now;
                return await act(room, people);
            }
            finally { room.Gate.Release(); }
        }
    }

    // ------------------------------------------------------------------ estado (com a sala segurada; Add, NewLink e DropLink, em _sync)

    /// <summary>Tira quem parou de pedir e quem, no banco, não pode mais estar na sala (SEC-S1-49).</summary>
    private async Task<Dictionary<Guid, RoomPerson>> SweepAsync(Room room, Guid me, CancellationToken ct)
    {
        lock (_sync)
            if (!Alive(room)) End(room);
        foreach (var gone in room.Members.Where(m => m.Seen + Idle <= Now).ToArray()) await RemoveAsync(room, gone, ct);
        var people = await store.PeopleAsync(me, room.Members.Select(m => m.User), ct);
        foreach (var gone in Invalid(room, people)) await RemoveAsync(room, gone, ct);
        return people;
    }

    /// <summary>Conta que não vale mais e, de duas no mesmo aparelho, a que chegou depois.</summary>
    private static List<Member> Invalid(Room room, Dictionary<Guid, RoomPerson> people)
    {
        var gone = new List<Member>();
        var devices = new HashSet<string>();
        foreach (var m in room.Members)
        {
            if (!people.TryGetValue(m.User, out var p) || !p.Ok || devices.Overlaps(DevicesOf(m, people))) gone.Add(m);
            else devices.UnionWith(DevicesOf(m, people));
        }
        return gone;
    }

    private Room? RoomOf(Guid user)
    {
        lock (_sync) return _byUser.GetValueOrDefault(user);
    }

    private bool HasSpace()
    {
        lock (_sync)
        {
            // Sala parada que ninguém mais lê. A que está em uso agora fica para a próxima vez.
            foreach (var old in _rooms.Values.Where(r => !Alive(r)).ToArray())
            {
                if (!old.Gate.Wait(0)) continue;
                End(old);
                old.Gate.Release();
            }
            return _rooms.Count < limits.MaxRooms;
        }
    }

    private bool Alive(Room room) => room.Members.Exists(m => m.Seen + Idle > Now);

    private void Add(Room room, RoomCaller caller, Guid id)
    {
        room.Members.Add(new Member(caller, id, Now));
        room.MemberIds[caller.User] = id;
        room.Version++;
    }

    /// <summary>O banco antes da memória: se ele falhar, a pessoa continua na sala e a próxima operação repete.</summary>
    private async Task RemoveAsync(Room room, Member member, CancellationToken ct)
    {
        var host = room.Host == member.User;
        if (host) await store.CancelInvitesAsync(member.User, ct);
        lock (_sync)
        {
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
    }

    private void End(Room room)
    {
        DropLink(room);
        foreach (var m in room.Members) _byUser.Remove(m.User);
        room.Members.Clear();
        _rooms.Remove(room.Id);
    }

    private static Member? Find(Room room, Guid user) => room.Members.Find(m => m.User == user);

    private Room? ByCode(string code)
    {
        lock (_sync) return _byCode.TryGetValue(code, out var room) && room.CodeExpires > Now && Alive(room) ? room : null;
    }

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
}
