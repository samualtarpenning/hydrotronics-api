FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base
WORKDIR /app
EXPOSE 5080
ENV ASPNETCORE_URLS=http://0.0.0.0:5080
ENV Garden__DatabasePath=/app/data/hydrotronics-garden.db

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["hydrotronics-api/hydrotronics-api.csproj", "hydrotronics-api/"]
RUN dotnet restore "./hydrotronics-api/hydrotronics-api.csproj"
COPY . .
WORKDIR /src/hydrotronics-api
RUN dotnet build "./hydrotronics-api.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./hydrotronics-api.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
USER root
RUN mkdir -p /app/data && chown -R app:app /app/data
USER app
ENTRYPOINT ["dotnet", "hydrotronics-api.dll"]
