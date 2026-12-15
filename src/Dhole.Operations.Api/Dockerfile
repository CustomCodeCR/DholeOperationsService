# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG GITHUB_ACTOR=github-actions
WORKDIR /src
COPY . .
RUN --mount=type=secret,id=github_token,required=true \
    export NuGetPackageSourceCredentials_github="Username=${GITHUB_ACTOR};Password=$(cat /run/secrets/github_token);ValidAuthenticationTypes=Basic" && \
    dotnet restore src/Dhole.Operations.Api/Dhole.Operations.Api.csproj --configfile NuGet.Config
RUN dotnet publish src/Dhole.Operations.Api/Dhole.Operations.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS renderer
# Public OS dependencies only: this stage can be cached without exporting application code or private NuGet packages.
ARG RENDERER_CACHE_EPOCH=manual
RUN echo "Renderer package refresh: ${RENDERER_CACHE_EPOCH}" && \
    apt-get -o Acquire::Retries=2 -o Acquire::http::Timeout=30 -o Acquire::https::Timeout=30 -o APT::Update::Error-Mode=any update && \
    apt-get -o Acquire::Retries=2 -o Acquire::http::Timeout=30 -o Acquire::https::Timeout=30 install -y --no-install-recommends libreoffice-writer fonts-liberation fonts-crosextra-carlito fonts-crosextra-caladea fontconfig && \
    rm -rf /var/lib/apt/lists/*
FROM renderer AS final
WORKDIR /app
ENV TZ=America/Costa_Rica
EXPOSE 8080 8081
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Dhole.Operations.Api.dll"]
