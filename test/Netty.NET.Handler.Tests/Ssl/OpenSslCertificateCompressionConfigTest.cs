using System;
using Netty.NET.Handler.Ssl;
using static Netty.NET.Handler.Ssl.OpenSslCertificateCompressionConfig;

namespace Netty.NET.Handler.Tests.Ssl;

public class OpenSslCertificateCompressionConfigTest
{
    [Fact]
    public void BuildPreservesRegistrationOrderAndEarlierConfigurations()
    {
        var builder = OpenSslCertificateCompressionConfig.NewBuilder();
        var empty = builder.Build();
        var zlib = ZlibCertificateCompressionAlgorithm.INSTANCE;
        var first = builder.AddAlgorithm(zlib, AlgorithmMode.Decompress).Build();

        // Duplicate IDs are checked during native registration, after Build().
        var all = builder.AddAlgorithm(zlib, AlgorithmMode.Compress)
            .AddAlgorithm(zlib, AlgorithmMode.Both)
            .Build();

        Assert.Empty(empty);
        Assert.Equal(AlgorithmMode.Decompress, Assert.Single(first).Mode());
        Assert.Collection(all,
            entry =>
            {
                Assert.Same(zlib, entry.Algorithm());
                Assert.Equal(AlgorithmMode.Decompress, entry.Mode());
            },
            entry => Assert.Equal(AlgorithmMode.Compress, entry.Mode()),
            entry => Assert.Equal(AlgorithmMode.Both, entry.Mode()));
    }

    [Fact]
    public void RejectsNullAlgorithm()
    {
        var builder = OpenSslCertificateCompressionConfig.NewBuilder();
        Assert.Throws<ArgumentNullException>(() => builder.AddAlgorithm(null, AlgorithmMode.Both));
        Assert.Empty(builder.Build());
    }
}
