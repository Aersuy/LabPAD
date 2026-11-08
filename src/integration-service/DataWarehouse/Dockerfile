FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS base
USER $APP_UID
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["src/integration-service/DataWarehouse/DataWarehouse.csproj", "src/integration-service/DataWarehouse/"]
RUN dotnet restore "./src/integration-service/DataWarehouse/DataWarehouse.csproj"
COPY . .
WORKDIR "/src/src/integration-service/DataWarehouse"
RUN dotnet build "./DataWarehouse.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./DataWarehouse.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
RUN mkdir -p /app/data
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "DataWarehouse.dll"]
