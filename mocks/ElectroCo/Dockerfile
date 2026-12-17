# ---- build stage ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ElectroCo.Mock/ElectroCo.Mock.csproj ElectroCo.Mock/
RUN dotnet restore ElectroCo.Mock/ElectroCo.Mock.csproj
COPY ElectroCo.Mock/ ElectroCo.Mock/
RUN dotnet publish ElectroCo.Mock/ElectroCo.Mock.csproj -c Release -o /app/publish --no-restore

# ---- runtime stage ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENV PORT=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ElectroCo.Mock.dll"]
