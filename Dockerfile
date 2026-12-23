# Builds the .pext package:  docker build --output dist .
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /work
COPY nuget.config ./
COPY src/LibraryHtmlExporter.csproj src/
RUN dotnet restore src
COPY src src
RUN dotnet build src -c Release --no-restore -t:Pext -p:PextDir=/out/

FROM scratch
COPY --from=build /out/ /
