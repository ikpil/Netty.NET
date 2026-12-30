using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringZeroCopyBatchTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConsecutiveEntriesForSameBufferTransferOneReference(bool shutdown)
    {
        var channel = new EmbeddedChannel();
        var iov = new IovArray(2);
        var batch = new ZeroCopyBatch(iov);
        var pending = new PendingZeroCopyWrites();
        long id = pending.NextUserData();
        var write = pending.Register(id);
        try
        {
            var outbound = channel.OutboundBuffer();
            ByteBuf buffer = Unpooled.DirectBuffer(8).WriteLong(1);
            _ = outbound.AddMessage(buffer, 8);
            _ = outbound.AddMessage(buffer.Retain(), 8);
            outbound.AddFlush();
            Assert.True(batch.Collect(outbound, 8, UnpooledByteBufAllocator.Default, out _));
            Assert.Equal(2, iov.Count());

            if (shutdown)
            {
                batch.Retain();
                await channel.CloseAsync();
            }

            batch.TransferTo(write);
            if (!shutdown)
            {
                await channel.CloseAsync();
            }

            Assert.Equal(1, buffer.RefCnt());
            pending.Release(id);
            id = 0;
            Assert.Equal(0, buffer.RefCnt());
        }
        finally
        {
            channel.FinishAndReleaseAll();
            batch.Release();
            if (id != 0)
            {
                pending.Release(id);
            }

            iov.Release();
        }
    }
}
