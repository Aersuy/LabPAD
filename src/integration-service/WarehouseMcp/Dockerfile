FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS base
USER $APP_UID
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["src/integration-service/WarehouseMcp/WarehouseMcp.csproj", "src/integration-service/WarehouseMcp/"]
RUN dotnet restore "./src/integration-service/WarehouseMcp/WarehouseMcp.csproj"
COPY . .
WORKDIR "/src/src/integration-service/WarehouseMcp"
RUN dotnet build "./WarehouseMcp.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./WarehouseMcp.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
RUN mkdir -p /app/data
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "WarehouseMcp.dll"]
