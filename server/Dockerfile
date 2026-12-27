FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /source
COPY server/CloudApi.csproj server/
COPY deploy/Admin/Admin.csproj deploy/Admin/
RUN dotnet restore server/CloudApi.csproj && dotnet restore deploy/Admin/Admin.csproj
COPY server/*.cs server/
COPY src/settings/ProfileGlyphs-16.24.8485056.json src/settings/
COPY deploy/Admin/Program.cs deploy/Admin/
RUN dotnet publish server/CloudApi.csproj -c Release --no-restore --no-self-contained -p:UseAppHost=false -p:ServerGarbageCollection=false -o /out/api \
 && dotnet publish deploy/Admin/Admin.csproj -c Release --no-restore --no-self-contained -p:UseAppHost=false -o /out/admin

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble
WORKDIR /app
COPY --from=build /out/ .
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "api/CloudApi.dll"]
