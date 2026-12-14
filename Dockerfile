FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY RetroVideoPortal.slnx ./
COPY src/RetroVideoPortal.Core/RetroVideoPortal.Core.csproj src/RetroVideoPortal.Core/
COPY src/RetroVideoPortal.Infrastructure/RetroVideoPortal.Infrastructure.csproj src/RetroVideoPortal.Infrastructure/
COPY src/RetroVideoPortal.Web/RetroVideoPortal.Web.csproj src/RetroVideoPortal.Web/
RUN dotnet restore src/RetroVideoPortal.Web/RetroVideoPortal.Web.csproj
COPY src/ src/
RUN dotnet publish src/RetroVideoPortal.Web/RetroVideoPortal.Web.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DataDirectory=/data \
    Database__Path=/data/portal.db
EXPOSE 8080
VOLUME ["/data"]
COPY --from=build /app/publish .
RUN mkdir -p /data /bootstrap && chown -R $APP_UID:$APP_UID /data /bootstrap
USER $APP_UID
ENTRYPOINT ["dotnet", "RetroVideoPortal.Web.dll"]
