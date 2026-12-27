FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/Campuchia/*.csproj ./
RUN dotnet restore
COPY src/Campuchia/*.cs ./
COPY src/Campuchia/Schema.sql ./
COPY src/Campuchia/TestQrLabel.bin ./
COPY src/Campuchia/appsettings.json ./
COPY src/Campuchia/wwwroot/ ./wwwroot/
RUN dotnet publish -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
ENV DataDirectory=/data
RUN mkdir -p /data && chown "$APP_UID" /data
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Campuchia.dll"]
