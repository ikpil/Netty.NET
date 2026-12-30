using System.Threading.Tasks;
using Netty.NET.Buffer;
using Netty.NET.Transport.Channels.Embedded;
using Netty.NET.Transport.Channels.Uring;

namespace Netty.NET.Transport.Tests;

public class IoUringZeroCopyBatchTest
{
    [Fact]
    public void ReuseBatchAfterReleasingUnsubmittedWrite()
    {
        var channel = new EmbeddedChannel();
        var batch = new ZeroCopyBatch();
        var iov = new IovArray(4);
        try
        {
            var outbound = channel.OutboundBuffer();
            ByteBuf small = Unpooled.DirectBuffer(1).WriteByte(1);
            ByteBuf large = Unpooled.DirectBuffer(8).WriteLong(2);
            _ = outbound.AddMessage(small, 1, TestContext.Current.CancellationToken);
            _ = outbound.AddMessage(large, 8, TestContext.Current.CancellationToken);
            outbound.AddFlush();

            for (int round = 0; round < 2; round++)
            {
                int offset = iov.Count();
                outbound.ForEachFlushedMessage(batch.Scan(8, iov));
                Assert.True(batch.ScannedLarge());
                Assert.True(batch.AllocateMerged(UnpooledByteBufAllocator.Default));
                batch.Collect(outbound, iov, offset);
                Assert.Equal(offset + 2, iov.Count());
                Assert.Equal(1, iov.Length(offset));
                Assert.Equal(8, iov.Length(offset + 1));
                var retained = batch.Retain();
                try
                {
                    Assert.Equal(2, retained.Count);
                    Assert.Same(large, retained[0]);
                    Assert.Equal(2, large.RefCnt());
                    Assert.Empty(batch.Retain());
                    batch.Release();
                    Assert.Equal(2, large.RefCnt());
                    Assert.Equal(1, retained[1].RefCnt());
                }
                finally
                {
                    foreach (var buffer in retained)
                    {
                        buffer.Release();
                    }
                }

                Assert.Equal(0, retained[1].RefCnt());
                Assert.Equal(1, large.RefCnt());
            }
        }
        finally
        {
            batch.Release();
            channel.FinishAndReleaseAll();
            iov.Release();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConsecutiveEntriesForSameBufferTransferOneReference(bool shutdown)
    {
        var channel = new EmbeddedChannel();
        var iov = new IovArray(2);
        var batch = new ZeroCopyBatch();
        var pending = new PendingZeroCopyWrites();
        long id = pending.NextUserData();
        var write = pending.Register(id);
        try
        {
            var outbound = channel.OutboundBuffer();
            ByteBuf buffer = Unpooled.DirectBuffer(8).WriteLong(1);
            _ = outbound.AddMessage(buffer, 8, TestContext.Current.CancellationToken);
            _ = outbound.AddMessage(buffer.Retain(), 8, TestContext.Current.CancellationToken);
            outbound.AddFlush();
            outbound.ForEachFlushedMessage(batch.Scan(8, iov));
            Assert.True(batch.ScannedLarge());
            Assert.True(batch.AllocateMerged(UnpooledByteBufAllocator.Default));
            batch.Collect(outbound, iov, 0);
            Assert.Equal(2, iov.Count());

            if (shutdown)
            {
                var retained = batch.Retain();
                await channel.CloseAsync(TestContext.Current.CancellationToken);
                write.Add(Assert.Single(retained));
            }
            else
            {
                batch.TransferTo(write);
                await channel.CloseAsync(TestContext.Current.CancellationToken);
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
