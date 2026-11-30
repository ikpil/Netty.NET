/*
 * Copyright 2012 The Netty Project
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
using System.Globalization;
using System.IO;
using System.Text;
using Netty.NET.Buffer;
using Netty.NET.Common.Internal;
using Netty.NET.Common.Internal.Logging;
using IOStream = System.IO.Stream;

namespace Netty.NET.Handler.Codec.Http.Multipart;

/**
 * Abstract Disk HttpData implementation
 */
// Use the stream overload for buffer copies. Accessing SafeFileHandle can flush the stream and disrupt its position.
// Keep the Java string hash for file names because .NET string hashes can vary across processes.
public abstract class AbstractDiskHttpData : AbstractHttpData
{

    private static readonly IInternalLogger logger = InternalLoggerFactory.GetInstance(typeof(AbstractDiskHttpData));

    private FileInfo file;
    private bool isRenamed;
    private FileStream fileChannel;

    protected AbstractDiskHttpData(string name, Encoding charset, long size) : base(name, charset, size)
    {
    }

    /**
     *
     * @return the real DiskFilename (basename)
     */
    protected abstract string GetDiskFilename();

    /**
     *
     * @return the default prefix
     */
    protected abstract string GetPrefix();

    /**
     *
     * @return the default base Directory
     */
    protected internal abstract string GetBaseDirectory();

    /**
     *
     * @return the default postfix
     */
    protected abstract string GetPostfix();

    /**
     *
     * @return True if the file should be deleted on Exit by default
     */
    protected internal abstract bool DeleteOnExit();

    /**
     * @return a new Temp File from getDiskFilename(), default prefix, postfix and baseDirectory
     */
    private FileInfo TempFile()
    {
        string newpostfix;
        string diskFilename = GetDiskFilename();
        if (diskFilename != null)
        {
            newpostfix = '_' + JavaHashCode(diskFilename).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            newpostfix = GetPostfix();
        }

        FileInfo tmpFile;

        if (GetBaseDirectory() == null)
        {
            // create a temporary file
            tmpFile = PlatformDependent.CreateTempFile(GetPrefix(), newpostfix, null);
        }
        else
        {
            tmpFile = PlatformDependent.CreateTempFile(GetPrefix(), newpostfix, new DirectoryInfo(
                    GetBaseDirectory()));
        }

        if (DeleteOnExit())
        {
            // See https://github.com/netty/netty/issues/10351
            DeleteFileOnExitHook.Add(tmpFile.FullName);
        }

        return tmpFile;
    }

    public override void SetContent(ByteBuf buffer)
    {
        ObjectUtil.CheckNotNull(buffer, "buffer");

        try
        {
            size = buffer.ReadableBytes();
            CheckSize(size);
            if (definedSize > 0 && definedSize < size)
            {
                throw new IOException("Out of size: " + size + " > " + definedSize);
            }

            if (file == null)
            {
                file = TempFile();
            }

            if (buffer.ReadableBytes() == 0)
            {
                // empty file
                if (!CreateNewFile(file))
                {
                    if (FileLength(file) == 0)
                    {
                        SetCompleted();
                        return;
                    }
                    else
                    {
                        if (!DeleteFile(file) || !CreateNewFile(file))
                        {
                            throw new IOException("file exists already: " + file);
                        }
                    }
                }

                SetCompleted();
                return;
            }

            FileStream accessFile = OpenFile(file, FileMode.OpenOrCreate, FileAccess.ReadWrite);

            try
            {
                accessFile.SetLength(0);
                FileStream localfileChannel = accessFile;
                int written = 0;

                while (written < size)
                {
                    buffer.GetBytes(buffer.ReaderIndex(), localfileChannel, (int) size);
                    written += (int) size;
                }

                buffer.ReaderIndex(buffer.ReaderIndex() + written);
                localfileChannel.Flush(true);
            }
            finally
            {
                accessFile.Dispose();
            }

            SetCompleted();
        }
        finally
        {
            // Release the buffer as it was retained before and we not need a reference to it at all
            // See https://github.com/netty/netty/issues/1516
            buffer.Release();
        }
    }

    public override void AddContent(ByteBuf buffer, bool last)
    {
        if (buffer != null)
        {
            try
            {
                int localsize = buffer.ReadableBytes();
                CheckSize(size + localsize);
                if (definedSize > 0 && definedSize < size + localsize)
                {
                    throw new IOException("Out of size: " + (size + localsize) +
                            " > " + definedSize);
                }

                if (file == null)
                {
                    file = TempFile();
                }

                if (fileChannel == null)
                {
                    fileChannel = OpenFile(file, FileMode.OpenOrCreate, FileAccess.ReadWrite);
                }

                int remaining = localsize;
                long position = fileChannel.Position;
                int index = buffer.ReaderIndex();

                while (remaining > 0)
                {
                    buffer.GetBytes(index, fileChannel, remaining);
                    int written = remaining;
                    remaining -= written;
                    position += written;
                    index += written;
                }

                fileChannel.Position = position;
                buffer.ReaderIndex(index);
                size += localsize - remaining;
            }
            finally
            {
                // Release the buffer as it was retained before and we not need a reference to it at all
                // See https://github.com/netty/netty/issues/1516
                buffer.Release();
            }
        }

        if (last)
        {
            if (file == null)
            {
                file = TempFile();
            }

            if (fileChannel == null)
            {
                fileChannel = OpenFile(file, FileMode.OpenOrCreate, FileAccess.ReadWrite);
            }

            try
            {
                fileChannel.Flush(true);
            }
            finally
            {
                fileChannel.Dispose();
            }

            fileChannel = null;
            SetCompleted();
        }
        else
        {
            ObjectUtil.CheckNotNull(buffer, "buffer");
        }
    }

    public override void SetContent(FileInfo file)
    {
        long size = GetFileLength(file);
        CheckSize(size);
        this.size = size;

        if (this.file != null)
        {
            Delete();
        }

        this.file = file;
        isRenamed = true;
        SetCompleted();
    }

    public override void SetContent(IOStream inputStream)
    {
        ObjectUtil.CheckNotNull(inputStream, "inputStream");

        if (file != null)
        {
            Delete();
        }

        file = TempFile();
        FileStream accessFile = OpenFile(file, FileMode.OpenOrCreate, FileAccess.ReadWrite);
        long written = 0;

        try
        {
            accessFile.SetLength(0);
            FileStream localfileChannel = accessFile;
            byte[] bytes = new byte[4096 * 4];
            int read = inputStream.Read(bytes, 0, bytes.Length);

            while (read > 0)
            {
                localfileChannel.Write(bytes, 0, read);
                written += read;
                CheckSize(written);
                read = inputStream.Read(bytes, 0, bytes.Length);
            }

            localfileChannel.Flush(true);
        }
        finally
        {
            accessFile.Dispose();
        }

        size = written;
        if (definedSize > 0 && definedSize < size)
        {
            if (!DeleteFile(file))
            {
                logger.Warn("Failed to delete: {}", file);
            }

            file = null;
            throw new IOException("Out of size: " + size + " > " + definedSize);
        }

        isRenamed = true;
        SetCompleted();
    }

    public override void Delete()
    {
        if (fileChannel != null)
        {
            try
            {
                fileChannel.Flush(true);
            }
            catch (IOException e)
            {
                logger.Warn("Failed to force.", e);
            }
            finally
            {
                try
                {
                    fileChannel.Dispose();
                }
                catch (IOException e)
                {
                    logger.Warn("Failed to close a file.", e);
                }
            }

            fileChannel = null;
        }

        if (!isRenamed)
        {
            string filePath = null;

            if (file != null && FileExists(file))
            {
                filePath = file.FullName;

                if (!DeleteFile(file))
                {
                    filePath = null;
                    logger.Warn("Failed to delete: {}", file);
                }
            }

            // If you turn on deleteOnExit make sure it is executed.
            if (DeleteOnExit() && filePath != null)
            {
                DeleteFileOnExitHook.Remove(filePath);
            }

            file = null;
        }
    }

    public override byte[] Get()
    {
        if (file == null)
        {
            return EmptyArrays.EMPTY_BYTES;
        }

        return ReadFrom(file);
    }

    public override ByteBuf GetByteBuf()
    {
        if (file == null)
        {
            return Unpooled.EmptyBuffer;
        }

        byte[] array = ReadFrom(file);
        return Unpooled.WrappedBuffer(array);
    }

    // CLR: wrappedBuffer(byteBuffer) of the flipped ByteBuffer wraps its read bytes, which is WrappedBuffer(array, 0,
    // read).
    public override ByteBuf GetChunk(int length)
    {
        if (file == null || length == 0)
        {
            return Unpooled.EmptyBuffer;
        }

        if (fileChannel == null)
        {
            fileChannel = OpenFile(file, FileMode.Open, FileAccess.Read);
        }

        int read = 0;
        byte[] byteBuffer = new byte[length];

        try
        {
            while (read < length)
            {
                int readnow = fileChannel.Read(byteBuffer, read, length - read);
                if (readnow == 0)
                {
                    fileChannel.Dispose();
                    fileChannel = null;
                    break;
                }

                read += readnow;
            }
        }
        catch (IOException)
        {
            fileChannel.Dispose();
            fileChannel = null;
            throw;
        }

        if (read == 0)
        {
            return Unpooled.EmptyBuffer;
        }

        ByteBuf buffer = Unpooled.WrappedBuffer(byteBuffer, 0, read);
        buffer.ReaderIndex(0);
        buffer.WriterIndex(read);
        return buffer;
    }

    public override string GetString()
    {
        return GetString(HttpConstants.DEFAULT_CHARSET);
    }

    public override string GetString(Encoding encoding)
    {
        if (file == null)
        {
            return "";
        }

        if (encoding == null)
        {
            byte[] array = ReadFrom(file);
            return HttpConstants.DEFAULT_CHARSET.GetString(array);
        }

        byte[] array2 = ReadFrom(file);
        return encoding.GetString(array2);
    }

    public override bool IsInMemory()
    {
        return false;
    }

    public override bool RenameTo(FileInfo dest)
    {
        ObjectUtil.CheckNotNull(dest, "dest");
        if (file == null)
        {
            throw new IOException("No file defined so cannot be renamed");
        }

        if (!RenameFile(file, dest))
        {
            // must copy
            IOException exception = null;
            FileStream inputAccessFile = null;
            FileStream outputAccessFile = null;
            long chunkSize = 8196;
            long position = 0;

            try
            {
                inputAccessFile = OpenFile(file, FileMode.Open, FileAccess.Read);
                outputAccessFile = OpenFile(dest, FileMode.OpenOrCreate, FileAccess.ReadWrite);
                FileStream @in = inputAccessFile;
                FileStream @out = outputAccessFile;

                while (position < size)
                {
                    if (chunkSize < size - position)
                    {
                        chunkSize = size - position;
                    }

                    position += TransferTo(@in, position, chunkSize, @out);
                }
            }
            catch (IOException e)
            {
                exception = e;
            }
            finally
            {
                if (inputAccessFile != null)
                {
                    try
                    {
                        inputAccessFile.Dispose();
                    }
                    catch (IOException e)
                    {
                        if (exception == null)
                        { // Choose to report the first exception
                            exception = e;
                        }
                        else
                        {
                            logger.Warn("Multiple exceptions detected, the following will be suppressed {}", e);
                        }
                    }
                }

                if (outputAccessFile != null)
                {
                    try
                    {
                        outputAccessFile.Dispose();
                    }
                    catch (IOException e)
                    {
                        if (exception == null)
                        { // Choose to report the first exception
                            exception = e;
                        }
                        else
                        {
                            logger.Warn("Multiple exceptions detected, the following will be suppressed {}", e);
                        }
                    }
                }
            }

            if (exception != null)
            {
                throw exception;
            }

            if (position == size)
            {
                if (!DeleteFile(file))
                {
                    logger.Warn("Failed to delete: {}", file);
                }

                file = dest;
                isRenamed = true;
                return true;
            }
            else
            {
                if (!DeleteFile(dest))
                {
                    logger.Warn("Failed to delete: {}", dest);
                }

                return false;
            }
        }

        file = dest;
        isRenamed = true;
        return true;
    }

    /**
     * Utility function
     *
     * @return the array of bytes
     */
    private byte[] ReadFrom(FileInfo src)
    {
        long srcsize = GetFileLength(src);
        if (srcsize > int.MaxValue)
        {
            throw new ArgumentException(
                    "File too big to be loaded in memory");
        }

        FileStream accessFile = OpenFile(src, FileMode.Open, FileAccess.Read);
        byte[] array = new byte[(int) srcsize];

        try
        {
            FileStream fileChannel = accessFile;
            int read = 0;

            while (read < srcsize)
            {
                int bytesRead = fileChannel.Read(array, read, (int) srcsize - read);
                if (bytesRead == 0)
                {
                    throw new EndOfStreamException($"Unexpected end of file after {read} of {srcsize} bytes");
                }

                read += bytesRead;
            }
        }
        finally
        {
            accessFile.Dispose();
        }

        return array;
    }

    public override FileInfo GetFile()
    {
        return file;
    }

    public override IHttpData Touch()
    {
        return this;
    }

    public override IHttpData Touch(object hint)
    {
        return this;
    }

    private static long TransferTo(FileStream @in, long position, long count, FileStream target)
    {
        byte[] buffer = new byte[(int) Math.Min(count, 8192)];
        long saved = @in.Position;
        @in.Position = position;
        long transferred = 0;

        try
        {
            while (transferred < count)
            {
                int read = @in.Read(buffer, 0, (int) Math.Min(buffer.Length, count - transferred));
                if (read == 0)
                {
                    break;
                }

                target.Write(buffer, 0, read);
                transferred += read;
            }
        }
        finally
        {
            @in.Position = saved;
        }

        return transferred;
    }

    private static int JavaHashCode(string s)
    {
        int h = 0;

        foreach (char c in s)
        {
            h = 31 * h + c;
        }

        return h;
    }

    // Share files for reading and writing so another stream can read a temporary file that is still open.
    internal static FileStream OpenFile(FileInfo file, FileMode mode, FileAccess access)
    {
        return new FileStream(file.FullName, new FileStreamOptions
        {
            Mode = mode, Access = access, Share = FileShare.ReadWrite, BufferSize = 0
        });
    }

    internal virtual long GetFileLength(FileInfo file)
    {
        return FileLength(file);
    }

    internal static long FileLength(FileInfo file)
    {
        file.Refresh();
        return file.Exists ? file.Length : 0L;
    }

    internal static bool FileExists(FileInfo file)
    {
        file.Refresh();
        return file.Exists;
    }

    internal static bool CreateNewFile(FileInfo file)
    {
        try
        {
            new FileStream(file.FullName, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite).Dispose();
            return true;
        }
        catch (IOException) when (FileExists(file))
        {
            return false;
        }
    }

    internal static bool DeleteFile(FileInfo file)
    {
        if (!FileExists(file))
        {
            return false;
        }

        try
        {
            file.Delete();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return !FileExists(file);
    }

    internal static bool RenameFile(FileInfo file, FileInfo dest)
    {
        try
        {
            File.Move(file.FullName, dest.FullName);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
