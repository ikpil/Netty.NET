// Test fixture adapted from org.apache.mina.filter.codec.ProtocolCodecFilter of Apache MINA 2.2.3.
// https://github.com/apache/mina/blob/2.2.3/mina-core/src/main/java/org/apache/mina/filter/codec/ProtocolCodecFilter.java

using System;
using System.Collections.Generic;

namespace Netty.NET.Resolver.Dns.Tests.ApacheDs;

/**
 * An {@link IoFilter} which translates binary or protocol specific data into
 * message objects and vice versa using {@link ProtocolCodecFactory},
 * {@link ProtocolEncoder}, or {@link ProtocolDecoder}.
 */
public class ProtocolCodecFilter : IIoFilter
{
    /** The factory responsible for creating the encoder and decoder */
    private readonly IProtocolCodecFactory factory;

    /**
     * Creates a new instance of ProtocolCodecFilter, associating a factory
     * for the creation of the encoder and decoder.
     *
     * @param factory The associated factory
     */
    public ProtocolCodecFilter(IProtocolCodecFactory factory)
    {
        if (factory == null)
        {
            throw new ArgumentNullException(nameof(factory), "factory");
        }

        this.factory = factory;
    }

    public virtual void MessageReceived(IIoFilter.INextFilter nextFilter, IIoSession session, object message)
    {
        if (!(message is IoBuffer))
        {
            nextFilter.MessageReceived(session, message);
            return;
        }

        IoBuffer @in = (IoBuffer)message;
        IProtocolDecoder decoder = factory.GetDecoder(session);
        ProtocolDecoderOutputImpl decoderOut = new ProtocolDecoderOutputImpl();

        // Loop until we don't have anymore byte in the buffer,
        // or until the decoder throws an unrecoverable exception or
        // can't decoder a message, because there are not enough
        // data in the buffer
        while (@in.HasRemaining())
        {
            try
            {
                // Call the decoder with the read bytes
                decoder.Decode(session, @in, decoderOut);
                // Finish decoding if no exception was thrown.
                decoderOut.Flush(nextFilter, session);
            }
            catch (Exception e)
            {
                // Fire the exceptionCaught event.
                decoderOut.Flush(nextFilter, session);
                nextFilter.ExceptionCaught(session, e);
                break;
            }
        }
    }

    public virtual void FilterWrite(IIoFilter.INextFilter nextFilter, IIoSession session, object message)
    {
        // Bypass the encoding if the message is contained in a IoBuffer,
        // as it has already been encoded before
        if (message is IoBuffer)
        {
            nextFilter.FilterWrite(session, message);
            return;
        }

        // Get the encoder in the session
        IProtocolEncoder encoder = factory.GetEncoder(session);
        ProtocolEncoderOutputImpl encoderOut = new ProtocolEncoderOutputImpl();

        if (encoder == null)
        {
            throw new InvalidOperationException("The encoder is null for the session " + session);
        }

        // Now we can try to encode the response
        encoder.Encode(session, message, encoderOut);

        Queue<object> queue = encoderOut.messageQueue;

        if (queue.Count == 0)
        {
            // Write empty message to ensure that messageSent is fired later
            nextFilter.FilterWrite(session, IoBuffer.Allocate(0));
        }
        else
        {
            // Write all the encoded messages now
            while (queue.TryDequeue(out object encodedMessage))
            {
                nextFilter.FilterWrite(session, encodedMessage);
            }
        }
    }

    private sealed class ProtocolDecoderOutputImpl : IProtocolDecoderOutput
    {
        private readonly Queue<object> messageQueue = new Queue<object>();

        public void Write(object message)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message), "message");
            }

            messageQueue.Enqueue(message);
        }

        public void Flush(IIoFilter.INextFilter nextFilter, IIoSession session)
        {
            while (messageQueue.TryDequeue(out object decodedMessage))
            {
                nextFilter.MessageReceived(session, decodedMessage);
            }
        }
    }

    private sealed class ProtocolEncoderOutputImpl : IProtocolEncoderOutput
    {
        internal readonly Queue<object> messageQueue = new Queue<object>();

        public void Write(object encodedMessage)
        {
            if (encodedMessage == null)
            {
                throw new ArgumentNullException(nameof(encodedMessage), "encodedMessage");
            }

            messageQueue.Enqueue(encodedMessage);
        }
    }
}
