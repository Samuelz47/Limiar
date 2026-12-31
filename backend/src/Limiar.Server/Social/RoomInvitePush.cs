using Limiar.Persistence;
using Limiar.Server.Push;

namespace Limiar.Server.Social;

/// <summary>
/// A notificação de um convite (03 §3.11.3), fora do caminho do pedido: quem convida nunca espera por ela nem sabe se saiu. Convite,
/// silêncio, <c>showNickname</c> e nick são relidos no banco antes de cada tentativa.
/// </summary>
internal sealed partial class RoomInvitePush(PgRoomStore store, WaitingRooms rooms, IInvitePush push, IHostApplicationLifetime life,
    ILogger<RoomInvitePush> log)
{
    public const string Anonymous = "Um amigo te chamou para jogar";

    // Convites cujo resultado ainda se espera, e quantos leem o banco ao mesmo tempo (SEC-S1-82).
    public const int MaxPending = 500;
    private const int Readers = 4;
    private readonly SemaphoreSlim _readers = new(Readers);
    private int _pending;

    public void Send(DeliveredInvite invite)
    {
        if (!push.Enabled) return;
        if (Interlocked.Increment(ref _pending) > MaxPending)
        {
            Interlocked.Decrement(ref _pending);
            Failed(log, "QueueFull");
            return;
        }
        _ = Task.Run(async () =>
        {
            try { await SendAsync(invite, life.ApplicationStopping); }
            catch (OperationCanceledException) when (life.ApplicationStopping.IsCancellationRequested) { }
            catch (Exception ex) { Failed(log, ex.GetType().Name); }
            finally { Interlocked.Decrement(ref _pending); }
        });
    }

    private async Task<T> ReadAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        await _readers.WaitAsync(ct);
        try { return await read(); }
        finally { _readers.Release(); }
    }

    private async Task SendAsync(DeliveredInvite invite, CancellationToken ct)
    {
        var (open, devices) = await ReadAsync(async () => await rooms.ReadForPushAsync(invite.Guest, invite.Id, ct) is { } i
            ? (i, await store.DevicesAsync(invite.Guest, ct)) : (null, []), ct);
        if (open == null) return;
        await Task.WhenAll(devices.Select(async device =>
        {
            var target = new PushDevice(device.Platform == "ios" ? PushPlatform.Ios : PushPlatform.Android, device.Token,
                device.Environment == "sandbox" ? PushEnvironment.Sandbox : PushEnvironment.Production, device.LastUsedAt);
            var result = await push.EnqueueAsync(target, invite.Id, invite.Group.ToString("N"), open.ExpiresAt, async stop =>
                // O aparelho pode ter trocado de conta entre as tentativas.
                await store.OwnsDeviceAsync(device, stop) && await rooms.ReadForPushAsync(invite.Guest, invite.Id, stop) is { } i
                    ? i is { ShowNickname: true, HostNickname: { } nick } ? nick + " te chamou para jogar" : Anonymous
                    : null);
            if (result == PushResult.InvalidToken) await store.DropDeviceAsync(device, ct);
        }));
    }

    // Só o tipo da falha: a mensagem poderia levar dado do convite.
    [LoggerMessage(EventId = 4751, EventName = "InvitePushFailed", Level = LogLevel.Warning, Message = "Notificação de convite não enviada: {Failure}")]
    private static partial void Failed(ILogger logger, string failure);
}
