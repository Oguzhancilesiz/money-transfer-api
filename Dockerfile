FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first, so that a code change does not download the packages again.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/MoneyTransfer.Domain/*.csproj src/MoneyTransfer.Domain/
COPY src/MoneyTransfer.Infrastructure/*.csproj src/MoneyTransfer.Infrastructure/
COPY src/MoneyTransfer.Api/*.csproj src/MoneyTransfer.Api/
RUN dotnet restore src/MoneyTransfer.Api

COPY src/ src/
RUN dotnet publish src/MoneyTransfer.Api --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "MoneyTransfer.Api.dll"]
