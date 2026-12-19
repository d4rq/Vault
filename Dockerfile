FROM docker.io/library/node:24-bookworm-slim AS frontend
WORKDIR /build/src/Vault.Web
COPY src/Vault.Web/package.json src/Vault.Web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY src/Vault.Web/ ./
RUN npm run build:backend

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS publish
WORKDIR /build/src/Vault.Api
COPY src/Vault.Api/ ./
COPY docs/openapi.json /build/docs/openapi.json
COPY --from=frontend /build/src/Vault.Api/src/Vault.Api.Web/wwwroot/ src/Vault.Api.Web/wwwroot/
RUN dotnet publish src/Vault.Api.Web/Vault.Api.Web.csproj -c Release -o /app -p:BuildVaultConsole=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__Vault="Data Source=/data/vault.db"
RUN mkdir /data && chown "$APP_UID" /data
COPY --from=publish /app/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Vault.Api.Web.dll"]
