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

using System;
using Netty.NET.Buffer;
using Netty.NET.Common;
using Netty.NET.Common.Internal;
using Netty.NET.Handler.Codec;

namespace Netty.NET.Handler.Codec.Memcache;

/**
 * The {@link MemcacheContent} which signals the end of the content batch.
 * <p/>
 * Note that by design, even when no content is emitted by the protocol, an
 * empty {@link LastMemcacheContent} is issued to make the upstream parsing
 * easier.
 */
[UnstableApi]
public interface ILastMemcacheContent : IMemcacheContent
{

    public static readonly ILastMemcacheContent EMPTY_LAST_CONTENT = new EmptyLastMemcacheContent();

    private sealed class EmptyLastMemcacheContent : ILastMemcacheContent
    {
        public ILastMemcacheContent Copy()
        {
            return EMPTY_LAST_CONTENT;
        }

        public ILastMemcacheContent Duplicate()
        {
            return this;
        }

        public ILastMemcacheContent RetainedDuplicate()
        {
            return this;
        }

        public ILastMemcacheContent Replace(ByteBuf content)
        {
            return new DefaultLastMemcacheContent(content);
        }

        public ILastMemcacheContent Retain(int increment)
        {
            return this;
        }

        public ILastMemcacheContent Retain()
        {
            return this;
        }

        public ILastMemcacheContent Touch()
        {
            return this;
        }

        public ILastMemcacheContent Touch(object hint)
        {
            return this;
        }

        public ByteBuf Content()
        {
            return Unpooled.EmptyBuffer;
        }

        public DecoderResult DecoderResult()
        {
            return global::Netty.NET.Handler.Codec.DecoderResult.SUCCESS;
        }

        public void SetDecoderResult(DecoderResult result)
        {
            throw new NotSupportedException("read only");
        }

        public int RefCnt()
        {
            return 1;
        }

        public bool Release()
        {
            return false;
        }

        public bool Release(int decrement)
        {
            return false;
        }

        IByteBufHolder IByteBufHolder.Copy()
        {
            return Copy();
        }

        IByteBufHolder IByteBufHolder.Duplicate()
        {
            return Duplicate();
        }

        IByteBufHolder IByteBufHolder.RetainedDuplicate()
        {
            return RetainedDuplicate();
        }

        IByteBufHolder IByteBufHolder.Replace(ByteBuf content)
        {
            return Replace(content);
        }

        IByteBufHolder IByteBufHolder.Retain()
        {
            return Retain();
        }

        IByteBufHolder IByteBufHolder.Retain(int increment)
        {
            return Retain(increment);
        }

        IByteBufHolder IByteBufHolder.Touch()
        {
            return Touch();
        }

        IByteBufHolder IByteBufHolder.Touch(object hint)
        {
            return Touch(hint);
        }

        IReferenceCounted IReferenceCounted.Retain()
        {
            return Retain();
        }

        IReferenceCounted IReferenceCounted.Retain(int increment)
        {
            return Retain(increment);
        }

        IReferenceCounted IReferenceCounted.Touch()
        {
            return Touch();
        }

        IReferenceCounted IReferenceCounted.Touch(object hint)
        {
            return Touch(hint);
        }
    }
}
