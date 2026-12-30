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
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Handler.Ssl.Tcnative;
using static Netty.NET.Handler.Ssl.ReferenceCountedOpenSslContext;

namespace Netty.NET.Handler.Ssl;

internal class OpenSslKeyMaterialProvider
{
    private static readonly MaterialCache SentinelDestroyed = new MaterialCache(null, null, null);
    private readonly IX509KeyManager keyManager;
    private readonly string password;
    private MaterialCache cache;

    internal OpenSslKeyMaterialProvider(IX509KeyManager keyManager, string password)
    {
        this.keyManager = keyManager;
        this.password = password;
    }

    internal static void ValidateKeyMaterialSupported(X509Certificate2[] keyCertChain, object key,
        string keyPassword, bool allowSignatureFallback)
    {
        ValidateSupported(keyCertChain);
        ValidateSupported(key, keyPassword, allowSignatureFallback);
    }

    private static void ValidateSupported(X509Certificate2[] certificates)
    {
        if (certificates == null || certificates.Length == 0)
        {
            return;
        }

        IntPtr bio = IntPtr.Zero;
        SSL.X509Chain chain = null;
        try
        {
            bio = ToBIO(UnpooledByteBufAllocator.Default, certificates);
            chain = SSL.ParseX509Chain(bio);
        }
        catch (Exception e)
        {
            throw new AuthenticationException("Certificate type not supported", e);
        }
        finally
        {
            SSL.FreeBIO(bio);
            SSL.FreeX509Chain(chain);
        }
    }

    private static void ValidateSupported(object key, string password, bool allowSignatureFallback)
    {
        if (key == null || (key is OpenSslPrivateKey && allowSignatureFallback))
        {
            return;
        }

        IntPtr bio = IntPtr.Zero;
        SSL.PrivateKey privateKey = null;
        try
        {
            bio = ToBIO(UnpooledByteBufAllocator.Default, key);
            privateKey = SSL.ParsePrivateKey(bio, password);
        }
        catch (Exception e)
        {
            throw new AuthenticationException("PrivateKey type not supported " + key.GetType().Name, e);
        }
        finally
        {
            SSL.FreeBIO(bio);
            SSL.FreePrivateKey(privateKey);
        }
    }

    internal IX509KeyManager KeyManager()
    {
        return keyManager;
    }

    internal virtual IOpenSslKeyMaterial ChooseKeyMaterial(IByteBufAllocator allocator, string alias)
    {
        X509Certificate2[] certificates = keyManager.GetCertificateChain(alias);
        if (certificates == null || certificates.Length == 0)
        {
            return null;
        }

        object key = keyManager.GetPrivateKey(alias);
        MaterialCache current = Volatile.Read(ref cache);
        if (current != null && current != SentinelDestroyed && current.Retain())
        {
            if (current.SameInstances(key, certificates))
            {
                return current.Material;
            }

            current.Material.Release();
        }

        IOpenSslKeyMaterial material = CreateKeyMaterial(allocator, certificates, key);
        current = new MaterialCache(key, certificates, material);
        current.Retain();
        MaterialCache previous = Interlocked.Exchange(ref cache, current);
        if (previous == SentinelDestroyed)
        {
            DestroyCache();
        }
        else
        {
            previous?.Material.Release();
        }

        return material;
    }

    private IOpenSslKeyMaterial CreateKeyMaterial(IByteBufAllocator allocator, X509Certificate2[] certificates, object key)
    {
        IPemEncoded encoded = PemX509Certificate.ToPEM(allocator, true, certificates);
        IntPtr chainBio = IntPtr.Zero;
        IntPtr keyBio = IntPtr.Zero;
        SSL.X509Chain chain = null;
        SSL.PrivateKey privateKey = null;
        try
        {
            chainBio = ToBIO(allocator, (IPemEncoded)encoded.Retain());
            chain = SSL.ParseX509Chain(chainBio);
            IOpenSslKeyMaterial material;
            if (key is OpenSslPrivateKey nativeKey)
            {
                material = nativeKey.NewKeyMaterial(chain, certificates);
            }
            else
            {
                keyBio = ToBIO(allocator, key);
                privateKey = key == null ? null : SSL.ParsePrivateKey(keyBio, password);
                material = new DefaultOpenSslKeyMaterial(chain, privateKey, certificates);
            }

            chain = null;
            privateKey = null;
            return material;
        }
        finally
        {
            SSL.FreeBIO(chainBio);
            SSL.FreeBIO(keyBio);
            SSL.FreeX509Chain(chain);
            SSL.FreePrivateKey(privateKey);
            encoded.Release();
        }
    }

    internal virtual void Destroy()
    {
        DestroyCache();
    }

    private void DestroyCache()
    {
        MaterialCache previous;
        while ((previous = Interlocked.Exchange(ref cache, SentinelDestroyed)) != SentinelDestroyed)
        {
            previous?.Material.Release();
        }
    }

    private sealed class MaterialCache
    {
        private readonly object key;
        private readonly X509Certificate2[] certificates;
        internal readonly IOpenSslKeyMaterial Material;

        internal MaterialCache(object key, X509Certificate2[] certificates, IOpenSslKeyMaterial material)
        {
            this.key = key;
            this.certificates = certificates;
            Material = material;
        }

        internal bool SameInstances(object otherKey, X509Certificate2[] other)
        {
            if (!ReferenceEquals(key, otherKey) || certificates.Length != other.Length)
            {
                return false;
            }

            for (int i = 0; i < other.Length; i++)
            {
                if (!ReferenceEquals(certificates[i], other[i]))
                {
                    return false;
                }
            }

            return true;
        }

        internal bool Retain()
        {
            if (Material.RefCnt() != 0)
            {
                try
                {
                    Material.Retain();
                    return true;
                }
                catch (IllegalReferenceCountException)
                {
                    // The cache entry was released concurrently.
                }
            }

            return false;
        }
    }
}
