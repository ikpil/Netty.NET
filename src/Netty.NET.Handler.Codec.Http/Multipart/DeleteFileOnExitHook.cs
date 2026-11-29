/*
 * Copyright 2020 The Netty Project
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
using System.Collections.Concurrent;
using System.IO;

namespace Netty.NET.Handler.Codec.Http.Multipart;

/**
 * DeleteFileOnExitHook.
 */
internal static class DeleteFileOnExitHook
{
    private static readonly ConcurrentDictionary<string, bool> FILES = new ConcurrentDictionary<string, bool>();

    static DeleteFileOnExitHook()
    {
        // DeleteOnExitHook must be the last shutdown hook to be invoked.
        // Application shutdown hooks may add the first file to the
        // delete on exit list and cause the DeleteOnExitHook to be
        // registered during shutdown in progress.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RunHook();
    }

    /**
     * Remove from the pool to reduce space footprint.
     *
     * @param file tmp file path
     */
    public static void Remove(string file)
    {
        FILES.TryRemove(file, out _);
    }

    /**
     * Add to the hook and clean up when the program exits.
     *
     * @param file tmp file path
     */
    public static void Add(string file)
    {
        FILES.TryAdd(file, true);
    }

    /**
     * Check in the hook files.
     *
     * @param file target file
     * @return true or false
     */
    public static bool CheckFileExist(string file)
    {
        return FILES.ContainsKey(file);
    }

    /**
     * Clean up all the files.
     */
    internal static void RunHook()
    {
        foreach (string filename in FILES.Keys)
        {
            try
            {
                new FileInfo(filename).Delete();
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
