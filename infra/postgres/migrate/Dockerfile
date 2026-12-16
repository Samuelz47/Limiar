# Migrador do Limiar (M4-T15, P-76): aplica as migrações do EF e os grants do limiar_app, como limiar_owner.
# A api NUNCA migra em produção/staging (Persistence:MigrateOnStartup desligado; SEC-M4L-05): este é o passo do deploy.
#
# Contexto: backend/ ; contexto adicional `infra` = infra/postgres (grants.sql). O compose faz o build:
#   docker compose run --rm migrate
#
# O script SQL é gerado das MESMAS migrações que a api carrega (idempotente: pode rodar a cada deploy) e aplicado com o
# psql da imagem do postgres, então a imagem final não leva SDK nem .NET.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS script
WORKDIR /src
COPY dotnet-tools.json Directory.Build.props ./
COPY src/Limiar.Persistence/Limiar.Persistence.csproj src/Limiar.Persistence/
RUN dotnet tool restore && dotnet restore src/Limiar.Persistence/Limiar.Persistence.csproj
COPY src/Limiar.Persistence/ src/Limiar.Persistence/
# O dotnet ef grava BOM UTF-8 no começo do arquivo, e o psql não aceita.
RUN dotnet ef migrations script --idempotent --project src/Limiar.Persistence --output /out/schema.sql \
 && sed -i '1s/^\xEF\xBB\xBF//' /out/schema.sql \
 && test -s /out/schema.sql

FROM postgres:17-alpine
COPY --from=script /out/schema.sql /migrate/schema.sql
COPY --from=infra grants.sql /migrate/grants.sql
COPY --from=infra migrate/run.sql migrate/migrate.sh /migrate/
RUN chmod 0555 /migrate/migrate.sh
USER postgres
ENTRYPOINT ["/migrate/migrate.sh"]
