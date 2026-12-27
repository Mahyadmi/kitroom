FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app
COPY src/Kitroom/Kitroom.csproj src/Kitroom/
RUN dotnet restore src/Kitroom/Kitroom.csproj
COPY src src
RUN dotnet publish src/Kitroom/Kitroom.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
ENV PORT=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Kitroom.dll"]
