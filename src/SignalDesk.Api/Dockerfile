FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/SignalDesk.Core/SignalDesk.Core.csproj src/SignalDesk.Core/
COPY src/SignalDesk.Infrastructure/SignalDesk.Infrastructure.csproj src/SignalDesk.Infrastructure/
COPY src/SignalDesk.Api/SignalDesk.Api.csproj src/SignalDesk.Api/
RUN dotnet restore src/SignalDesk.Api/SignalDesk.Api.csproj
COPY src/ src/
RUN dotnet publish src/SignalDesk.Api/SignalDesk.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# Day 6: ffmpeg cuts the face clips out of the recorded base clips before lip sync.
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "SignalDesk.Api.dll"]
