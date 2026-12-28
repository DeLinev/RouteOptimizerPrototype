FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY src/RouteOptimizer/RouteOptimizer.csproj src/RouteOptimizer/
COPY src/RouteOptimizer.Api/RouteOptimizer.Api.csproj src/RouteOptimizer.Api/
RUN dotnet restore src/RouteOptimizer.Api/RouteOptimizer.Api.csproj
COPY src/ src/
RUN dotnet publish src/RouteOptimizer.Api/RouteOptimizer.Api.csproj \
    -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime
WORKDIR /app
COPY --from=build /out/ ./
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
HEALTHCHECK --interval=5s --timeout=4s --start-period=15s --retries=5 \
    CMD wget -q -T 3 -O /dev/null http://127.0.0.1:8080/health || exit 1
ENTRYPOINT ["dotnet", "RouteOptimizer.Api.dll"]
