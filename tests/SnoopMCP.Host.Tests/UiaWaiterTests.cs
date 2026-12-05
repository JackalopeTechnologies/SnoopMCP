// UiaWaiterTests.cs
// Copyright © 2012–Present Jackalope Technologies, Inc. and Doug Gerard.
// SPDX-License-Identifier: MIT
// Licensed under the MIT License. See LICENSE in the repository root.

namespace SnoopMCP.Host.Tests;

using Host.Automation;
using Protocol.Errors;
using Xunit;

/// <summary>
/// Pins the wait_for_uia contract: a wait keeps polling for its whole timeout through the failures a
/// starting program produces (slow call, no window yet, window closing mid-search), and stops at once
/// only when the program has exited or an unrelated error occurs. PASS on 2026-12-03 lost a 60 s wait
/// to the first slow call while its main window was still loading.
/// </summary>
public sealed class UiaWaiterTests
{
    private const string Locator = "controlType='Window'";
    private const int PollMs = 1;
    private const int LongTimeoutMs = 10_000;
    private const int ShortTimeoutMs = 50;

    [Theory]
    [InlineData(ErrorCode.TargetUnresponsive)]
    [InlineData(ErrorCode.UiaElementStale)]
    [InlineData(ErrorCode.AttachFailed)]
    public async Task WaitAsync_TransientFailuresWhileTargetRuns_KeepsWaitingUntilMatch(ErrorCode failure)
    {
        int attempts = 0;
        UiaElementInfo match = MakeInfo();

        UiaElementInfo hit = await UiaWaiter.WaitAsync(
            _ =>
            {
                attempts++;
                if (attempts < 3)
                {
                    throw new SnoopMcpException(failure, "not yet");
                }
                return Task.FromResult<IReadOnlyList<UiaElementInfo>>([match]);
            },
            () => true,
            Locator,
            LongTimeoutMs,
            PollMs,
            TestContext.Current.CancellationToken);

        Assert.Same(match, hit);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task WaitAsync_NoWindowAndTargetExited_FailsImmediatelyWithOriginalError()
    {
        int attempts = 0;

        SnoopMcpException ex = await Assert.ThrowsAsync<SnoopMcpException>(() => UiaWaiter.WaitAsync(
            _ =>
            {
                attempts++;
                throw new SnoopMcpException(ErrorCode.AttachFailed, "No top-level window for process 1.");
            },
            () => false,
            Locator,
            LongTimeoutMs,
            PollMs,
            TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.AttachFailed, ex.Code);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task WaitAsync_UnrelatedError_IsNotRetried()
    {
        int attempts = 0;

        SnoopMcpException ex = await Assert.ThrowsAsync<SnoopMcpException>(() => UiaWaiter.WaitAsync(
            _ =>
            {
                attempts++;
                throw new SnoopMcpException(ErrorCode.InvalidArgument, "bad locator");
            },
            () => true,
            Locator,
            LongTimeoutMs,
            PollMs,
            TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task WaitAsync_StillFailingAtDeadline_ReportsTimeoutAndLastFailure()
    {
        SnoopMcpException ex = await Assert.ThrowsAsync<SnoopMcpException>(() => UiaWaiter.WaitAsync(
            _ => throw new SnoopMcpException(ErrorCode.TargetUnresponsive, "UI Automation call timed out."),
            () => true,
            Locator,
            ShortTimeoutMs,
            PollMs,
            TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.TargetUnresponsive, ex.Code);
        Assert.Contains($"within {ShortTimeoutMs}ms", ex.Message, StringComparison.Ordinal);
        Assert.Contains("UI Automation call timed out.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitAsync_NoMatchAtDeadline_ReportsTimeoutWithoutFailureDetail()
    {
        SnoopMcpException ex = await Assert.ThrowsAsync<SnoopMcpException>(() => UiaWaiter.WaitAsync(
            _ => Task.FromResult<IReadOnlyList<UiaElementInfo>>([]),
            () => true,
            Locator,
            ShortTimeoutMs,
            PollMs,
            TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.TargetUnresponsive, ex.Code);
        Assert.DoesNotContain("Last attempt", ex.Message, StringComparison.Ordinal);
    }

    private static UiaElementInfo MakeInfo() =>
        UiaElementInfo.Create(
            new UiaElementRef(1, "1:1"),
            automationId: string.Empty,
            name: "Main",
            controlType: "ControlType.Window",
            helpText: string.Empty,
            x: 0,
            y: 0,
            width: 10,
            height: 10,
            patterns: []);
}
