FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Omer.AgentKit/Omer.AgentKit.csproj src/Omer.AgentKit/
COPY src/TrBiz.Core/TrBiz.Core.csproj src/TrBiz.Core/
COPY src/TrBiz.Mcp/TrBiz.Mcp.csproj src/TrBiz.Mcp/
RUN dotnet restore src/TrBiz.Mcp/TrBiz.Mcp.csproj
COPY src/ src/
RUN dotnet publish src/TrBiz.Mcp/TrBiz.Mcp.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    AllowedHosts=* \
    DOTNET_gcServer=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "TrBiz.Mcp.dll"]
