/*
 * Copyright 2025 The Netty Project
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
using System.Collections.Generic;
using System.Numerics;
using Netty.NET.Common.Internal;

namespace Netty.NET.Transport.Channels.Uring;

public sealed class IoUringIoHandlerConfig
{
    private int _ringSize = IoUring.DEFAULT_RING_SIZE;
    private int _cqSize = IoUring.DEFAULT_CQ_SIZE;
    private int _maxBoundedWorker;
    private int _maxUnboundedWorker;
    private HashSet<IoUringBufferRingConfig> _bufferRingConfigs;
    private bool _singleIssuer = true;

    public int GetRingSize()
    {
        return _ringSize;
    }

    public int GetCqSize()
    {
        return _cqSize;
    }

    public int GetMaxBoundedWorker()
    {
        return _maxBoundedWorker;
    }

    public int GetMaxUnboundedWorker()
    {
        return _maxUnboundedWorker;
    }

    public IoUringIoHandlerConfig SetRingSize(int ringSize)
    {
        _ringSize = ObjectUtil.CheckPositive(ringSize, nameof(ringSize));
        return this;
    }

    public IoUringIoHandlerConfig SetCqSize(int cqSize)
    {
        ObjectUtil.CheckPositive(cqSize, nameof(cqSize));
        _cqSize = CheckCqSize(cqSize);
        return this;
    }

    public IoUringIoHandlerConfig SetMaxBoundedWorker(int maxBoundedWorker)
    {
        _maxBoundedWorker = ObjectUtil.CheckPositiveOrZero(maxBoundedWorker, nameof(maxBoundedWorker));
        return this;
    }

    public IoUringIoHandlerConfig SetMaxUnboundedWorker(int maxUnboundedWorker)
    {
        _maxUnboundedWorker = ObjectUtil.CheckPositiveOrZero(maxUnboundedWorker, nameof(maxUnboundedWorker));
        return this;
    }

    private int CheckCqSize(int cqSize)
    {
        if (cqSize < _ringSize)
        {
            throw new ArgumentException("cqSize must be greater than or equal to ringSize");
        }

        if (!BitOperations.IsPow2(cqSize))
        {
            throw new ArgumentException(FormattableString.Invariant($"cqSize: {cqSize} (expected: power of 2)"));
        }

        return cqSize;
    }

    public IoUringIoHandlerConfig SetBufferRingConfig(params IoUringBufferRingConfig[] ringConfig)
    {
        var configSet = new HashSet<IoUringBufferRingConfig>(ringConfig.Length);
        foreach (var config in ringConfig)
        {
            if (!configSet.Add(config))
            {
                throw new ArgumentException("Duplicated buffer group id: " + config.BufferGroupId());
            }
        }

        _bufferRingConfigs = configSet;
        return this;
    }

    public IoUringIoHandlerConfig SetSingleIssuer(bool singleIssuer)
    {
        _singleIssuer = singleIssuer;
        return this;
    }

    public List<IoUringBufferRingConfig> GetBufferRingConfigs()
    {
        return new List<IoUringBufferRingConfig>(_bufferRingConfigs);
    }

    internal bool NeedRegisterIowqMaxWorker()
    {
        return _maxBoundedWorker > 0 || _maxUnboundedWorker > 0;
    }

    internal bool NeedSetupCqeSize()
    {
        return _cqSize != IoUring.DISABLE_SETUP_CQ_SIZE;
    }

    internal HashSet<IoUringBufferRingConfig> GetInternBufferRingConfigs()
    {
        return _bufferRingConfigs;
    }

    internal bool SingleIssuer()
    {
        return _singleIssuer;
    }

    internal IoUringIoHandlerConfig VerifyAndClone()
    {
        IoUring.EnsureAvailability();
        if (NeedSetupCqeSize())
        {
            if (!IoUring.IsSetupCqeSizeSupported())
            {
                throw new NotSupportedException("IORING_SETUP_CQSIZE is not supported");
            }

            CheckCqSize(GetCqSize());
        }

        if (_bufferRingConfigs is { Count: > 0 } && !IoUring.IsRegisterBufferRingSupported())
        {
            throw new NotSupportedException("IORING_REGISTER_PBUF_RING is not supported");
        }

        var copy = (IoUringIoHandlerConfig)MemberwiseClone();
        if (_bufferRingConfigs != null)
        {
            copy._bufferRingConfigs = new HashSet<IoUringBufferRingConfig>(_bufferRingConfigs);
        }

        return copy;
    }
}
