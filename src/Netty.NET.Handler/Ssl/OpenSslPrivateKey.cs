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

using System;
using System.Security.Cryptography.X509Certificates;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class OpenSslPrivateKey : AbstractReferenceCounted
{
    private SSL.PrivateKey privateKey;

    internal OpenSslPrivateKey(SSL.PrivateKey privateKey)
    {
        this.privateKey = privateKey;
    }

    internal SSL.PrivateKey PrivateKeyAddress()
    {
        if (RefCnt() <= 0)
        {
            throw new IllegalReferenceCountException();
        }

        return privateKey;
    }

    protected override void Deallocate()
    {
        SSL.FreePrivateKey(privateKey);
        privateKey = null;
    }

    public override IReferenceCounted Touch(object hint)
    {
        return this;
    }

    internal void Destroy()
    {
        Release(RefCnt());
    }

    internal bool IsDestroyed()
    {
        return RefCnt() == 0;
    }

    internal IOpenSslKeyMaterial NewKeyMaterial(SSL.X509Chain chain, X509Certificate2[] certificates)
    {
        return new OpenSslPrivateKeyMaterial(this, chain, certificates);
    }

    internal sealed class OpenSslPrivateKeyMaterial : AbstractReferenceCounted, IOpenSslKeyMaterial
    {
        private readonly OpenSslPrivateKey owner;
        private readonly X509Certificate2[] certificates;
        internal SSL.X509Chain certificateChain;

        internal OpenSslPrivateKeyMaterial(OpenSslPrivateKey owner, SSL.X509Chain chain, X509Certificate2[] certificates)
        {
            this.owner = owner;
            certificateChain = chain;
            this.certificates = certificates ?? Array.Empty<X509Certificate2>();
            owner.Retain();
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

            return certificateChain;
        }

        public SSL.PrivateKey PrivateKeyAddress()
        {
            if (RefCnt() <= 0)
            {
                throw new IllegalReferenceCountException();
            }

            return owner.PrivateKeyAddress();
        }

        public override IReferenceCounted Touch(object hint)
        {
            owner.Touch(hint);
            return this;
        }

        protected override void Deallocate()
        {
            SSL.FreeX509Chain(certificateChain);
            certificateChain = null;
            owner.Release();
        }
    }
}
