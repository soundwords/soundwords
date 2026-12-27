FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY SoundWords/SoundWords.csproj SoundWords/
COPY SoundWords/libman.json SoundWords/
RUN dotnet restore SoundWords/SoundWords.csproj
COPY . .
WORKDIR /src/SoundWords
RUN dotnet publish SoundWords.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
# tini cleans up ended processes that health checks can leave behind.
RUN apt-get update && apt-get install -y --no-install-recommends tini \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish .
ENTRYPOINT ["tini", "--", "dotnet", "SoundWords.dll"]
