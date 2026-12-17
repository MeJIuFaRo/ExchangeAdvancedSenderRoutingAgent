# Building and checking the Windows bundle

Run these commands from the repository root on a development machine. Production Exchange servers only need the extracted package.

## Development requirements

- PowerShell 7.2+, .NET SDK 10, Rust 1.97+ with Cargo, rustfmt and clippy. The package builder restores the .NET Framework 4.7.2 reference assemblies from NuGet and targets x64. Setup checks for .NET Framework 4.8 or later on Exchange.
- On Windows, use the x64 MSVC Rust toolchain with the Visual C++ build tools and Windows SDK. On Linux, install the x86_64-w64-mingw32 GCC cross-compiler and run `rustup target add x86_64-pc-windows-gnu`.
- The differential suite uses rust-anything 6.2.0 and .NET 10. Run the recorded comparison under Linux with the invariant locale used for the recording.
- The offline browser suite uses Python 3, Playwright and Chromium. It intercepts all HTTP requests with test data.

## Package

```powershell
pwsh -NoProfile -File ./build.ps1
pwsh -NoProfile -File ./tests/Check-Package.ps1
pwsh -NoProfile -File ./tests/Host/CheckConnectorObjects.ps1
```

The archive is `dist/AdvancedSenderRouting-win-x64.zip`. Only the listed x64 binaries, scripts, web assets, adapter sources, guides, license and checksums are packaged. A clean checkout needs no Exchange files. To compile an extra local adapter for a development check, pass `-ExchangeDllPath` with the directory containing both Exchange DLLs and install the Framework targeting pack. Setup always compiles its own copy on the target server. The bundle is unsigned. Apply your organization's release signing and distribution controls before deployment.

The archive check validates the manifest and PE headers. On Windows it also launches the CLI and Setup help commands and calls the packaged Rust DLL through the .NET Framework service assembly. No live mail or configuration is modified.

## Tests

```sh
cargo test --locked --manifest-path rust/routing-core/Cargo.toml
cargo build --locked --release --manifest-path rust/routing-core/Cargo.toml
dotnet run -c Release --project tests/Adapter
dotnet run -c Release --project tests/Store
dotnet run -c Release --project tests/Host
dotnet run -c Release --project management/Clients/tests
pwsh -NoProfile -File ./setup/Test-Deployment.ps1
python tests/Web/check_ui.py
rust-anything build rust/routing-core
rust-anything diff rust/routing-core
rust-anything bench rust/routing-core
rust-anything gate rust/routing-core
```

The managed test projects use the host Rust library for adapter checks and test doubles for AD and Windows facilities. The setup test uses temporary files, real directory swaps and simulated service operations. The C# reference and [recording instructions](../rust/routing-core/README.md) describe the comparison boundary. The benchmark includes malformed requests and the SDK binding overhead. It is not a measurement of Exchange throughput.

## Windows lab acceptance

For each targeted combination of Exchange and Windows, perform these tests on a disposable Mailbox node with an isolated send destination.

1. Run preflight, install, repair and remove. Confirm the local adapter references, service accounts, file permissions, agent priority, enabled state and preserved legacy data.
2. Use real AD users, direct and nested groups and a user with no grant. Verify local pipe access and the HTTPS form, logout, session revocation and denial of operations outside each role. Grant an editor permission to publish rules and verify they cannot change global settings by restoring history.
3. Exercise a test connector using an authorized account and an account without Exchange RBAC. Confirm routing with message tracking, mixed recipients, P1/P2 changes and local bypass. Check an authorized restart and an unauthorized attempt.
4. Publish during concurrent delivery. Verify no service restart, coherent per-message decisions, conflict handling and rollback. Stop the management service and confirm mail keeps flowing.
5. Check certificate rotation, configuration backups and recovery after an Exchange update. Verify logs do not include passwords or session secrets.
