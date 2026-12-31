using System.Threading.Channels;

namespace Limiar.Server.Push;

public enum PushPlatform { Ios, Android }
public enum PushEnvironment { Sandbox, Production }
public enum PushResult { Disabled, Accepted, InvalidToken, TemporaryFailure }

public sealed record PushDevice(PushPlatform Platform, string Token, PushEnvironment Environment)
{
    public override string ToString() => Platform.ToString();
}

public interface IInvitePush
{
    /// <summary>Enfileira sem esperar. Observe o resultado fora da rota e remova apenas o vínculo
    /// original se voltar InvalidToken. Accepted indica aceite pelo provedor.</summary>
    Task<PushResult> EnqueueAsync(PushDevice device, Guid inviteId, string collapseKey, DateTimeOffset expiresAt);
    long Dropped { get; }
}

internal sealed record Invite(PushDevice Device, Guid Id, string Group, DateTimeOffset Expires)
{
    internal TaskCompletionSource<PushResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override string ToString() => "Convite";
}

internal sealed class InviteQueue(PushTransport transport, TimeProvider time) : BackgroundService, IInvitePush
{
    internal const int Capacity = 256;
    private readonly Channel<Invite> _queue = Channel.CreateBounded<Invite>(Capacity);
    private long _dropped;
    public long Dropped => Interlocked.Read(ref _dropped);

    public Task<PushResult> EnqueueAsync(PushDevice device, Guid inviteId, string collapseKey, DateTimeOffset expiresAt)
    {
        if (!transport.Enabled(device)) return Task.FromResult(PushResult.Disabled);
        if (expiresAt <= time.GetUtcNow() || inviteId == Guid.Empty ||
            collapseKey is not { Length: > 0 and <= 64 } || collapseKey.Any(c => c is < '!' or > '~') ||
            device.Token is not { Length: > 0 and <= 4096 } ||
            (device.Platform == PushPlatform.Ios && !device.Token.All(char.IsAsciiHexDigit)))
            return Task.FromResult(PushResult.TemporaryFailure);

        var invite = new Invite(device, inviteId, collapseKey, expiresAt);
        if (_queue.Writer.TryWrite(invite)) return invite.Completion.Task;
        Interlocked.Increment(ref _dropped);
        return Task.FromResult(PushResult.TemporaryFailure);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Parallel.ForEachAsync(_queue.Reader.ReadAllAsync(stoppingToken),
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = stoppingToken },
                async (invite, ct) =>
                {
                    var result = PushResult.TemporaryFailure;
                    try { result = await transport.SendAsync(invite, ct); }
                    catch (Exception) { /* O transporte pode incluir a URL com o token na exceção. */ }
                    finally { invite.Completion.TrySetResult(result); }
                });
        }
        finally
        {
            Close();
        }
    }

    private void Close()
    {
        _queue.Writer.TryComplete();
        while (_queue.Reader.TryRead(out var item)) item.Completion.TrySetResult(PushResult.TemporaryFailure);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        Close();
        return base.StopAsync(cancellationToken);
    }
}
