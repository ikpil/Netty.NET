/*
 * Copyright 2013 The Netty Project
 *
 * The Netty Project licenses this file to you under the Apache License,
 * version 2.0 (the "License"); you may not use this file except in compliance
 * with the License. You may obtain a copy of the License at:
 *
 *   https://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 */

using Netty.NET.Transport.Channels.Udt.Nio;

namespace Netty.NET.Transport.Tests.Udt;

public sealed class NioUdtProviderTest : AbstractUdtTest
{
    [Fact]
    public void ProvideFactory()
    {
        AssumeConditions();
        var byteAcceptor = (NioUdtByteAcceptorChannel)Track(NioUdtProvider.BYTE_ACCEPTOR.NewChannel());
        var byteConnector = (NioUdtByteConnectorChannel)Track(NioUdtProvider.BYTE_CONNECTOR.NewChannel());
        var byteRendezvous = (NioUdtByteRendezvousChannel)Track(NioUdtProvider.BYTE_RENDEZVOUS.NewChannel());
        var messageAcceptor = (NioUdtMessageAcceptorChannel)Track(NioUdtProvider.MESSAGE_ACCEPTOR.NewChannel());
        var messageConnector = (NioUdtMessageConnectorChannel)Track(NioUdtProvider.MESSAGE_CONNECTOR.NewChannel());
        var messageRendezvous = (NioUdtMessageRendezvousChannel)Track(NioUdtProvider.MESSAGE_RENDEZVOUS.NewChannel());

        Assert.NotNull(byteAcceptor);
        Assert.NotNull(byteConnector);
        Assert.NotNull(byteRendezvous);
        Assert.NotNull(messageAcceptor);
        Assert.NotNull(messageConnector);
        Assert.NotNull(messageRendezvous);

        Assert.NotNull(NioUdtProvider.ChannelUdt(byteAcceptor));
        Assert.NotNull(NioUdtProvider.ChannelUdt(byteConnector));
        Assert.NotNull(NioUdtProvider.ChannelUdt(byteRendezvous));
        Assert.NotNull(NioUdtProvider.ChannelUdt(messageAcceptor));
        Assert.NotNull(NioUdtProvider.ChannelUdt(messageConnector));
        Assert.NotNull(NioUdtProvider.ChannelUdt(messageRendezvous));

        Assert.IsAssignableFrom<IUdtServerChannel>(Track(NioUdtProvider.BYTE_ACCEPTOR.NewChannel()));
        Assert.IsAssignableFrom<IUdtServerChannel>(Track(NioUdtProvider.MESSAGE_ACCEPTOR.NewChannel()));
    }
}
