# 0014: `.NET 10`/`.NET 11` multi-targeting, strict analyzer gates & tiered verification

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

A security-critical modular library suite spanning 27 libraries, 27 unit test projects, and 21 integration test projects must maintain zero-warning code quality, deterministic NuGet packaging, cross-TFM compatibility, and reliable test coverage across both pure offline CI environments and Docker-enabled integration environments.

## Decision

1. **Multi-target `net10.0` and `net11.0` with C# 15 (`LangVersion 15.0`)**: Every library and test project compiles and runs tests against both current LTS/production `.NET 10` and preview `.NET 11`, catching API or runtime regressions early.
2. **Strict compiler and analyzer posture**:
   - `<Nullable>enable</Nullable>` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` globally in `Directory.Build.props`.
   - Deterministic builds (`DeterministicBuild.targets`) with `.snupkg` symbol packages for every library.
   - Opt-in full Interop analyzer suite (`-p:UseInteropAnalyzers=true`: Roslynator, Meziantou, SonarAnalyzer, StyleCop, Puma Security, SecurityCodeScan, IDisposableAnalyzers, VS Threading Analyzers) for deep security/style audits.
3. **Four-tier testing pyramid**:
   - **Unit tests (`test/unit/`, 27 projects)**: Fast, deterministic, zero external dependencies — covering pipeline invariants, composite policies, progress math, DI validation, error mapping, and protocol framing.
   - **HTTP wire-level integration tests (WireMock.Net + Kestrel/Alba/Reqnroll)**: Exercise real HTTP/gRPC/GraphQL/Tus wire formats, redirect stripping, auth headers, and SaaS APIs (`SharePoint`, `OneDrive`, `GoogleDrive`, `Dropbox`, `Box`, `AzureFiles`, `Artifactory`, `NuGet`, `YaraX` HTTP wire) with zero Docker dependency.
   - **Containerized emulator integration tests (Testcontainers)**: Exercise real wire protocols against Azurite, MinIO, FakeGcsServer, OpenSSH SFTP, Explicit FTPS, Samba SMB3, Apache `mod_dav`, `clamav/clamav:1.4`, and `adaskothebeast/yarax-webapi:chiseled`. Auto-skip cleanly when Linux Docker is unavailable or `FILETRANSFER_SKIP_DOCKER_TESTS=1`.
   - **Opt-in live cloud & boundary suites**: Independent live AWS S3 / R2 / MinIO contract suite (`Category=LiveS3`), live ClamAV (`UPLOADS_CLAMD_TEST_PORT`), and exact `2 GiB` / `2 GiB + 1 byte` Kestrel boundary test (`UPLOADS_LARGE_TESTS=1`).

## Alternatives Considered

1. **Mock everything and skip real protocol/container tests**: Misses real-world SFTP rename quirks, SMB3 dialect negotiation, FTPS TLS pinning, ClamAV framing, and YARA-X HTTP multipart behavior. Rejected.
2. **Require Docker for every test run**: Slows down inner developer loops and fails on constrained runners without Docker. Auto-skipping container tests with WireMock wire suites gives the best of both worlds.

## Consequences

- ✅ Fast offline verification (`FILETRANSFER_SKIP_DOCKER_TESTS=1`) executes all 27 unit suites + WireMock + ASP.NET Core/Tus/gRPC/HotChocolate integration suites in seconds across both `net10.0` and `net11.0`.
- ✅ High real-world confidence across every protocol, cloud emulator, and security boundary.
