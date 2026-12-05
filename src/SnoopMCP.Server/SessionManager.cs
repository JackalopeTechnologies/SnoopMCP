// SessionManager.cs
// Copyright © 2012–Present Jackalope Technologies, Inc. and Doug Gerard.
// SPDX-License-Identifier: MIT
// Licensed under the MIT License. See LICENSE in the repository root.

namespace SnoopMCP.Host;

using System.Text.Json;
using Microsoft.Extensions.Logging;
using Protocol.Errors;

/// <summary>
/// Owns the lifecycle of a single attached target. Allocates the pipe name, holds the
/// <see cref="PipeClient"/>, and dispatches tool calls through it. A <see cref="SessionManager"/>
/// represents at most one attached target at a time. A session whose target process has exited is
/// released by the next attach; opening a session while the attached target still runs throws
/// <see cref="ErrorCode.AttachFailed"/>, which the MCP layer surfaces to the client as a tool error.
/// </summary>
/// <remarks>
/// The pipe itself cannot tell that its target has gone: a named pipe reports disconnected only after
/// a send fails. On 2026-12-05 PASS was closed while attached, and the next attach to a fresh PASS
/// failed with "[Unknown] A session is already open" until detach was called by hand. Remembering the
/// target's process id lets the manager see the exit directly.
/// </remarks>
public sealed partial class SessionManager : IAsyncDisposable
{
    private readonly ILogger<SessionManager> mLogger;
    private readonly ILoggerFactory mLoggerFactory;
    private readonly Func<int, bool> mIsProcessRunning;
    private readonly SemaphoreSlim mLock = new(1, 1);
    private PipeClient? mClient;
    private string? mPipeName;
    private int mTargetProcessId;

    /// <summary>
    /// Initialises a new <see cref="SessionManager"/>.
    /// </summary>
    /// <param name="logger">The logger to record lifecycle events into.</param>
    /// <param name="loggerFactory">The factory used to create the per-session <see cref="PipeClient"/> logger.</param>
    public SessionManager(ILogger<SessionManager> logger, ILoggerFactory loggerFactory)
        : this(logger, loggerFactory, ProcessLiveness.IsRunning)
    {
    }

    /// <summary>Initialises a manager with a substitute process-liveness check, for tests.</summary>
    /// <param name="logger">The logger to record lifecycle events into.</param>
    /// <param name="loggerFactory">The factory used to create the per-session <see cref="PipeClient"/> logger.</param>
    /// <param name="isProcessRunning">Whether a process id still runs.</param>
    internal SessionManager(
        ILogger<SessionManager> logger, ILoggerFactory loggerFactory, Func<int, bool> isProcessRunning)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(isProcessRunning);
        mLogger = logger;
        mLoggerFactory = loggerFactory;
        mIsProcessRunning = isProcessRunning;
    }

    /// <summary>Gets a value indicating whether a session is open and its pipe is connected.</summary>
    public bool IsAttached => mClient is { IsConnected: true };

    /// <summary>Gets the pipe name of the open session, or <c>null</c> when none is open.</summary>
    public string? PipeName => mPipeName;

    /// <summary>
    /// Allocates a unique pipe name for a new session.
    /// </summary>
    /// <returns>A process-unique pipe name.</returns>
    public static string AllocatePipeName()
    {
        return $"snoopmcp-{Guid.NewGuid():N}";
    }

    /// <summary>
    /// Readies the manager for a new attach BEFORE anything is injected: releases a session whose
    /// target has exited, and refuses while the attached target still runs, so a refused attach
    /// never leaves an orphaned payload in the new target.
    /// </summary>
    /// <param name="cancellationToken">A token to observe while waiting for the session lock.</param>
    /// <exception cref="SnoopMcpException">
    /// <see cref="ErrorCode.AttachFailed"/> when a session is open and its target still runs.
    /// </exception>
    public async Task PrepareToAttachAsync(CancellationToken cancellationToken)
    {
        await mLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReleaseExitedSessionOrThrowAsync().ConfigureAwait(false);
        }
        finally
        {
            mLock.Release();
        }
    }

    /// <summary>
    /// Opens a session on the supplied pipe by connecting a fresh <see cref="PipeClient"/>. A session
    /// whose target has exited is released first; one whose target still runs makes this throw.
    /// </summary>
    /// <param name="pipeName">The pipe name the payload is serving on.</param>
    /// <param name="targetProcessId">The process the payload was injected into.</param>
    /// <param name="cancellationToken">A token to observe while connecting.</param>
    /// <exception cref="SnoopMcpException">
    /// <see cref="ErrorCode.AttachFailed"/> when a session is open and its target still runs.
    /// </exception>
    public async Task OpenAsync(string pipeName, int targetProcessId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(pipeName);

        await mLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReleaseExitedSessionOrThrowAsync().ConfigureAwait(false);

            var client = new PipeClient(pipeName, mLoggerFactory.CreateLogger<PipeClient>());
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            mClient = client;
            mPipeName = pipeName;
            mTargetProcessId = targetProcessId;
            LogSessionOpened(pipeName);
        }
        finally
        {
            mLock.Release();
        }
    }

    /// <summary>
    /// With the lock held: closes a session whose target process has exited, or throws when the
    /// attached target still runs. Does nothing when no session is open.
    /// </summary>
    private async Task ReleaseExitedSessionOrThrowAsync()
    {
        if (mClient is not null)
        {
            if (mIsProcessRunning(mTargetProcessId))
            {
                throw new SnoopMcpException(
                    ErrorCode.AttachFailed,
                    $"Already attached to process {mTargetProcessId}, which is still running. Call detach first.");
            }

            LogExitedSessionReleased(mTargetProcessId);
            await mClient.DisposeAsync().ConfigureAwait(false);
            mClient = null;
            mPipeName = null;
            mTargetProcessId = 0;
        }
    }

    /// <summary>
    /// Closes the open session, disposing its <see cref="PipeClient"/>. A no-op when no session is open.
    /// </summary>
    public async Task CloseAsync()
    {
        await mLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (mClient is not null)
            {
                await mClient.DisposeAsync().ConfigureAwait(false);
                mClient = null;
                mPipeName = null;
                mTargetProcessId = 0;
                LogSessionClosed();
            }
        }
        finally
        {
            mLock.Release();
        }
    }

    /// <summary>
    /// Dispatches a tool call through the open session's pipe. Throws
    /// <see cref="SnoopMcpException"/> with <see cref="ErrorCode.SessionLost"/> when no session is open.
    /// </summary>
    /// <param name="toolName">The wire tool name to dispatch.</param>
    /// <param name="arguments">The tool-specific argument object.</param>
    /// <param name="cancellationToken">A token to observe while sending and receiving.</param>
    /// <returns>The result element returned by the payload.</returns>
    public Task<JsonElement> SendAsync(string toolName, object arguments, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(toolName);
        ArgumentNullException.ThrowIfNull(arguments);

        PipeClient client = mClient
            ?? throw new SnoopMcpException(
                ErrorCode.SessionLost,
                "No attached session. Call attach(pid) first.");
        return client.SendAsync(toolName, arguments, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        mLock.Dispose();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Session opened on pipe {PipeName}.")]
    private partial void LogSessionOpened(string pipeName);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Session closed.")]
    private partial void LogSessionClosed();

    [LoggerMessage(EventId = 3, Level = LogLevel.Information,
        Message = "Released the session for process {ProcessId}, which has exited.")]
    private partial void LogExitedSessionReleased(int processId);
}
