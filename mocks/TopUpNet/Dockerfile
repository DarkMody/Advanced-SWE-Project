# ---- build stage ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY TopUpNet.Mock/TopUpNet.Mock.csproj TopUpNet.Mock/
RUN dotnet restore TopUpNet.Mock/TopUpNet.Mock.csproj
COPY TopUpNet.Mock/ TopUpNet.Mock/
RUN dotnet publish TopUpNet.Mock/TopUpNet.Mock.csproj -c Release -o /app/publish --no-restore

# ---- runtime stage ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENV PORT=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "TopUpNet.Mock.dll"]
