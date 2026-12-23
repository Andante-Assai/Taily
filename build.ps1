# SPDX-License-Identifier: GPL-3.0-only
# Run in Windows PowerShell 5.1. The .NET Framework type library importer
# is unavailable in PowerShell Core.
#Requires -Version 5.1
param([switch]$Test)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or ![Environment]::Is64BitProcess) {
    throw 'Use 64-bit Windows PowerShell 5.1 (powershell.exe) to build Taily.'
}

$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $PSScriptRoot 'build'
$icon = Join-Path $PSScriptRoot 'assets\Taily.ico'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Recurse -Filter '*.cs' -File |
    Sort-Object FullName | Select-Object -ExpandProperty FullName)
New-Item -ItemType Directory -Force -Path $out | Out-Null

# Embed only the UI Automation interfaces used by the program. Neither
# the interop assembly nor a separate runtime installer is distributed.
if (-not ('TailyTypeImporter' -as [type])) {
    Add-Type @"
using System;
using System.Reflection;
using System.Runtime.InteropServices;
public sealed class TailyTypeImporter : ITypeLibImporterNotifySink
{
    [DllImport("oleaut32.dll", CharSet=CharSet.Unicode, PreserveSig=false)]
    private static extern void LoadTypeLibEx(string path, int kind,
        [MarshalAs(UnmanagedType.Interface)] out object lib);

    public void ReportEvent(ImporterEventKind kind, int code, string message)
    {
        if (kind == ImporterEventKind.ERROR_REFTOINVALIDTYPELIB) throw new Exception(message);
    }

    public Assembly ResolveRef(object lib) { return null; }

    public static void Make()
    {
        object lib;
        LoadTypeLibEx(Environment.SystemDirectory + @"\UIAutomationCore.dll", 2, out lib);
        const string file = "UIAutomationClient.dll";
        new TypeLibConverter().ConvertTypeLibToAssembly(lib, file, TypeLibImporterFlags.None,
            new TailyTypeImporter(), null, null, null, null).Save(file);
    }
}
"@
}

$original = [Environment]::CurrentDirectory
Push-Location -LiteralPath $out
try {
    [Environment]::CurrentDirectory = $out
    [TailyTypeImporter]::Make()
    $options = @('/nologo','/platform:x64','/unsafe','/optimize+','/codepage:65001',
        '/r:Accessibility.dll','/link:UIAutomationClient.dll')
    & $compiler @options /target:winexe "/win32icon:$icon" /out:Taily.exe @sources
    if ($LASTEXITCODE) { throw 'Compilation failed.' }
    Write-Output "Built $out\Taily.exe"

    if ($Test) {
        $tests = Join-Path $PSScriptRoot 'tests\Regression.cs'
        & $compiler @options /target:exe /main:Verify /out:Regression.exe @sources $tests
        if ($LASTEXITCODE) { throw 'Test compilation failed.' }
        & .\Regression.exe
        if ($LASTEXITCODE) { throw 'Regression tests failed.' }
    }
} finally {
    [Environment]::CurrentDirectory = $original
    Pop-Location
}
