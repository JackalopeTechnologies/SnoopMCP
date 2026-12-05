// GetAutomationPeerInfoResponse.cs
// Copyright © 2012–Present Jackalope Technologies, Inc. and Doug Gerard.
// SPDX-License-Identifier: MIT
// Licensed under the MIT License. See LICENSE in the repository root.

namespace SnoopMCP.Protocol.Tools;

/// <summary>
/// Wire response for the <c>getAutomationPeerInfo</c> tool. Forward-only: intentionally omits
/// <c>RuntimeId</c> because <c>AutomationPeer.GetRuntimeId()</c> is <c>protected internal</c> and
/// unreachable from a reader.
/// </summary>
/// <param name="AutomationId">The peer's <c>AutomationId</c>, or empty when unset.</param>
/// <param name="Name">The peer's accessible <c>Name</c>.</param>
/// <param name="ClassName">The peer's <c>ClassName</c> as reported by UIA.</param>
/// <param name="ControlType">The peer's <c>ControlType</c> localized/programmatic name.</param>
/// <param name="Patterns">
/// The patterns the peer actually provides, which is what <c>peerInvoke</c> will accept for this
/// element. Without it, a caller had to cross-check a different tool in the other address space to
/// learn whether an action was even available — see issue #77.
/// </param>
/// <param name="ToggleState">
/// The on/off state (<c>On</c>, <c>Off</c> or <c>Indeterminate</c>) when the peer provides Toggle;
/// otherwise null, and absent on the wire. Lets a caller read a check box or checkable menu item
/// before deciding whether to toggle it.
/// </param>
public sealed record GetAutomationPeerInfoResponse(
    string AutomationId,
    string Name,
    string ClassName,
    string ControlType,
    IReadOnlyList<string> Patterns,
    string? ToggleState = null);
