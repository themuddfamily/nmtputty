# syntax=docker/dockerfile:1.7

FROM mcr.microsoft.com/dotnet/sdk:8.0@sha256:3c0edbfe1549dd93fb789dc96299a40df865ad7bffefcaf38e8c05940686d641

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
