# Сервер CipherTrack для хостинга (Render и любой другой, где есть Docker).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY CipherTrack.csproj ./
RUN dotnet restore CipherTrack.csproj
COPY . .
RUN dotnet publish CipherTrack.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    PORT=8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "CipherTrack.dll"]
