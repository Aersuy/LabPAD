FROM mcr.microsoft.com/dotnet/runtime:9.0 AS base
RUN mkdir -p /data && chown $APP_UID /data
USER $APP_UID
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["src/providers/providersHttp/providersHttp.csproj", "src/providers/providersHttp/"]
RUN dotnet restore "./src/providers/providersHttp/providersHttp.csproj"
COPY . .
WORKDIR "/src/src/providers/providersHttp"
RUN dotnet build "./providersHttp.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./providersHttp.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "providersHttp.dll"]
