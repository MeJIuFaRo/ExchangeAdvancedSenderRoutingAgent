# Exchange routing core

One `Evaluate` call selects the sender, computes one optional alias for the
message and returns one decision per recipient in its original position. A rule
index is zero-based, with `-1` for no match. A null address space leaves the
Exchange route unchanged. A null `From` or `Envelope` leaves that address alone.
The core reads no files and holds no global configuration.

## Build and verification

Run from the repository root with Rust 1.97 or newer. The differential checks
also require the .NET 10 SDK and rust-anything 6.2.0.

```sh
cargo test --locked --manifest-path rust/routing-core/Cargo.toml
cargo build --locked --release --manifest-path rust/routing-core/Cargo.toml
dotnet run --project tests/Adapter -c Release
rust-anything build rust/routing-core
rust-anything diff rust/routing-core
rust-anything bench rust/routing-core
rust-anything gate rust/routing-core
```

The [C# reference](../../oracle/RoutingOracle.cs) extracts decision logic from
commit `80c1c4d` for tests. The recorded cases include JSON mutations, invalid
requests and [synthetic mail scenarios](../../oracle/inputs.jsonl). To renew the
baseline after a reviewed reference change, reproduce the recording locale
with `LC_ALL=C.UTF-8 rust-anything record rust/routing-core --inputs oracle/inputs.jsonl --messages`
on Linux. The original C# regex uses the current culture. The Exchange adapter
passes `MatchDottedI` so the matcher follows the host's treatment of İ and i
in address and wildcard patterns. Recorded requests default to invariant matching.
Review the new cases and rerun the checks. The benchmark includes malformed
input and the SDK binding overhead. It cannot predict Exchange throughput.

## Integration

The port was scaffolded with
`rust-anything bridge oracle RoutingOracle.cs --name routing-core -o rust/routing-core --end-state bindings`.
Edit `src/port.rs` and use `rust-anything refresh rust/routing-core` after a
signature change. Keep the recorded manifest root relative to the crate.

The generated `cs/RoutingCore.cs` wrapper is used by the SDK verification driver.
Exchange uses the [.NET Framework adapter](../../src/RoutingEngine.cs), which
loads the Windows x64 `routing_core.dll` packaged as `RoutingCore.dll` beside
the managed assembly. Both use the same generated C ABI. Pass `Evaluate` and a
single-element JSON array containing the serialized request string as two
NUL-terminated UTF-8 arguments to `rust_anything_call`. Read the JSON reply's
`ok` string or its `error` or `panic` field. Release the returned pointer once
with `rust_anything_free`. The Exchange adapter applies edits only after
validating the response.
