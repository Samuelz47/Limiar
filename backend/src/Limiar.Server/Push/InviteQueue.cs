using System.Threading.Channels;

namespace Limiar.Server.Push;

public enum PushPlatform { Ios, Android }
public enum PushEnvironment { Sandbox, Production }
public enum PushResult { Disabled, Accepted, InvalidToken, TemporaryFailure, Canceled }

/// <param name="UsedAt">Último registro do token. No <c>410</c> da Apple, o aviso só vale para registro anterior ao horário dela.</param>
public sealed record PushDevice(PushPlatform Platform, string Token, PushEnvironment Environment, DateTimeOffset? UsedAt = null)
{
    public override string ToString() => Platform.ToString();
}

public interface IInvitePush
{
    /// <summary>Enfileira sem esperar. Observe o resultado fora da rota e remova apenas o vínculo
    /// original se voltar InvalidToken. Accepted indica aceite pelo provedor. <paramref name="text"/> é lido antes de cada
    /// tentativa e nunca vai para log; nulo = o convite não vale mais, e nada sai (Canceled).</summary>
    Task<PushResult> EnqueueAsync(PushDevice device, Guid inviteId, string collapseKey, DateTimeOffset expiresAt,
        Func<CancellationToken, Task<string?>> text);
    /// <summary>Descartes por fila cheia, nos dois provedores.</summary>
    long Dropped { get; }
    /// <summary><c>false</c>: nenhum canal ligado, e nem vale ler o convite no banco.</summary>
    bool Enabled => true;
    long Failures(PushPlatform platform, PushFailure code);
}

internal sealed record Invite(PushDevice Device, Guid Id, string Group, DateTimeOffset Expires, Func<CancellationToken, Task<string?>> Text)
{
    internal TaskCompletionSource<PushResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override string ToString() => "Convite";
}

internal sealed class InviteQueue(PushTransport transport, TimeProvider time) : BackgroundService, IInvitePush
{
    internal const int Capacity = 256;
    internal const int Slots = 8;
    // Fila e vagas por provedor: a espera de um não ocupa o lugar do outro. Índice: PushPlatform.
    private readonly Channel<Invite>[] _queues = [Channel.CreateBounded<Invite>(Capacity), Channel.CreateBounded<Invite>(Capacity)];
    public bool Enabled => transport.AnyEnabled;
    public long Dropped => Failures(PushPlatform.Ios, PushFailure.QueueFull) + Failures(PushPlatform.Android, PushFailure.QueueFull);
    public long Failures(PushPlatform platform, PushFailure code) => transport.Failures.Count(platform, code);

    public Task<PushResult> EnqueueAsync(PushDevice device, Guid inviteId, string collapseKey, DateTimeOffset expiresAt,
        Func<CancellationToken, Task<string?>> text)
    {
        if (!transport.Enabled(device)) return Task.FromResult(PushResult.Disabled);
        if (expiresAt <= time.GetUtcNow()) return Refuse(PushFailure.Expired);
        if (inviteId == Guid.Empty ||
            collapseKey is not { Length: > 0 and <= 64 } || collapseKey.Any(c => c is < '!' or > '~') ||
            device.Token is not { Length: > 0 and <= 4096 } ||
            (device.Platform == PushPlatform.Ios && !device.Token.All(char.IsAsciiHexDigit)))
            return Refuse(PushFailure.Malformed);

        var invite = new Invite(device, inviteId, collapseKey, expiresAt, text);
        return _queues[(int)device.Platform].Writer.TryWrite(invite) ? invite.Completion.Task : Refuse(PushFailure.QueueFull);

        Task<PushResult> Refuse(PushFailure code)
        {
            transport.Failures.Add(device.Platform, code);
            return Task.FromResult(PushResult.TemporaryFailure);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.WhenAll(_queues.Select(queue => Parallel.ForEachAsync(queue.Reader.ReadAllAsync(stoppingToken),
                new ParallelOptions { MaxDegreeOfParallelism = Slots, CancellationToken = stoppingToken },
                async (invite, ct) =>
                {
                    var result = PushResult.TemporaryFailure;
                    try { result = await transport.SendAsync(invite, ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* desligamento */ }
                    catch (Exception)
                    {
                        // Só o código: o transporte pode incluir a URL com o token na exceção.
                        transport.Failures.Add(invite.Device.Platform, PushFailure.Unexpected);
                    }
                    finally { invite.Completion.TrySetResult(result); }
                })));
        }
        finally
        {
            Close();
        }
    }

    private void Close()
    {
        foreach (var queue in _queues)
        {
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var item)) item.Completion.TrySetResult(PushResult.TemporaryFailure);
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        Close();
        return base.StopAsync(cancellationToken);
    }
}
