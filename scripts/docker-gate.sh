#!/usr/bin/env bash
set -euo pipefail

solution="nmtputty.sln"
core_tests="tests/NmTputty.Core.Tests/NmTputty.Core.Tests.csproj"

dotnet restore "$solution" \
  --property:EnableWindowsTargeting=true

dotnet build "$solution" \
  --configuration Release \
  --no-restore \
  --property:EnableWindowsTargeting=true \
  --property:ContinuousIntegrationBuild=true

dotnet format "$solution" \
  --verify-no-changes \
  --no-restore

dotnet run \
  --project "$core_tests" \
  --configuration Release \
  --no-build \
  --no-restore

if grep \
  --recursive \
  --line-number \
  --extended-regexp \
  --include='*.cs' \
  --exclude-dir=bin \
  --exclude-dir=obj \
  '\<(SendInput|SendKeys|SetForegroundWindow|keybd_event|mouse_event|AppActivate|SwitchDesktop)\>' \
  src tests
then
  echo "Global input or foreground-focus injection is a release blocker." >&2
  exit 1
fi

if grep \
  --recursive \
  --line-number \
  --perl-regexp \
  --include='*.cs' \
  --exclude-dir=bin \
  --exclude-dir=obj \
  '^\s*_\s*=(?!\s*await\b)\s*.*Async\s*\(' \
  src
then
  echo "Detached async work must use BackgroundTaskObserver." >&2
  exit 1
fi

portable_output="$(mktemp -d)"
trap 'rm -rf "$portable_output"' EXIT

dotnet publish \
  src/NmTputty.App/NmTputty.App.csproj \
  --configuration Release \
  --property:EnableWindowsTargeting=true \
  --property:PublishProfile=Portable-x64 \
  --property:ContinuousIntegrationBuild=true \
  --output "$portable_output"

mapfile -t portable_files < <(
  find "$portable_output" -maxdepth 1 -type f -printf '%f\n' |
    sort
)
expected_portable_files=(
  "LICENSE.txt"
  "nmtputty.exe"
  "portable.marker"
)
if [[ "${portable_files[*]}" != "${expected_portable_files[*]}" ]]
then
  printf 'Unexpected portable payload: %s\n' \
    "${portable_files[*]}" >&2
  exit 1
fi

portable_signature="$(
  od -An -t x1 -N 2 "$portable_output/nmtputty.exe" |
    tr -d '[:space:]'
)"
if [[ "$portable_signature" != "4d5a" ]]
then
  echo "The portable executable does not have a PE MZ signature." >&2
  exit 1
fi

portable_length="$(stat --format='%s' "$portable_output/nmtputty.exe")"
echo "Verified three-file win-x64 portable payload (${portable_length} bytes)."
echo "Containerized build, format, Core, source-safety, and publish gates passed."
