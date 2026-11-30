# Contributing to Cantus

Thank you for your interest in contributing to Cantus!

For the comprehensive, full-length guide on project architecture, debugging, and local environment setup, please visit the [Official Contributing Guide](https://cantus.docs.jav26122.net/contributing/).

---

## Quickstart for Contributors

### 1. Prerequisites
- **[.NET 10 SDK](https://dotnet.microsoft.com/)** (`v10.0.100+`)
- **[Uno Platform wasm-tools](https://platform.uno/)**: `dotnet workload install wasm-tools`
- **[Spotify Developer Account](https://developer.spotify.com/dashboard)** (Free Client ID for local API testing)

### 2. Fork & Clone
```bash
git clone https://github.com/<your-username>/Cantus.git
cd Cantus
git checkout -b feature/my-feature
```

### 3. Build & Test
```bash
# Build solution
dotnet build Cantus.slnx

# Run all test suites
dotnet test Cantus.slnx

# Format code
dotnet format Cantus.slnx
```

### 4. Running Locally
```bash
# Start ASP.NET Core backend server (Development keeps the database in the working directory)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/Cantus.Server

# Run Desktop Client
dotnet run --project src/Cantus.Client/Cantus.Client/Cantus.Client.csproj -f net10.0-desktop
```

---

## Coding Standards

Cantus adheres to strict C# conventions:
- **No `var`**: Always use explicit types (`string title = "..."`, `int count = 0`).
- **Target-typed `new()`**: Use `List<LyricLine> list = new();` when the type is declared on the left.
- **File-scoped namespaces**: `namespace Cantus.Core;`.
- **One type per file**: Each class, interface, record and enum gets its own file named after it (interfaces in `IName.cs`). Only an extremely simple type strictly tied to the file's main type, like a result enum only that interface uses, may share a file.
- **Allman bracing**: Opening `{` on its own line.
- **Structured logging**: Never interpolate strings into logger calls (use `_logger.LogInformation("Message {Param}", param)`).

---

## Versions and Releases

- Local and CI builds report the default `Version` in `Directory.Build.props`: the next planned release with a `-dev` suffix (for example `0.6.0-dev`).
- A release is cut by pushing a SemVer tag such as `v0.2.0-beta.1`. The release workflow strips the leading `v` and passes the rest as `-p:Version` (and `APP_VERSION` for the Docker image), so release builds report exactly the tag's version.
- A tag with a pre-release suffix (`-beta.1`, `-rc.1`) is published as a pre-release.
- After a release, raise the default in `Directory.Build.props` to the next planned version with a `-dev` suffix.
- Windows builds are signed with Azure Artifact Signing when the `signing` environment is configured. It needs the secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`, and the variables `ARTIFACT_SIGNING_ENDPOINT`, `ARTIFACT_SIGNING_ACCOUNT` and `ARTIFACT_SIGNING_PROFILE`. The Azure app's federated credential trusts that environment's OIDC subject, and the app needs the Artifact Signing Certificate Profile Signer role on the profile. Without `ARTIFACT_SIGNING_ACCOUNT` the release still runs, and warns that the Windows packages are unsigned.
- Every release package and the Docker image get a GitHub build provenance attestation. Check one with `gh attestation verify <file> -R jav76/Cantus`, or `gh attestation verify oci://ghcr.io/jav76/cantus:<version> -R jav76/Cantus` for the image.

---

## Submitting a Pull Request

1. Verify that your code builds cleanly (`dotnet build Cantus.slnx --configuration Release`).
2. Verify that all tests pass (`dotnet test Cantus.slnx`).
3. Run code formatting (`dotnet format Cantus.slnx`).
4. Submit your PR against the `main` branch with a clear title and description of your changes.

For full details, please read our [Contributing Documentation](https://cantus.docs.jav26122.net/contributing/).
