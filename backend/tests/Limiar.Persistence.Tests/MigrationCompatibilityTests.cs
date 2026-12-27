using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Limiar.Persistence.Tests;

/// <summary>
/// P-756 (SEC-R282-09): quando o deploy falha, a VPS volta à api anterior SEM desfazer a migração (infra/deploy.sh). Migração
/// que apaga, renomeia ou aperta algo que a versão anterior usa quebra essa volta. Aqui o <c>Up</c> de cada migração é lido
/// pelas operações do EF e pelo texto do <c>migrationBuilder.Sql</c>. Não precisa de banco.
/// Fora do alcance, porque não dá para saber sem falso alarme o que a versão anterior grava e lê: CHECK, UNIQUE, índice único,
/// chave estrangeira ou trigger novos; índice único, UNIQUE ou PK removidos (quebram <c>ON CONFLICT</c>); <c>REVOKE</c> e
/// <c>grants.sql</c>; corpo de função trocado; dados apagados ou reescritos; rótulo novo de enum; coluna que passa a aceitar nulo;
/// e SQL montado em pedaços.
/// </summary>
public sealed class MigrationCompatibilityTests
{
    /// <summary>
    /// Migrações que quebram a versão anterior e foram aceitas assim mesmo: nome da migração e cada achado, como o teste o
    /// escreve. Quem precisar de uma edita ESTA lista no próprio PR, à vista de quem revisa, e diz como fica a volta de versão.
    /// Hoje não há nenhuma.
    /// </summary>
    private static readonly Dictionary<string, string[]> Aceitas = new();

    [Fact]
    public void Nenhuma_migracao_quebra_a_volta_para_a_versao_anterior()
    {
        using var ds = LimiarDbContext.CreateDataSource("Host=sem-banco;Database=limiar");
        using var db = new LimiarDbContext(LimiarDbContext.BuildOptions(ds));
        var assembly = db.GetService<IMigrationsAssembly>();

        var achados = assembly.Migrations.ToDictionary(
            m => m.Key,
            m => Quebras(assembly.CreateMigration(m.Value, db.Database.ProviderName!).UpOperations));

        Assert.NotEmpty(achados);
        var reprovadas = achados.SelectMany(m => m.Value.Except(Aceitas.GetValueOrDefault(m.Key, [])).Select(q => $"{m.Key}: {q}"));
        var sobrando = Aceitas.SelectMany(m => m.Value.Except(achados.GetValueOrDefault(m.Key, [])).Select(q => $"{m.Key}: {q}"));
        Assert.True(!reprovadas.Any(),
            "Migração que quebra a volta à versão anterior (mude-a ou declare em Aceitas):\n" + string.Join("\n", reprovadas));
        Assert.True(!sobrando.Any(), "Item de Aceitas que não existe mais:\n" + string.Join("\n", sobrando));
    }

    public static TheoryData<string, Action<MigrationBuilder>, string> Ruins => new()
    {
        { "apaga tabela", b => b.DropTable("users"), "apaga a tabela users" },
        { "apaga coluna", b => b.DropColumn("status", "users"), "apaga a coluna users.status" },
        { "renomeia tabela", b => b.RenameTable("users", newName: "accounts"), "renomeia ou move a tabela users" },
        { "move de schema", b => b.RenameTable("users", newSchema: "old"), "renomeia ou move a tabela users" },
        { "renomeia coluna", b => b.RenameColumn("status", "users", "state"), "renomeia a coluna users.status" },
        { "apaga schema", b => b.DropSchema("old"), "apaga o schema old" },
        { "apaga sequência", b => b.DropSequence("seq"), "apaga a sequência seq" },
        { "renomeia sequência", b => b.RenameSequence("seq", newName: "seq2"), "renomeia ou move a sequência seq" },
        { "obrigatória sem padrão", b => b.AddColumn<long>("n", "users", nullable: false), "coluna obrigatória sem padrão users.n" },
        {
            "tipo trocado",
            b => b.AlterColumn<int>("balance", "wallets", type: "integer", oldClrType: typeof(long), oldType: "bigint"),
            "troca o tipo de wallets.balance"
        },
        {
            "texto encurtado",
            b => b.AlterColumn<string>("n", "users", type: "character varying(8)", oldClrType: typeof(string), oldType: "character varying(20)"),
            "troca o tipo de users.n"
        },
        {
            "passa a obrigatória",
            b => b.AlterColumn<string>("n", "users", type: "text", nullable: false, oldClrType: typeof(string), oldType: "text", oldNullable: true),
            "passa a exigir valor em users.n"
        },
        {
            "perde o padrão",
            b => b.AlterColumn<long>("n", "users", type: "bigint", oldClrType: typeof(long), oldType: "bigint", oldDefaultValue: 0L),
            "tira o padrão de users.n"
        },
        {
            "rótulo de enum a menos",
            b => b.AlterDatabase().Annotation("Npgsql:Enum:public.cor", "azul").OldAnnotation("Npgsql:Enum:public.cor", "azul,verde"),
            "tira rótulo do enum public.cor"
        },
        { "SQL drop table", b => b.Sql("DROP TABLE IF EXISTS users;"), "SQL: apaga objeto" },
        { "SQL drop function", b => b.Sql("drop function limiar_heartbeat();"), "SQL: apaga objeto" },
        { "SQL drop column", b => b.Sql("ALTER TABLE users\n  DROP COLUMN status;"), "SQL: apaga coluna" },
        { "SQL drop sem COLUMN", b => b.Sql("ALTER TABLE users ADD x text, DROP status;"), "SQL: apaga coluna" },
        { "SQL rename table", b => b.Sql("ALTER TABLE users RENAME TO accounts;"), "SQL: renomeia" },
        { "SQL rename column", b => b.Sql("ALTER TABLE users RENAME status TO state;"), "SQL: renomeia" },
        { "SQL rename de enum", b => b.Sql("ALTER TYPE ledger_reason RENAME VALUE 'a' TO 'b';"), "SQL: renomeia" },
        { "SQL set schema", b => b.Sql("ALTER TABLE users SET SCHEMA old;"), "SQL: muda de schema" },
        { "SQL tipo", b => b.Sql("ALTER TABLE wallets ALTER COLUMN balance TYPE integer;"), "SQL: troca o tipo" },
        { "SQL set not null", b => b.Sql("ALTER TABLE users ALTER device_hash SET NOT NULL;"), "SQL: passa a exigir valor" },
        { "SQL drop default", b => b.Sql("ALTER TABLE users ALTER COLUMN status DROP DEFAULT;"), "SQL: tira o padrão" },
        { "SQL obrigatória sem padrão", b => b.Sql("ALTER TABLE users ADD COLUMN n numeric(10,2) NOT NULL;"), "SQL: coluna obrigatória sem padrão" },
        { "SQL dinâmico", b => b.Sql("DO $$ BEGIN EXECUTE 'DROP TABLE users'; END $$;"), "SQL: apaga objeto" },
    };

    [Theory]
    [MemberData(nameof(Ruins))]
    public void Reprova_o_que_quebra_a_versao_anterior(string caso, Action<MigrationBuilder> up, string esperado)
    {
        var b = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        up(b);
        Assert.True(Quebras(b.Operations).SequenceEqual([esperado]), $"{caso}: {string.Join(" | ", Quebras(b.Operations))}");
    }

    public static TheoryData<string, Action<MigrationBuilder>> Boas => new()
    {
        { "coluna opcional", b => b.AddColumn<string>("n", "users", nullable: true) },
        { "obrigatória com padrão", b => b.AddColumn<long>("n", "users", nullable: false, defaultValue: 0L) },
        { "obrigatória com padrão SQL", b => b.AddColumn<DateTimeOffset>("n", "users", nullable: false, defaultValueSql: "now()") },
        {
            "passa a aceitar nulo",
            b => b.AlterColumn<byte[]>("n", "users", type: "bytea", nullable: true, oldClrType: typeof(byte[]), oldType: "bytea")
        },
        {
            "texto alargado",
            b => b.AlterColumn<string>("n", "users", type: "character varying(20)", oldClrType: typeof(string), oldType: "character varying(8)")
        },
        { "tira check e índice", b => { b.DropCheckConstraint("c", "users"); b.DropIndex("i", "users"); } },
        { "rótulo novo por SQL", b => b.Sql("ALTER TYPE ledger_reason ADD VALUE IF NOT EXISTS 'x';") },
        { "SQL que só acrescenta", b => b.Sql("ALTER TABLE p ADD COLUMN a timestamptz, ADD b boolean NOT NULL DEFAULT false, ADD CONSTRAINT c CHECK (a IS NOT NULL);") },
        { "SQL tira constraint e NOT NULL", b => b.Sql("ALTER TABLE p DROP   CONSTRAINT c, ALTER COLUMN a DROP NOT NULL, RENAME CONSTRAINT d TO e;") },
        { "comentário", b => b.Sql("-- não usa DROP TABLE aqui\n/* ALTER TABLE p RENAME TO q; */ SELECT 1;") },
        { "apaga linhas", b => b.Sql("DELETE FROM refresh_tokens WHERE revoked_at IS NOT NULL; DROP TRIGGER t ON p;") },
    };

    [Theory]
    [MemberData(nameof(Boas))]
    public void Aceita_o_que_so_acrescenta_ou_afrouxa(string caso, Action<MigrationBuilder> up)
    {
        var b = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        up(b);
        Assert.True(Quebras(b.Operations).Length == 0, $"{caso}: {string.Join(" | ", Quebras(b.Operations))}");
    }

    private static string[] Quebras(IEnumerable<MigrationOperation> ops) => ops.SelectMany(Quebras).Distinct().ToArray();

    private static IEnumerable<string> Quebras(MigrationOperation op) => op switch
    {
        DropTableOperation o => [$"apaga a tabela {o.Name}"],
        DropColumnOperation o => [$"apaga a coluna {o.Table}.{o.Name}"],
        RenameTableOperation o => [$"renomeia ou move a tabela {o.Name}"],
        RenameColumnOperation o => [$"renomeia a coluna {o.Table}.{o.Name}"],
        DropSchemaOperation o => [$"apaga o schema {o.Name}"],
        DropSequenceOperation o => [$"apaga a sequência {o.Name}"],
        RenameSequenceOperation o => [$"renomeia ou move a sequência {o.Name}"],
        AddColumnOperation { IsNullable: false, DefaultValue: null, DefaultValueSql: null, ComputedColumnSql: null } o
            => [$"coluna obrigatória sem padrão {o.Table}.{o.Name}"],
        AlterColumnOperation o => QuebrasDeColuna(o),
        AlterDatabaseOperation o => EnumsEncolhidos(o),
        SqlOperation o => QuebrasDeSql(o.Sql),
        _ => [],
    };

    private static IEnumerable<string> QuebrasDeColuna(AlterColumnOperation o)
    {
        var (antes, depois) = (o.OldColumn, o);
        if (antes.ClrType != depois.ClrType || !Alarga(Tipo(antes), Tipo(depois)))
            yield return $"troca o tipo de {o.Table}.{o.Name}";
        if (antes.IsNullable && !depois.IsNullable)
            yield return $"passa a exigir valor em {o.Table}.{o.Name}";
        if (!depois.IsNullable && (antes.DefaultValue, antes.DefaultValueSql) != (null, null) && (depois.DefaultValue, depois.DefaultValueSql) == (null, null))
            yield return $"tira o padrão de {o.Table}.{o.Name}";
    }

    // Sem `type:` na migração, o tipo do banco sai do MaxLength.
    private static string? Tipo(ColumnOperation c) =>
        c.ColumnType ?? (c.ClrType != typeof(string) ? null : c.MaxLength is { } n ? $"varchar({n})" : "text");

    // Mesmo tipo, ou texto com limite maior (ou sem limite): a versão anterior continua gravando e lendo.
    private static bool Alarga(string? antes, string? depois)
    {
        if (antes == depois) return true;
        var (a, d) = (Texto(antes), Texto(depois));
        return a != null && d != null && d >= a;

        static int? Texto(string? tipo) => tipo switch
        {
            "text" or "character varying" => int.MaxValue,
            _ when Regex.Match(tipo ?? "", @"^(?:character varying|varchar)\((\d+)\)$") is { Success: true } m => int.Parse(m.Groups[1].Value),
            _ => null,
        };
    }

    private static IEnumerable<string> EnumsEncolhidos(AlterDatabaseOperation o) =>
        from antes in o.OldDatabase.GetAnnotations()
        where antes.Name.StartsWith("Npgsql:Enum:", StringComparison.Ordinal)
        let depois = ((string?)o.FindAnnotation(antes.Name)?.Value ?? "").Split(',')
        where ((string)antes.Value!).Split(',').Except(depois).Any()
        select $"tira rótulo do enum {antes.Name["Npgsql:Enum:".Length..]}";

    private static IEnumerable<string> QuebrasDeSql(string sql)
    {
        // Tira os comentários e mantém os textos entre aspas: é neles que mora o SQL de um EXECUTE.
        sql = Regex.Replace(sql, @"('(?:[^']|'')*')|--[^\n]*|/\*.*?\*/", m => m.Groups[1].Success ? m.Value : " ", RegexOptions.Singleline);
        foreach (var comando in sql.Split(';'))
        {
            if (Tem(comando, @"\bDROP\s+(TABLE|SCHEMA|VIEW|MATERIALIZED\s+VIEW|FUNCTION|PROCEDURE|TYPE|SEQUENCE|DOMAIN)\b"))
                yield return "SQL: apaga objeto";

            var alter = Regex.Match(comando, @"\bALTER\s+(TABLE|VIEW|MATERIALIZED\s+VIEW|TYPE|FUNCTION|PROCEDURE|SCHEMA|SEQUENCE|DOMAIN)\b", RegexOptions.IgnoreCase);
            if (!alter.Success) continue;
            var resto = comando[alter.Index..];

            if (Tem(resto, @"\bRENAME\b(?!\s+CONSTRAINT\b)")) yield return "SQL: renomeia";
            if (Tem(resto, @"\bSET\s+SCHEMA\b")) yield return "SQL: muda de schema";
            if (Tem(resto, @"\bDROP\s+ATTRIBUTE\b")) yield return "SQL: apaga coluna";
            if (!Tem(alter.Groups[1].Value, "^TABLE$")) continue;

            if (Tem(resto, @"\bDROP\s+(?!\s|(CONSTRAINT|DEFAULT|NOT\s+NULL|IDENTITY|EXPRESSION|TABLE|ATTRIBUTE)\b)")) yield return "SQL: apaga coluna";
            if (Tem(resto, @"\bALTER\s+(COLUMN\s+)?\S+\s+(SET\s+DATA\s+)?TYPE\b")) yield return "SQL: troca o tipo";
            if (Tem(resto, @"\bSET\s+NOT\s+NULL\b")) yield return "SQL: passa a exigir valor";
            if (Tem(resto, @"\bDROP\s+DEFAULT\b")) yield return "SQL: tira o padrão";

            // Uma cláusula por vírgula fora de parênteses: cada ADD responde pelo próprio DEFAULT.
            if (Regex.Matches(resto, @"(?:[^,()]|\((?>[^()]+|\((?<p>)|\)(?<-p>))*(?(p)(?!))\))+").Select(m => m.Value).Any(c =>
                    Tem(c, @"\bADD\s+(?!\s|CONSTRAINT\b|CHECK\b|UNIQUE\b|PRIMARY\b|FOREIGN\b|EXCLUDE\b)") && Tem(c, @"\bNOT\s+NULL\b")
                    && !Tem(c, @"\b(DEFAULT|GENERATED|(SMALL|BIG)?SERIAL)\b")))
                yield return "SQL: coluna obrigatória sem padrão";
        }

        static bool Tem(string texto, string padrao) => Regex.IsMatch(texto, padrao, RegexOptions.IgnoreCase);
    }
}
