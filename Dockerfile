FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/PgMcp/PgMcp.csproj src/PgMcp/
RUN dotnet restore src/PgMcp/PgMcp.csproj
COPY src/PgMcp/ src/PgMcp/
RUN dotnet publish src/PgMcp/PgMcp.csproj -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --retries=3 \
    CMD wget -q -O - http://localhost:8080/health || exit 1
ENTRYPOINT ["dotnet", "PgMcp.dll"]
