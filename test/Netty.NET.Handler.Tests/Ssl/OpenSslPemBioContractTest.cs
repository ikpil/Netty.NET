using System;
using Netty.NET.Buffer;
using Netty.NET.Handler.Ssl;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslPemBioContractTest
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ToBioPreservesCallerOwnership(bool direct, bool sensitive)
    {
        Assert.SkipUnless(LibCrypto.IsLoaded(), "OpenSSL 3 libcrypto is unavailable.");

        var allocator = new ObservingAllocator();
        ByteBuf content = direct ? Unpooled.DirectBuffer(4) : Unpooled.Buffer(4);
        content.WriteBytes(new byte[] { 99, 1, 2, 3 }).ReaderIndex(1);
        IPemEncoded pem = sensitive ? PemPrivateKey.ValueOf(content) : PemX509Certificate.ValueOf(content);
        IntPtr bio = IntPtr.Zero;
        try
        {
            bio = sensitive
                ? ReferenceCountedOpenSslContext.ToBIO(allocator, (object)pem)
                : ReferenceCountedOpenSslContext.ToBIO(allocator, new object[] { pem });

            Assert.Equal(1, pem.RefCnt());
            Assert.Equal(1, content.RefCnt());
            Assert.Equal(1, content.ReaderIndex());
            OpenSslNativeContractTest.AssertBioContent(bio, [1, 2, 3]);

            if (direct)
            {
                Assert.Null(allocator.Copy);
            }
            else
            {
                Assert.Equal(1, allocator.Copy.RefCnt());
                byte[] expected = sensitive ? [0, 0, 0] : [1, 2, 3];
                Assert.Equal(expected, allocator.Copy.ReadableMemory.ToArray());
            }
        }
        finally
        {
            ReferenceCountedOpenSslContext.FreeBio(bio);
            allocator.Copy?.Release();
            Assert.True(pem.Release());
        }
    }

    [Fact]
    public void ToBioReleasesPemWhenAllocationFails()
    {
        var pem = new PemValue(Unpooled.WrappedBuffer(new byte[] { 1 }), true);
        var allocator = new ObservingAllocator { FailAllocation = true };

        Assert.Throws<InvalidOperationException>(() => ReferenceCountedOpenSslContext.ToBIO(allocator, pem));
        Assert.Equal(0, pem.RefCnt());
    }

    [Fact]
    public void NullKeyAndChainHaveNoBio()
    {
        var allocator = UnpooledByteBufAllocator.Default;
        Assert.Equal(IntPtr.Zero, ReferenceCountedOpenSslContext.ToBIO(allocator, (object)null));
        Assert.Equal(IntPtr.Zero, ReferenceCountedOpenSslContext.ToBIO(allocator, (object[])null));
        Assert.Throws<ArgumentException>(() => ReferenceCountedOpenSslContext.ToBIO(allocator, Array.Empty<object>()));
    }

    private sealed class ObservingAllocator : AbstractByteBufAllocator
    {
        internal ByteBuf Copy { get; private set; }

        internal bool FailAllocation { get; init; }

        public override bool IsDirectBufferPooled()
        {
            return false;
        }

        protected override ByteBuf NewHeapBuffer(int initialCapacity, int maxCapacity)
        {
            throw new NotSupportedException();
        }

        protected override ByteBuf NewDirectBuffer(int initialCapacity, int maxCapacity)
        {
            if (FailAllocation)
            {
                throw new InvalidOperationException();
            }

            Copy = Unpooled.DirectBuffer(initialCapacity, maxCapacity);
            return Copy.Retain();
        }
    }
}
