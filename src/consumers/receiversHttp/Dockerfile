FROM mcr.microsoft.com/dotnet/runtime:9.0 AS base
RUN mkdir -p /data && chown $APP_UID /data
USER $APP_UID
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["src/consumers/receiversHttp/receiversHttp.csproj", "src/consumers/receiversHttp/"]
RUN dotnet restore "./src/consumers/receiversHttp/receiversHttp.csproj"
COPY . .
WORKDIR "/src/src/consumers/receiversHttp"
RUN dotnet build "./receiversHttp.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./receiversHttp.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "receiversHttp.dll"]
