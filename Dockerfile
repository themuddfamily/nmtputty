# syntax=docker/dockerfile:1.7

FROM mcr.microsoft.com/dotnet/sdk:9.0.316@sha256:2205fd3a7cf5e422c58398a9968aa8b5041fdbb47c76574fe631082e4cbfa2b8

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    NUGET_XMLDOC_MODE=skip \
    EnableWindowsTargeting=true

WORKDIR /workspace

COPY . .

RUN --mount=type=cache,id=nmtputty-nuget,target=/root/.nuget/packages,sharing=locked \
    chmod +x ./scripts/docker-gate.sh \
    && ./scripts/docker-gate.sh

CMD ["dotnet", "run", "--project", "tests/NmTputty.Core.Tests/NmTputty.Core.Tests.csproj", "--configuration", "Release", "--no-build", "--no-restore"]
