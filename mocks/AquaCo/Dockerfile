# ---- build stage ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY AquaCo.Mock/AquaCo.Mock.csproj AquaCo.Mock/
RUN dotnet restore AquaCo.Mock/AquaCo.Mock.csproj
COPY AquaCo.Mock/ AquaCo.Mock/
RUN dotnet publish AquaCo.Mock/AquaCo.Mock.csproj -c Release -o /app/publish --no-restore

# ---- runtime stage ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENV PORT=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "AquaCo.Mock.dll"]
