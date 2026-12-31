using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Limiar.Server.Purchases;

namespace Limiar.Server.Push;

internal static class PushRegistration
{
    public static void AddInvitePush(WebApplicationBuilder builder)
    {
        var env = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        foreach (var name in new[] { "Push:Apple:PrivateKey", "Push:Fcm:ServiceAccountJson" })
            if (!string.IsNullOrEmpty(builder.Configuration[name]) && builder.Configuration[name] != env[name])
                throw new InvalidOperationException("Push: forneça as chaves somente pelo ambiente.");
        var settings = PushSettings.Read(builder.Configuration, builder.Environment.IsProduction());
        builder.Services.AddSingleton(sp => new PushTransport(settings, sp.GetRequiredService<TimeProvider>(),
            log: sp.GetRequiredService<ILogger<PushTransport>>()));
        builder.Services.AddSingleton<InviteQueue>();
        builder.Services.AddSingleton<IInvitePush>(sp => sp.GetRequiredService<InviteQueue>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<InviteQueue>());
    }
}

internal sealed class PushSettings
{
    internal bool Enabled { get; init; }
    internal ApplePurchaseOptions? Apple { get; init; } // IssuerId guarda o Team ID da APNs
    internal GooglePurchaseOptions? Google { get; init; }
    internal string? ProjectId { get; init; }

    internal static PushSettings Read(IConfiguration config, bool production)
    {
        var push = config.GetSection("Push");
        bool Flag(string name) => string.IsNullOrEmpty(push[name]) ? false : bool.Parse(push[name]!);
        try
        {
            bool dry = Flag("DryRun");
            if (dry && production) throw new InvalidOperationException();
            var apple = push.GetSection("Apple");
            var fcm = push.GetSection("Fcm");
            ApplePurchaseOptions? apns = null;
            GooglePurchaseOptions? google = null;
            string? project = null;
            if (apple.AsEnumerable().Any(p => !string.IsNullOrEmpty(p.Value)))
            {
                apns = new()
                {
                    BundleId = apple["BundleId"]!,
                    IssuerId = apple["TeamId"]!,
                    KeyId = apple["KeyId"]!,
                    PrivateKey = apple["PrivateKey"]!,
                };
                if (!Regex.IsMatch(apns.BundleId, @"\A[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\z") ||
                    !Regex.IsMatch(apns.IssuerId, @"\A[A-Z0-9]{10}\z") ||
                    !Regex.IsMatch(apns.KeyId, @"\A[A-Z0-9]{10}\z")) throw new InvalidOperationException();
                using var key = apns.ReadKey();
                if (key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
                    throw new InvalidOperationException();
                key.SignData(Array.Empty<byte>(), HashAlgorithmName.SHA256);
            }
            if (fcm.AsEnumerable().Any(p => !string.IsNullOrEmpty(p.Value)))
            {
                google = new() { ServiceAccountJson = fcm["ServiceAccountJson"]! };
                project = fcm["ProjectId"];
                var (email, rsa) = google.ReadServiceAccount();
                using (rsa)
                {
                    if (!Regex.IsMatch(project!, @"\A[a-z][a-z0-9-]{4,28}[a-z0-9]\z") ||
                        string.IsNullOrWhiteSpace(email) || !email.Contains('@') || rsa.KeySize < 2048)
                        throw new InvalidOperationException();
                    rsa.SignData(Array.Empty<byte>(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            return new() { Enabled = Flag("Enabled") && !dry, Apple = apns, Google = google, ProjectId = project };
        }
        catch (Exception)
        {
            throw new InvalidOperationException("Push: confira Enabled, DryRun (só fora de produção), Apple (BundleId, TeamId, KeyId, PrivateKey) e Fcm (ProjectId, ServiceAccountJson). Preencha cada canal por inteiro ou deixe vazio.");
        }
    }
}
