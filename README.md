# Netty.NET

Netty.NET is a C# port of Netty based on [Netty 4.2.21.Final](https://github.com/netty/netty/commit/6416031822ea659beb0a684b16f15680b9282c78).

## Upstream-faithful porting

The pinned Netty version is the reference for behavior, control flow, method names and responsibilities, and test assertions. We adapt the port only where differences in C#, the .NET runtime, or available APIs require it, and document why.

When a ported test fails, we compare both the implementation and the test with their Java counterparts to locate and fix the divergence.

## Running the tests

CI enables compiler optimizations for the exhaustive HTTP header checks and large compression tests. It keeps the Debug configuration because the HTTP/2 tests verify `Debug.Assert` failures.

To use the same settings locally, run these commands from the repository root. Replace `net10.0` with `net11.0` to test .NET 11.

```sh
dotnet build Netty.NET.sln -c Debug -f net10.0 --no-incremental -p:Optimize=true
dotnet test Netty.NET.sln -c Debug -f net10.0 --no-build -m:1
```

For source-level debugging, rebuild with `--no-incremental` and omit `-p:Optimize=true`.

### Optional Linux UDT tests

Netty 4.2.21 marks UDT as deprecated. The internal Linux IPv4 port uses UDT 4 through a C++ adapter because .NET sockets cannot represent UDT handles. On Ubuntu, install `libudt-dev` and `g++`. Build the adapter after the managed build and before running the tests.

```sh
g++ -std=c++17 -O2 -fPIC -shared src/Netty.NET.Transport/Channels/Udt/netty_udt.cpp -ludt \
  -o test/Netty.NET.Transport.Tests/bin/Debug/net10.0/libnetty_udt.so
```

Use the matching output directory for .NET 11. The UDT tests check channel metadata and provider factories. They skip when the native provider is unavailable.
