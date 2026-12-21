$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
function Assert-ToolResult {
    if ($LASTEXITCODE -ne 0) { throw "Build step failed with exit code $LASTEXITCODE" }
}
$nsis = (Get-Command makensis.exe -ErrorAction SilentlyContinue).Source
if (!$nsis) {
    $nsis = @("$env:ProgramFiles\NSIS\makensis.exe", "${env:ProgramFiles(x86)}\NSIS\makensis.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (!$nsis) {
    $nsis = Get-ChildItem "$env:LOCALAPPDATA\electron-builder\Cache\nsis-*\*\makensis.exe" |
        Select-Object -First 1 -ExpandProperty FullName
}
if (!$nsis) { throw 'NSIS 3 is required' }
if ((rustc -vV | Select-String '^host: ').Line -ne 'host: x86_64-pc-windows-msvc') { throw 'Use Rust x64 MSVC' }
$env:RUSTFLAGS='-C target-feature=+crt-static'
cargo test --manifest-path bridge/Cargo.toml --locked
Assert-ToolResult
cargo build --manifest-path bridge/Cargo.toml --release --locked
Assert-ToolResult
New-Item -ItemType Directory -Force -Path out/windows,release | Out-Null
Copy-Item -LiteralPath bridge/target/release/divoom-adb.exe -Destination out/windows/divoom-adb.exe
python scripts/notices.py out/windows/THIRD-PARTY.txt
Assert-ToolResult
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:winexe /codepage:65001 /optimize+ /r:System.Net.Http.dll /r:System.Web.Extensions.dll /out:out/windows/DivoomUsbLog.exe UsbLog.cs Viewer.cs Updates.cs SessionLog.cs
Assert-ToolResult
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /r:System.Net.Http.dll /r:System.Web.Extensions.dll /out:out\TestUpdate.exe Updates.cs scripts\TestUpdate.cs
Assert-ToolResult
& .\out\TestUpdate.exe
Assert-ToolResult
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /out:out\windows\TestSessionLog.exe SessionLog.cs UsbLog.cs scripts\TestSessionLog.cs
Assert-ToolResult
& .\out\windows\TestSessionLog.exe
Assert-ToolResult
& $nsis /V2 scripts/installer.nsi
Assert-ToolResult
Get-FileHash release/Divoom-USB-Log-0.1.1-win-x64-setup.exe
