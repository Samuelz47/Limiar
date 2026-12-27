# Build context: backend/  (docker build -f backend/Dockerfile backend)
# Imagens base presas por digest (SEC-R282-07). Como atualizar: infra/README.md, "Imagens base e pacotes".
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Limiar.Engine/Limiar.Engine.csproj src/Limiar.Engine/packages.lock.json src/Limiar.Engine/
COPY src/Limiar.Bots/Limiar.Bots.csproj src/Limiar.Bots/packages.lock.json src/Limiar.Bots/
COPY src/Limiar.Contracts/Limiar.Contracts.csproj src/Limiar.Contracts/packages.lock.json src/Limiar.Contracts/
COPY src/Limiar.Persistence/Limiar.Persistence.csproj src/Limiar.Persistence/packages.lock.json src/Limiar.Persistence/
COPY src/Limiar.Server/Limiar.Server.csproj src/Limiar.Server/packages.lock.json src/Limiar.Server/
RUN dotnet restore src/Limiar.Server/Limiar.Server.csproj --locked-mode
COPY src/ src/
RUN dotnet publish src/Limiar.Server/Limiar.Server.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine@sha256:9dd98219c969bce690111b002347724bbcb903c4604ec3bd09b452ed640b816a AS runtime
WORKDIR /app
COPY --from=build /app ./
# Perfil de memória para VPS de 2 GB (docs/03 §7). O limite de heap pode ser ajustado no compose.
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_gcServer=0 \
    DOTNET_gcConcurrent=0 \
    DOTNET_GCConserveMemory=5 \
    DOTNET_GCHeapHardLimit=0x30000000 \
    DOTNET_TieredPGO=0 \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
# Jwt__Key é obrigatório e deve ser injetado no runtime (nunca embutido na imagem).
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Limiar.Server.dll"]
