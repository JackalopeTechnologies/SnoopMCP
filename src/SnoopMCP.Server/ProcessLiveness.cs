// ProcessLiveness.cs
// Copyright © 2012–Present Jackalope Technologies, Inc. and Doug Gerard.
// SPDX-License-Identifier: MIT
// Licensed under the MIT License. See LICENSE in the repository root.

namespace SnoopMCP.Host;

using System.Diagnostics;

/// <summary>Answers whether a target process still exists.</summary>
internal static class ProcessLiveness
{
    /// <summary>Whether a process with <paramref name="pid"/> still exists and has not exited.</summary>
    /// <param name="pid">The process id.</param>
    /// <returns>True while the process runs; false once it has exited or never existed.</returns>
    public static bool IsRunning(int pid)
    {
        bool running;
        try
        {
            using Process process = Process.GetProcessById(pid);
            running = !process.HasExited;
        }
        catch (ArgumentException)
        {
            // GetProcessById throws ArgumentException when no process has that id.
            running = false;
        }
        catch (InvalidOperationException)
        {
            // The process exited between lookup and the HasExited read.
            running = false;
        }
        return running;
    }
}
