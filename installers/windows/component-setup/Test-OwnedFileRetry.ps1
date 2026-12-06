[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FixtureDirectory,
    [string]$OwnedFileSource = (Join-Path $PSScriptRoot 'OwnedFile.cs')
)

$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path -LiteralPath $FixtureDirectory).ProviderPath
if (!('OwnedFile' -as [type])) { Add-Type -Path $OwnedFileSource }

if (!('OwnedFileImageFixture' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public sealed class OwnedFileImageFixture : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr image);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    private IntPtr image;
    private readonly Timer timer;

    public OwnedFileImageFixture(string path, int releaseDelay)
    {
        image = LoadLibraryEx(path, IntPtr.Zero, 0x800);
        if (image == IntPtr.Zero) throw new Win32Exception();
        timer = new Timer(Release, null, releaseDelay, Timeout.Infinite);
    }

    public static SafeFileHandle OpenForRename(string path)
    {
        var handle = CreateFile(path, 0x80010080, 1, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception();
        return handle;
    }

    public static Action<string> RefuseQueue(List<string> paths)
    {
        return delegate(string path) { paths.Add(path); throw new Win32Exception(5); };
    }

    public static Action<string> RecordQueue(List<string> paths)
    {
        return paths.Add;
    }

    public static void MoveWithSimulatedQueue(Type type, SafeFileHandle handle, string path, string destination,
        Action<string> queue)
    {
        var method = type.GetMethod("DeferVerified", BindingFlags.Static | BindingFlags.NonPublic);
        method.Invoke(null, new object[] { handle, path, destination, queue });
    }

    private void Release(object unused)
    {
        var target = Interlocked.Exchange(ref image, IntPtr.Zero);
        if (target != IntPtr.Zero) FreeLibrary(target);
    }

    public void Dispose()
    {
        timer.Dispose();
        Release(null);
    }
}
'@
}

$name = 'pro-atmos-delete-check-' + [guid]::NewGuid().ToString('N') + '.dll'
$sample = Join-Path $directory $name
$pending = Join-Path $directory ('pro-atmos-deferred-check-' + [guid]::NewGuid().ToString('N') + '.dll')
try {
    [IO.File]::Copy((Join-Path ([Environment]::SystemDirectory) 'version.dll'), $sample)
    $hash = (Get-FileHash -LiteralPath $sample -Algorithm SHA256).Hash
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $lease = [OwnedFileImageFixture]::new($sample, 800)
    try { [OwnedFile]::Remove($sample, $hash) }
    finally { $lease.Dispose() }
    if ($timer.ElapsedMilliseconds -lt 600 -or [IO.File]::Exists($sample)) {
        throw 'Removal did not wait for the transient mapped image to close.'
    }

    [IO.File]::WriteAllText($sample, 'external replacement')
    $preserved = $false
    try { [OwnedFile]::Remove($sample, $hash) } catch { $preserved = $true }
    if (!$preserved -or [IO.File]::ReadAllText($sample) -cne 'external replacement') {
        throw 'Removal did not preserve the changed file.'
    }

    [IO.File]::Copy((Join-Path ([Environment]::SystemDirectory) 'version.dll'), $sample, $true)
    $lease = [OwnedFileImageFixture]::new($sample, -1)
    try {
        $held = [OwnedFileImageFixture]::OpenForRename($sample)
        try {
            $rejectedPaths = [Collections.Generic.List[string]]::new()
            $simulatedFailure = [OwnedFileImageFixture]::RefuseQueue($rejectedPaths)
            $reported = $false
            try { [OwnedFileImageFixture]::MoveWithSimulatedQueue([OwnedFile], $held, $sample, $pending, $simulatedFailure) }
            catch { $reported = $_ }
        } finally { $held.Dispose() }
        if (!$reported -or ![IO.File]::Exists($sample) -or [IO.File]::Exists($pending) -or
            $rejectedPaths.Count -ne 1 -or $rejectedPaths[0] -cne $pending) {
            throw "A scheduling failure did not restore the original name. $reported Source=$([IO.File]::Exists($sample)); Deferred=$([IO.File]::Exists($pending)); Queued=$($rejectedPaths -join ', ')."
        }

        $held = [OwnedFileImageFixture]::OpenForRename($sample)
        try {
            $queued = [Collections.Generic.List[string]]::new()
            $simulatedQueue = [OwnedFileImageFixture]::RecordQueue($queued)
            [OwnedFileImageFixture]::MoveWithSimulatedQueue([OwnedFile], $held, $sample, $pending, $simulatedQueue)
        } finally { $held.Dispose() }
        if ([IO.File]::Exists($sample) -or ![IO.File]::Exists($pending) -or
            $queued.Count -ne 1 -or $queued[0] -cne $pending) {
            throw "The verified handle did not move to the unique deferred name. Source=$([IO.File]::Exists($sample)); Deferred=$([IO.File]::Exists($pending)); Queued=$($queued -join ', ')."
        }
    } finally { $lease.Dispose() }
    if ((Get-FileHash -LiteralPath $pending -Algorithm SHA256).Hash -cne $hash) {
        throw 'The deferred file differs from the original DLL.'
    }
    Write-Output 'Verified handle-based rename, queue-only unique path, and rollback on scheduling refusal.'
    Write-Output 'Verified retry for a temporarily mapped component file and preservation of changed content.'
} finally {
    [IO.File]::Delete($sample)
    [IO.File]::Delete($pending)
}
