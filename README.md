# Netty.NET

Netty.NET is a C# port of Netty based on [Netty 4.2.21.Final](https://github.com/netty/netty/commit/6416031822ea659beb0a684b16f15680b9282c78).

## Upstream-faithful porting

The pinned Netty version is the reference for behavior, control flow, method names and responsibilities, and test assertions. We adapt the port only where differences in C#, the .NET runtime, or available APIs require it, and document why.

When a ported test fails, we compare both the implementation and the test with their Java counterparts to locate and fix the divergence.
