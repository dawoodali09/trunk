FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props Trunk.sln ./
COPY src/Trunk.Web/Trunk.Web.csproj src/Trunk.Web/
COPY tests/Trunk.Tests/Trunk.Tests.csproj tests/Trunk.Tests/
RUN dotnet restore src/Trunk.Web/Trunk.Web.csproj

COPY . .
RUN dotnet publish src/Trunk.Web/Trunk.Web.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
RUN mkdir -p /app/App_Data && chown "$APP_UID" /app/App_Data
USER $APP_UID
VOLUME /app/App_Data
ENTRYPOINT ["dotnet", "Trunk.Web.dll"]
