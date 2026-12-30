/*
 * Copyright 2018 The Netty Project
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

using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class DefaultOpenSslKeyMaterial : AbstractReferenceCounted, IOpenSslKeyMaterial
{
    private static readonly ResourceLeakDetector<DefaultOpenSslKeyMaterial> LeakDetector =
        ResourceLeakDetectorFactory.Instance().NewResourceLeakDetector<DefaultOpenSslKeyMaterial>(typeof(DefaultOpenSslKeyMaterial));

    private readonly IResourceLeakTracker<DefaultOpenSslKeyMaterial> leak;
    private readonly X509Certificate2[] certificates;
    private SSL.X509Chain chain;
    private SSL.PrivateKey privateKey;

    internal DefaultOpenSslKeyMaterial(SSL.X509Chain chain, SSL.PrivateKey privateKey, X509Certificate2[] certificates)
    {
        this.chain = chain;
        this.privateKey = privateKey;
        this.certificates = certificates;
        leak = LeakDetector.Track(this);
    }

    public X509Certificate2[] CertificateChain()
    {
        return (X509Certificate2[])certificates.Clone();
    }

    public SSL.X509Chain CertificateChainAddress()
    {
        if (RefCnt() <= 0)
        {
            throw new IllegalReferenceCountException();
        }

        return chain;
    }

    public SSL.PrivateKey PrivateKeyAddress()
    {
        if (RefCnt() <= 0)
        {
            throw new IllegalReferenceCountException();
        }

        return privateKey;
    }

    protected override void Deallocate()
    {
        SSL.FreeX509Chain(chain);
        chain = null;
        SSL.FreePrivateKey(privateKey);
        privateKey = null;
        leak?.Close(this);
    }

    public override IReferenceCounted Retain()
    {
        leak?.Record();
        return base.Retain();
    }

    public override IReferenceCounted Retain(int increment)
    {
        leak?.Record();
        return base.Retain(increment);
    }

    public override bool Release()
    {
        leak?.Record();
        return base.Release();
    }

    public override bool Release(int decrement)
    {
        leak?.Record();
        return base.Release(decrement);
    }

    public override IReferenceCounted Touch(object hint)
    {
        leak?.Record(hint);
        return this;
    }
}
