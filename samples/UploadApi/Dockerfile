ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0
ARG BASE_IMAGE=mcr.microsoft.com/dotnet/aspnet:11.0

FROM ${SDK_IMAGE} AS build
WORKDIR /source
COPY global.json Directory.Build.props Directory.Build.targets DeterministicBuild.targets CHANGELOG.md README.md LICENSE ./
COPY src/ ./src/
COPY samples/UploadApi/ ./samples/UploadApi/
RUN dotnet restore samples/UploadApi/UploadApi.csproj \
    -p:UseLocalStorageProjects=false -p:UseLocalMessagingProjects=false -p:UseLocalFileScanProjects=false
RUN dotnet publish samples/UploadApi/UploadApi.csproj \
    -c Release \
    --no-restore \
    -p:UseAppHost=false \
    -p:UseLocalStorageProjects=false -p:UseLocalMessagingProjects=false -p:UseLocalFileScanProjects=false \
    -o /out

FROM ${BASE_IMAGE}
WORKDIR /app
COPY --from=build /out .
RUN mkdir -p /uploads /staging /data/staging /data/intermediate /data/final /data/keys \
    && chown -R "$APP_UID" /uploads /staging /data \
    && chmod 700 /uploads /staging /data /data/staging /data/intermediate /data/final /data/keys
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Uploads__DataRoot=/uploads
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "UploadApi.dll"]
