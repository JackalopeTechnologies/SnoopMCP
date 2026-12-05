// SessionManagerTests.cs
// Copyright © 2012–Present Jackalope Technologies, Inc. and Doug Gerard.
// SPDX-License-Identifier: MIT
// Licensed under the MIT License. See LICENSE in the repository root.

namespace SnoopMCP.Host.Tests;

using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Host;
using Protocol.Errors;
using Protocol.Wire;
using Xunit;

public sealed class SessionManagerTests
{
    private const int LiveTargetPid = 1111;
    private const int OtherTargetPid = 2222;
    private const int ExitedTargetPid = 3333;

    private static SessionManager CreateManager()
    {
        return new SessionManager(NullLogger<SessionManager>.Instance, NullLoggerFactory.Instance);
    }

    [Fact]
    public void AllocatePipeName_ReturnsUnique()
    {
        CreateManager();
        string a = SessionManager.AllocatePipeName();
        string b = SessionManager.AllocatePipeName();
        Assert.NotEqual(a, b);
    }

    [Fact]
    public async Task SendAsync_WithoutOpen_ThrowsSessionLost()
    {
        await using var manager = CreateManager();

        SnoopMcpException ex = await Assert.ThrowsAsync<SnoopMcpException>(
            () => manager.SendAsync("echo", new { }, default));
        Assert.Equal(ErrorCode.SessionLost, ex.Code);
    }

    [Fact]
    public async Task OpenAsync_ConnectsAndSendsThroughClient()
    {
        await using var manager = CreateManager();
        string pipeName = SessionManager.AllocatePipeName();

        var serverTask = Task.Run(async () =>
        {
            await using var server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);
            await server.WaitForConnectionAsync();
            RpcRequest? request = await WireSerializer.ReadFrameAsync<RpcRequest>(server, default);
            JsonElement res = JsonDocument.Parse("{\"ok\":true}").RootElement.Clone();
            await WireSerializer.WriteFrameAsync(
                server,
                new RpcResponse { Id = request!.Id, Result = res },
                default);
        });

        await manager.OpenAsync(pipeName, Environment.ProcessId, default);
        Assert.True(manager.IsAttached);

        JsonElement got = await manager.SendAsync("anything", new { x = 1 }, default);
        Assert.True(got.GetProperty("ok").GetBoolean());

        await manager.CloseAsync();
        Assert.False(manager.IsAttached);
        await serverTask;
    }

    [Fact]
    public async Task OpenAsync_TwiceWhileTargetRuns_ThrowsAttachFailed()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string pipeName = SessionManager.AllocatePipeName();
        await using var server = CreateServer(pipeName);
        await using var manager = CreateManager(_ => true);

        Task connection = server.WaitForConnectionAsync(ct);
        await manager.OpenAsync(pipeName, LiveTargetPid, ct);
        await connection;

        SnoopMcpException ex = await Assert.ThrowsAsync<SnoopMcpException>(
            () => manager.OpenAsync(pipeName, OtherTargetPid, ct));

        Assert.Equal(ErrorCode.AttachFailed, ex.Code);
        Assert.Contains(LiveTargetPid.ToString(CultureInfo.InvariantCulture), ex.Message, StringComparison.Ordinal);
        await manager.CloseAsync();
    }

    /// <summary>
    /// PASS was closed while attached (2026-12-05); attaching to the new PASS then failed with
    /// "[Unknown] A session is already open" until detach was called by hand. A session whose target
    /// has exited must give way to the next attach on its own.
    /// </summary>
    [Fact]
    public async Task OpenAsync_AfterTargetExited_ReleasesOldSessionAndOpensNewOne()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string firstPipe = SessionManager.AllocatePipeName();
        string secondPipe = SessionManager.AllocatePipeName();
        await using var firstServer = CreateServer(firstPipe);
        await using var secondServer = CreateServer(secondPipe);
        await using var manager = CreateManager(pid => pid != ExitedTargetPid);

        Task firstConnection = firstServer.WaitForConnectionAsync(ct);
        await manager.OpenAsync(firstPipe, ExitedTargetPid, ct);
        await firstConnection;

        Task secondConnection = secondServer.WaitForConnectionAsync(ct);
        await manager.OpenAsync(secondPipe, LiveTargetPid, ct);
        await secondConnection;

        Assert.Equal(secondPipe, manager.PipeName);
        Assert.True(manager.IsAttached);
        await manager.CloseAsync();
    }

    /// <summary>
    /// The attach tool calls this before injecting, so a refusal can never leave a payload loaded in a
    /// target nothing will connect to.
    /// </summary>
    [Fact]
    public async Task PrepareToAttachAsync_WhileTargetRuns_ThrowsAttachFailed()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string pipeName = SessionManager.AllocatePipeName();
        await using var server = CreateServer(pipeName);
        await using var manager = CreateManager(_ => true);

        Task connection = server.WaitForConnectionAsync(ct);
        await manager.OpenAsync(pipeName, LiveTargetPid, ct);
        await connection;

        SnoopMcpException ex = await Assert.ThrowsAsync<SnoopMcpException>(
            () => manager.PrepareToAttachAsync(ct));

        Assert.Equal(ErrorCode.AttachFailed, ex.Code);
        Assert.True(manager.IsAttached);
        await manager.CloseAsync();
    }

    [Fact]
    public async Task PrepareToAttachAsync_AfterTargetExited_ReleasesTheSession()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string pipeName = SessionManager.AllocatePipeName();
        await using var server = CreateServer(pipeName);
        await using var manager = CreateManager(_ => false);

        Task connection = server.WaitForConnectionAsync(ct);
        await manager.OpenAsync(pipeName, ExitedTargetPid, ct);
        await connection;

        await manager.PrepareToAttachAsync(ct);

        Assert.Null(manager.PipeName);
        Assert.False(manager.IsAttached);
    }

    private static SessionManager CreateManager(Func<int, bool> isProcessRunning)
    {
        return new SessionManager(
            NullLogger<SessionManager>.Instance, NullLoggerFactory.Instance, isProcessRunning);
    }

    private static NamedPipeServerStream CreateServer(string pipeName)
    {
        return new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }
}
