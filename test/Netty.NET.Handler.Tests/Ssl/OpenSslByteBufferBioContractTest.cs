using System;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslByteBufferBioContractTest
{
    [Fact]
    public void PartialFlushPreservesQueueAcrossWrapAround()
    {
        var bio = new ByteBufferBio();
        bio.Allocate(5);
        Assert.Equal(4, bio.WriteToByteBuffer([1, 2, 3, 4]));

        byte[] output = new byte[8];
        SSL.BioSetByteBuffer(bio, output, 3, true);
        Assert.Equal(3, SSL.BioFlushByteBuffer(bio));
        Assert.Equal(1, SSL.BioLengthNonApplication(bio));
        SSL.BioClearByteBuffer(bio);

        Assert.Equal(4, bio.WriteToByteBuffer([5, 6, 7, 8, 9]));
        Assert.Equal(-1, bio.WriteToByteBuffer([9]));
        Assert.Equal(0, SSL.BioFlushByteBuffer(bio));

        SSL.BioSetByteBuffer(bio, output.AsMemory(3), 5, true);
        Assert.Equal(5, SSL.BioFlushByteBuffer(bio));
        Assert.Equal(0, SSL.BioLengthNonApplication(bio));
        Assert.Equal(0, SSL.BioLengthByteBuffer(bio));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, output);
    }

    [Fact]
    public void QueuedBytesPrecedeDirectWritesAndDoNotCountAsInput()
    {
        var bio = new ByteBufferBio();
        bio.Allocate(4);
        Assert.Equal(3, bio.WriteToByteBuffer([1, 2, 3]));

        byte[] output = new byte[5];
        SSL.BioSetByteBuffer(bio, output, 2, true);
        Assert.Equal(-1, bio.WriteToByteBuffer([4, 5, 6]));
        Assert.Equal(1, SSL.BioLengthNonApplication(bio));

        SSL.BioSetByteBuffer(bio, output.AsMemory(2), 3, true);
        Assert.Equal(2, bio.WriteToByteBuffer([4, 5, 6]));
        Assert.Equal(0, SSL.BioLengthNonApplication(bio));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, output);
    }

    [Fact]
    public void ReadConsumesOnlyTheSelectedRange()
    {
        var bio = new ByteBufferBio();
        bio.Allocate(4);
        byte[] input = [0, 1, 2, 3, 4];
        byte[] output = new byte[4];

        SSL.BioSetByteBuffer(bio, input.AsMemory(1), 3, false);
        Assert.Equal(1, bio.WriteToByteBuffer([5]));
        Assert.Equal(0, SSL.BioFlushByteBuffer(bio));
        Assert.Equal(2, bio.ReadFromByteBuffer(output.AsSpan(0, 2)));
        Assert.Equal(1, SSL.BioLengthByteBuffer(bio));
        Assert.Equal(1, bio.ReadFromByteBuffer(output.AsSpan(2)));
        Assert.Equal(-1, bio.ReadFromByteBuffer(output));
        Assert.Equal(new byte[] { 1, 2, 3, 0 }, output);

        SSL.BioClearByteBuffer(bio);
        Assert.Equal(0, SSL.BioLengthByteBuffer(bio));
        Assert.Equal(1, SSL.BioLengthNonApplication(bio));
        SSL.BioSetByteBuffer(bio, output, output.Length, true);
        Assert.Equal(-1, bio.ReadFromByteBuffer(input));
        Assert.Equal(0, bio.WriteToByteBuffer([]));
        Assert.Equal(0, bio.ReadFromByteBuffer([]));
    }

    [Fact]
    public void BufferArgumentsFollowNativeNullAndLengthChecks()
    {
        var bio = new ByteBufferBio();
        bio.Allocate(1);
        SSL.BioClearByteBuffer(null);
        Assert.Equal(0, SSL.BioFlushByteBuffer(null));
        Assert.Throws<ArgumentNullException>(() => SSL.BioLengthByteBuffer(null));
        Assert.Throws<ArgumentNullException>(() => SSL.BioLengthNonApplication(null));
        Assert.Throws<ArgumentNullException>(() => SSL.BioSetByteBuffer(null, default, -1, false));
        Assert.Throws<ArgumentNullException>(() => SSL.BioSetByteBuffer(bio, default, -1, false));
        Assert.Throws<ArgumentException>(() => SSL.BioSetByteBuffer(bio, new byte[1], -1, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => SSL.BioSetByteBuffer(bio, new byte[1], 2, false));
        SSL.BioSetByteBuffer(bio, new byte[1], 0, false);
        Assert.Equal(-1, bio.ReadFromByteBuffer(new byte[1]));
    }
}
