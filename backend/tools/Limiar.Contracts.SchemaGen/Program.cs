using Limiar.Contracts;

if (args.Length != 1)
{
    Console.Error.WriteLine("uso: Limiar.Contracts.SchemaGen <diretório de saída>");
    return 2;
}

ContractSchemas.WriteTo(Path.GetFullPath(args[0]));
Console.WriteLine($"Schemas gerados em {Path.GetFullPath(args[0])}");
return 0;
