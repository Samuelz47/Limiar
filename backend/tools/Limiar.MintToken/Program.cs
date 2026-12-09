namespace Limiar.MintToken;

internal static class EntryPoint
{
    private static int Main(string[] args) =>
        MintTokenCli.Run(args, new MintTokenIo(
            Environment.GetEnvironmentVariable,
            Console.In,
            Console.IsInputRedirected,
            Console.Out,
            Console.Error,
            TimeProvider.System));
}
