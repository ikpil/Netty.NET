using System.IO;
using Netty.NET.Common.Internal;

namespace Netty.NET.Common;

/// <summary>
/// Reads at most one byte beyond the bound to detect oversized input, then
/// throws IOException on subsequent reads, matching Netty's BoundedInputStream.
/// </summary>
public sealed class BoundedInputStream : BoundedStream
{
    public BoundedInputStream(Stream inner, long limit) : base(inner, limit)
    {
    }

    public BoundedInputStream(Stream inner) : base(inner)
    {
    }
}
