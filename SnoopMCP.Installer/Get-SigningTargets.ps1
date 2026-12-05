<#
.SYNOPSIS
Lists the staged files that SnoopMCP builds from source: the files a release signs.

.DESCRIPTION
Selects the SnoopMCP.*, Snoop.* (built from the external/snoopwpf submodule) and SampleWpfApp.*
executables and DLLs under the stage folder. Third-party libraries (ModelContextProtocol,
H.NotifyIcon, Tomlyn, CommandLine and others) are left as their publishers shipped them: signing them
would put Jackalope's name on code it did not write.

Fails when a file the product cannot work without is not among them, so a stage that lost a file
cannot be signed and shipped as if it were complete.

.EXAMPLE
./Get-SigningTargets.ps1 -StageDirectory ./stage
#>
param(
    [Parameter(Mandatory)]
    [string]$StageDirectory
)
$ErrorActionPreference = 'Stop'

$ownNamePatterns = @('SnoopMCP.*', 'Snoop.*', 'SampleWpfApp.*')
$signableExtensions = @('.exe', '.dll')

# The files that make SnoopMCP work, relative to the stage folder. The x64 injector launcher is the one
# Defender has quarantined; it must never be the file a release forgets to sign.
$requiredFiles = @(
    'SnoopMCP.Host.exe',
    'SnoopMCP.Cli.exe',
    'SnoopMCP.Recovery.exe',
    'payload\SnoopMCP.Payload.dll',
    'injector\Snoop.InjectorLauncher.x64.exe',
    'injector\Snoop.GenericInjector.x64.dll'
)

$stageRoot = (Resolve-Path -LiteralPath $StageDirectory).Path
$targets = @(Get-ChildItem -LiteralPath $stageRoot -Recurse -File |
    Where-Object { $signableExtensions -contains $_.Extension.ToLowerInvariant() } |
    Where-Object { $name = $_.Name; @($ownNamePatterns | Where-Object { $name -like $_ }).Count -gt 0 } |
    ForEach-Object { $_.FullName } |
    Sort-Object)

# Every required name matches one of the patterns above, so a required file that exists is among the
# targets. Test existence rather than comparing path strings: a short (8.3) stage path such as
# C:\Users\DOUGGE~1\... would otherwise never equal the long paths the file listing returns.
$missing = @($requiredFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $stageRoot $_) -PathType Leaf) })
if ($missing.Count -gt 0) {
    throw "These files are missing from $stageRoot, so the release cannot be signed: $($missing -join ', ')"
}

$targets
