# Windows Defender trust and opening context menus: proposals (2026-12-05)

Written after a PASS session on 2026-12-05 could not attach SnoopMCP and fell back to driving the
mouse. These are proposals for Doug to decide. Nothing here has been built yet.

## 1. Making Windows Defender trust SnoopMCP

### What happened (demonstrated)

- `attach` failed because `Snoop.InjectorLauncher.x64.exe` was missing from the installed
  `injector` folder; its `.config` was still there.
- Defender's own history shows why. The Defender event log entry at 2026-12-03 22:25:09 reads
  `Behavior:Win32/DefenseEvasion.A!ml`, threat ID 2147738096, real-time protection, action
  Quarantine (completed 22:26:30). SnoopMCP's log shows a successful attach at 22:25:07, two
  seconds earlier. The same detection fired on 2026-11-24 and twice on 2026-11-25, once on a
  copy unpacked from the 1.4.4 installer.
- `!ml` means a machine-learning judgement on behaviour, not a known-malware signature. Many
  other attaches (for example 2026-12-02 17:15) were not flagged, so it is intermittent.
- On 2026-12-05 the file was restored from the installed 1.4.4 package (unpacked with
  `msiexec /a`; its neighbouring files are byte-identical to the installed ones). An attach to the
  sample app then worked and Defender left the file alone. **It can be quarantined again on any
  attach until the steps below are taken.**

### Why Defender thinks it is malware

The launcher does what injection malware does. It opens another program, writes into its memory,
and starts three threads inside it: one to load our native DLL, one to run our code, one to unload
the DLL. On top of that:

- None of our files are code-signed, so they have no publisher reputation at all.
- They run from `%LOCALAPPDATA%`, a folder any program running as Doug can write to. Malware
  commonly runs from there.
- The launcher is a hidden child process started by a background tray program.

### Done in code on this branch

- The build and the installer build fail unless every injector file the host needs is present.
  Before, they only checked that the folder was not empty.
- The attach error now says the launcher is missing, that antivirus most likely removed it, where to
  look (Windows Security > Virus & threat protection > Protection history), and that repairing or
  reinstalling SnoopMCP restores it. The old message blamed the build.

### Recommended, in order

1. **Code-sign every shipped program and DLL, and the MSI, on every release.** Microsoft's
   software developer FAQ says consistent signing with a certificate from a trusted authority is
   what lets its researchers recognise a publisher and, sometimes, trust it. This is the biggest
   lever. It covers Snoop's launcher and native DLL too, since we build them from source. Choices:
   Microsoft's Azure Artifact Signing (formerly Trusted Signing; a monthly subscription, needs
   Jackalope's identity validated) or an organisation-validated certificate kept on a hardware key.
   Needs: Doug's choice and the certificate. Then I wire signing into `release.yml` and
   `build-installer.ps1`.
2. **Report the false positive to Microsoft.** At https://www.microsoft.com/wdsi/filesubmission,
   choose Software developer and "incorrectly detected". Submit `Snoop.InjectorLauncher.x64.exe`
   and the MSI, and quote the detection name and threat ID above. Doug has to do this himself,
   because it needs his Microsoft account. Repeat after signing if a signed release is flagged.
3. **Install for all users under Program Files instead of per user under `%LOCALAPPDATA%`.** This
   is more than appearances. Today any program running as Doug can replace the launcher or the
   payload, and SnoopMCP will then inject the replacement into whatever it attaches to. Under
   Program Files only an administrator can change them. Cost: the installer needs administrator
   rights, and the tray app and per-user settings have to be split from the program files. This is
   an architectural change, so it needs Doug's decision.
4. **Give the launcher and native DLL real file details** (company, product, description, and a
   version matching SnoopMCP's). Today they say version 1.0.0.0 with Snoop's commit. It's small,
   and it helps Microsoft's analysts.
5. **Do not make the installer add Defender exclusions.** Software that adds its own exclusions is
   itself a classic malware behaviour, and it weakens the user's protection. A manual exclusion for
   the installed `injector` folder on Doug's own machine is a possible stopgap, but that is Doug's
   call. Nothing was changed.
6. **Worth a short investigation (unverified idea):** for .NET 6+ targets such as PASS, the .NET
   runtime's own diagnostics channel can load a profiler DLL into a running process. That's the
   route Microsoft's diagnostic tools use, with no remote threads. It is not known yet whether our
   managed payload can be started from there, so this is a research item, not a plan.

## 2. Opening a context menu without the mouse

### What happens today (demonstrated from PASS source)

PASS's legend row menu (`ShellLegendRowContextMenu`) does not exist until a real right-click.
`PenskeDataGrid.OnPreviewMouseRightButtonDown` (Core/Penske.Core.Infragistics/PenskeDataGrid.cs,
around line 950) finds the row under the mouse pointer, asks `ShellLegendContextMenuSelector` to
build the menu for it, and only then assigns the grid's `ContextMenu`. So:

- Setting `ContextMenu.IsOpen` from SnoopMCP has no menu to open.
- Raising `ContextMenuOpening` does nothing, because PASS does not listen for it here.
- Sending a fake right-button event inside the process would pick the row under the real mouse
  pointer, wherever it happens to be.

The same mouse-only path means a keyboard user cannot open this menu either (Shift+F10 or the Menu
key). That is an accessibility gap in PASS itself.

### Proposal for SnoopMCP: `open_context_menu(id)`

Behind the existing interaction gate, run in the target's UI thread through the attached
connection:

1. Raise `ContextMenuOpening` on the element the way Shift+F10 does (no mouse position), so the
   application's own handlers run and can supply, change, or cancel the menu.
2. If it was not cancelled and the element, or its nearest ancestor, has a `ContextMenu`, set the
   menu's `PlacementTarget` to the element and open it.
3. Return the menu's element id, so the caller can `find_elements` inside it and `peer_invoke` an
   item. Invoking an item closes the menu; an optional `close` call covers backing out.

It never moves the mouse and never brings the window to the front. One honest limit: while any WPF
menu is open, keyboard focus *inside PASS* moves to the menu, as it would for a user.

### What PASS would need (for Doug; not changed from here)

Build the legend row menu in a `ContextMenuOpening` handler on the grid instead of in
`OnPreviewMouseRightButtonDown`. When opened by the mouse, use the row under the pointer, as
today. When opened by the keyboard, use the selected row (`ContextMenuEventArgs.CursorLeft` is -1).
That fixes keyboard access in PASS, and the SnoopMCP tool above would then open the menu too.

## 3. Plot area hidden from accessibility search (confirmed live, 2026-12-05 08:21-08:30)

Checked against a running PASS (pid 120552) with SnoopMCP attached and with Windows' own UI
Automation library. Nothing above the plot hides it: the Scale settings button, in the same title
bar, is found normally. The two misses have two different causes.

- **The plot type selector is a `Border`** (`PART_PlotTypeSelector`, Themes/Generic.xaml line 1386).
  A WPF Border has no accessibility representation, so its AutomationId reaches no accessibility
  tool, in any view. **PASS change needed (for Doug):** put the AutomationId, and an accessible
  name, on an element that has one. For example, make the selector a `Button` or `ToggleButton`
  styled like today's Border. That also lets keyboard and screen-reader users open it, which they
  cannot today.
- **The plot title text is visible only in the raw view.** It is a `TextBlock` inside the template,
  and WPF reports such text as "not a control", so UI Automation's control view, the view SnoopMCP
  searched, leaves it out. The raw view has it (`ControlType.Text`). **Fixed in SnoopMCP on this
  branch:** `find_uia_element` now searches the raw view. Nothing needed in PASS.

Also seen once and not reproduced: one `find_uia_element` call failed with "No top-level window"
while PASS was running and responsive. The next calls found the window. Cause unknown.
