// UiaWaiter.cs
// Copyright © 2012–Present Jackalope Technologies, Inc. and Doug Gerard.
// SPDX-License-Identifier: MIT
// Licensed under the MIT License. See LICENSE in the repository root.

namespace SnoopMCP.Host.Automation;

using SnoopMCP.Protocol.Errors;

/// <summary>
/// The polling loop behind <c>wait_for_uia</c>: repeats a UI Automation search until it matches or the
/// caller's whole timeout has passed.
/// </summary>
/// <remarks>
/// A wait is most often issued while the target is still starting, which is exactly when single UI
/// Automation calls fail: the main window does not exist yet, a splash window closes in the middle of a
/// search, or the busy UI thread lets one call run past its own short limit. Each of those means "not
/// there yet", so the loop records it and keeps polling. Before this, the first such failure ended the
/// wait at once (PASS on 2026-12-03: a 60 s wait for its main window failed with "UI Automation call
/// timed out" while PASS was still loading). A target that has exited can never match, so that ends the
/// wait immediately, as does any other error.
/// </remarks>
internal static class UiaWaiter
{
    /// <summary>Polls <paramref name="find"/> until it returns a match or the timeout passes.</summary>
    /// <param name="find">One search attempt; returns the current matches.</param>
    /// <param name="isTargetRunning">Whether the target process still exists.</param>
    /// <param name="describeLocator">The locator text used in the timeout message, such as <c>name='Save'</c>.</param>
    /// <param name="timeoutMs">The whole wait, in milliseconds.</param>
    /// <param name="pollMs">The pause between attempts, in milliseconds.</param>
    /// <param name="ct">Cancels the wait.</param>
    /// <returns>The first match.</returns>
    /// <exception cref="SnoopMcpException">
    /// <see cref="ErrorCode.TargetUnresponsive"/> when nothing matched in time, naming the last transient
    /// failure if there was one; otherwise the first non-transient error unchanged.
    /// </exception>
    public static async Task<UiaElementInfo> WaitAsync(
        Func<CancellationToken, Task<IReadOnlyList<UiaElementInfo>>> find,
        Func<bool> isTargetRunning,
        string describeLocator,
        int timeoutMs,
        int pollMs,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(find);
        ArgumentNullException.ThrowIfNull(isTargetRunning);
        ArgumentException.ThrowIfNullOrEmpty(describeLocator);

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        UiaElementInfo? hit = null;
        string? lastTransientFailure = null;
        while (hit is null)
        {
            try
            {
                IReadOnlyList<UiaElementInfo> hits = await find(ct).ConfigureAwait(false);
                if (hits.Count > 0)
                {
                    hit = hits[0];
                }
            }
            catch (SnoopMcpException ex) when (IsTransient(ex, isTargetRunning))
            {
                lastTransientFailure = ex.Message;
            }

            if (hit is null && DateTimeOffset.UtcNow >= deadline)
            {
                string detail = lastTransientFailure is null
                    ? string.Empty
                    : $" Last attempt: {lastTransientFailure}";
                throw new SnoopMcpException(
                    ErrorCode.TargetUnresponsive,
                    $"No element matched {describeLocator} within {timeoutMs}ms.{detail}");
            }
            if (hit is null)
            {
                await Task.Delay(pollMs, ct).ConfigureAwait(false);
            }
        }
        return hit;
    }

    /// <summary>
    /// Whether a failed attempt only means "not there yet": a slow call, an element that vanished
    /// mid-search, or no top-level window while the process is still running.
    /// </summary>
    private static bool IsTransient(SnoopMcpException ex, Func<bool> isTargetRunning)
    {
        bool transient = ex.Code is ErrorCode.TargetUnresponsive or ErrorCode.UiaElementStale;
        if (!transient && ex.Code == ErrorCode.AttachFailed)
        {
            transient = isTargetRunning();
        }
        return transient;
    }
}
