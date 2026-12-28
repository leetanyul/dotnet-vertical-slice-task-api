FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble AS build
WORKDIR /build
COPY global.json Directory.Build.props ./
COPY src/TaskApi/TaskApi.csproj src/TaskApi/packages.lock.json src/TaskApi/
RUN dotnet restore src/TaskApi --locked-mode
COPY src/ src/
RUN dotnet publish src/TaskApi -c Release --no-restore --no-self-contained -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_HTTP_PORTS=8080
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "TaskApi.dll"]
