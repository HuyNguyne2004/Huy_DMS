FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY src/ src/
RUN dotnet restore src/CloudDms.Auth.API/CloudDms.Auth.API.csproj --locked-mode
RUN dotnet publish src/CloudDms.Auth.API/CloudDms.Auth.API.csproj -c Release --no-restore -o /app
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["sh", "-c", "cp /run/certs/ca.crt /usr/local/share/ca-certificates/cloud-dms.crt && update-ca-certificates >/dev/null 2>&1 && export AccessTokens__PrivateKeyPem=\"$(cat /run/certs/access.key)\" && exec dotnet CloudDms.Auth.API.dll"]
