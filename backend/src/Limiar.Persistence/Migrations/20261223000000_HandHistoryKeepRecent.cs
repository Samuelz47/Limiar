using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>
    /// P-432 (SEC-R185-01, D-154): o banco recusa apagar mão recente, mesmo para quem tem o <c>DELETE</c> (o <c>limiar_app</c>,
    /// para a retenção de 30 dias). O trigger é do <c>limiar_owner</c>, que roda as migrações, e a idade é medida pelo relógio do
    /// banco. 168 horas, e não '7 days', para não depender do fuso da sessão. O modelo do EF não muda.
    /// </summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261223000000_HandHistoryKeepRecent")]
    public partial class HandHistoryKeepRecent : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            CREATE FUNCTION limiar_keep_recent_hands() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              RAISE EXCEPTION 'hand_history: mão com menos de 7 dias não se apaga' USING ERRCODE = 'restrict_violation';
            END $$;

            CREATE TRIGGER hand_history_keep_recent BEFORE DELETE ON hand_history
              FOR EACH ROW WHEN (OLD.ended_at > now() - interval '168 hours') EXECUTE FUNCTION limiar_keep_recent_hands();
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            DROP TRIGGER hand_history_keep_recent ON hand_history;
            DROP FUNCTION limiar_keep_recent_hands();
            """);
    }
}
