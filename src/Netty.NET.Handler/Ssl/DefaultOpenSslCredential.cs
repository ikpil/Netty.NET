/*
 * Copyright 2026 The Netty Project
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

using Netty.NET.Common;
using Netty.NET.Handler.Ssl.Tcnative;

namespace Netty.NET.Handler.Ssl;

internal sealed class DefaultOpenSslCredential : AbstractReferenceCounted, IOpenSslCredentialPointer
{
    private static readonly ResourceLeakDetector<DefaultOpenSslCredential> LeakDetector =
        ResourceLeakDetectorFactory.Instance().NewResourceLeakDetector<DefaultOpenSslCredential>(typeof(DefaultOpenSslCredential));

    private readonly IResourceLeakTracker<DefaultOpenSslCredential> _leak;
    private readonly IOpenSslCredential.CredentialType _type;
    private SSLCredential _credential;

    internal DefaultOpenSslCredential(SSLCredential credential, IOpenSslCredential.CredentialType type)
    {
        _credential = credential;
        _type = type;
        _leak = LeakDetector.Track(this);
    }

    public SSLCredential CredentialAddress()
    {
        if (RefCnt() <= 0)
        {
            throw new IllegalReferenceCountException();
        }

        return _credential;
    }

    public IOpenSslCredential.CredentialType Type()
    {
        return _type;
    }

    protected override void Deallocate()
    {
        try
        {
            SSLCredential.Free(_credential);
        }
        finally
        {
            _credential = null;
            _leak?.Close(this);
        }
    }

    public override IOpenSslCredential Retain()
    {
        _leak?.Record();
        base.Retain();
        return this;
    }

    public override IOpenSslCredential Retain(int increment)
    {
        _leak?.Record();
        base.Retain(increment);
        return this;
    }

    public override IOpenSslCredential Touch()
    {
        _leak?.Record();
        base.Touch();
        return this;
    }

    public override IOpenSslCredential Touch(object hint)
    {
        _leak?.Record(hint);
        return this;
    }

    public override bool Release()
    {
        _leak?.Record();
        return base.Release();
    }

    public override bool Release(int decrement)
    {
        _leak?.Record();
        return base.Release(decrement);
    }
}
