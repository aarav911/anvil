param(
    [string]$Executable = "C:\Users\aarav\cli-utils\anvil.exe"
)

$ErrorActionPreference = "Stop"
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("anvil smoke-" + [guid]::NewGuid().ToString("N"))
$configPath = Join-Path $testRoot "config.json"
$repository = Join-Path $testRoot "library repository"
$project = Join-Path $testRoot "sample project"
$editor = Join-Path $testRoot "fake editor.cmd"
$editorCapture = Join-Path $testRoot "editor argument.txt"
$env:ANVIL_CONFIG = $configPath
$env:ANVIL_TEST_CAPTURE = $editorCapture

function Invoke-Anvil {
    param([string[]]$Arguments, [string]$WorkingDirectory, [string]$InputText)
    Push-Location $WorkingDirectory
    try {
        if ($null -ne $InputText) {
            $output = $InputText | & $Executable @Arguments 2>&1
        }
        else {
            $output = & $Executable @Arguments 2>&1
        }
        if ($LASTEXITCODE -ne 0) {
            throw "anvil $($Arguments -join ' ') failed: $($output -join [Environment]::NewLine)"
        }
        return $output -join [Environment]::NewLine
    }
    finally {
        Pop-Location
    }
}

function Assert-AnvilFails {
    param([string[]]$Arguments, [string]$WorkingDirectory, [string]$ExpectedText)
    $stdoutPath = Join-Path $testRoot "failure-stdout.txt"
    $stderrPath = Join-Path $testRoot "failure-stderr.txt"
    $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory $WorkingDirectory `
        -NoNewWindow -Wait -PassThru -RedirectStandardOutput $stdoutPath -RedirectStandardError $stderrPath
    $output = (Get-Content $stdoutPath, $stderrPath -Raw) -join [Environment]::NewLine
    if ($process.ExitCode -eq 0 -or $output -notmatch [regex]::Escape($ExpectedText)) {
        throw "Expected anvil $($Arguments -join ' ') to fail with '$ExpectedText'. Actual output: $output"
    }
    Remove-Item $stdoutPath, $stderrPath -Force
}

try {
    New-Item -ItemType Directory -Path $testRoot, $project | Out-Null
    $overview = Invoke-Anvil @("--help") $testRoot
    if ($overview -notmatch "Anvil - local C\+\+ source library manager" -or
        $overview -notmatch "doctor\s+Check configuration") {
        throw "Top-level help is missing command or diagnostic guidance."
    }
    $releaseHelp = Invoke-Anvil @("help", "release") $testRoot
    if ($releaseHelp -notmatch "SHA-256" -or $releaseHelp -notmatch "semantic versions") {
        throw "Detailed release help is missing behavior and version guidance."
    }
    Invoke-Anvil @("--version") $testRoot | Out-Null
    Invoke-Anvil @("config", "root", $repository) $testRoot | Out-Null
    Invoke-Anvil @("create", "SmokeLib") $testRoot | Out-Null
    Assert-AnvilFails @("include", "SmokeLib") $project "Run 'anvil init' first"
    Invoke-Anvil @("init") $project | Out-Null
    Move-Item (Join-Path $project "anvil-project.json") (Join-Path $project "cpp-project.json")
    Invoke-Anvil @("list") $project | Out-Null
    if (!(Test-Path (Join-Path $project "anvil-project.json")) -or
        (Test-Path (Join-Path $project "cpp-project.json"))) {
        throw "Legacy project manifest was not migrated to anvil-project.json."
    }
    $diagnostics = Invoke-Anvil @("doctor") $project
    if ($diagnostics -notmatch "Project 'sample project' is registered" -or
        $diagnostics -notmatch "Compiler 'g\+\+'") {
        throw "Doctor output did not check the active project and compiler: $diagnostics"
    }
    Set-Content -Path $editor -Value "@echo off`r`n> `"%ANVIL_TEST_CAPTURE%`" echo %~1"
    Invoke-Anvil @("config", "editor", $editor) $testRoot | Out-Null
    Invoke-Anvil @("open", "SmokeLib") $testRoot | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    while (!(Test-Path $editorCapture) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (!(Test-Path $editorCapture)) { throw "Configured editor did not receive the library path." }
    $openedPath = (Get-Content $editorCapture -Raw).Trim()
    if ($openedPath -ne (Join-Path $repository "SmokeLib\development")) {
        throw "Editor received the wrong target path: $openedPath"
    }

    $development = Join-Path $repository "SmokeLib\development"
    Set-Content -Path (Join-Path $development "src\smoke.cpp") -Value "#include `"smoke/smoke.hpp`"`nint smoke() { return 42; }"
    New-Item -ItemType Directory -Path (Join-Path $development "src\details") | Out-Null
    Set-Content -Path (Join-Path $development "src\details\extra util.cpp") -Value "int smoke_helper() { return 1; }"
    New-Item -ItemType Directory -Path (Join-Path $development "include\smoke") | Out-Null
    Set-Content -Path (Join-Path $development "include\smoke\smoke.hpp") -Value "#pragma once`nint smoke();"
    Assert-AnvilFails @("release", "SmokeLib", "01.2.0") $testRoot "Invalid version"
    Invoke-Anvil @("release", "SmokeLib", "1.2.0") $testRoot | Out-Null
    Assert-AnvilFails @("release", "SmokeLib", "1.2.0") $testRoot "already exists"

    $available = Invoke-Anvil @("available") $testRoot
    if ($available -notmatch "SmokeLib.*1\.2\.0") { throw "Released library not found by available." }

    $releaseSource = Join-Path $repository "SmokeLib\releases\1.2.0\src\smoke.cpp"
    $releaseAttributes = [System.IO.File]::GetAttributes($releaseSource)
    $releaseContent = [System.IO.File]::ReadAllBytes($releaseSource)
    try {
        [System.IO.File]::SetAttributes($releaseSource, $releaseAttributes -band (-bnot [System.IO.FileAttributes]::ReadOnly))
        Set-Content -Path $releaseSource -Value "tampered"
        Assert-AnvilFails @("include", "SmokeLib") $project "integrity check failed"
        if (Test-Path (Join-Path $project "my-lib\SmokeLib")) { throw "Failed include left a partial installation." }
    }
    finally {
        [System.IO.File]::WriteAllBytes($releaseSource, $releaseContent)
        [System.IO.File]::SetAttributes($releaseSource, $releaseAttributes)
    }

    $includeOutput = Invoke-Anvil @("include", "SmokeLib") $project
    $installed = Join-Path $project "my-lib\SmokeLib"
    if (!(Test-Path (Join-Path $installed "src\smoke.cpp"))) { throw "Source file was not installed." }
    if ($includeOutput -notmatch '#include "my-lib/SmokeLib/include/smoke/smoke\.hpp"') {
        throw "Include output did not contain a copy-ready directive for the public header: $includeOutput"
    }
    $projectManifest = Get-Content (Join-Path $project "anvil-project.json") -Raw | ConvertFrom-Json
    if ($projectManifest.libraries.SmokeLib.version -ne "1.2.0") { throw "Installed version was not recorded." }
    Assert-AnvilFails @("include", "SmokeLib") $project "already registered"

    $sourceOutput = Invoke-Anvil @("sources") $project
    if ($sourceOutput -notmatch 'my-lib/SmokeLib/src/smoke\.cpp' -or
        $sourceOutput -notmatch '"my-lib/SmokeLib/src/details/extra util\.cpp"' -or
        $sourceOutput -notmatch '-I "my-lib/SmokeLib/include"' -or
        $sourceOutput -notmatch 'g\+\+ -std=c\+\+17') {
        throw "Source listing did not include paths and g++ usage guidance: $sourceOutput"
    }

    Set-Content -Path (Join-Path $project "main.cpp") -Value "#include `"smoke/smoke.hpp`"`nint main() { return smoke() == 42 ? 0 : 1; }"
    Invoke-Anvil @("build") $project | Out-Null
    $builtExecutable = Join-Path $project "build\sample project.exe"
    if (!(Test-Path $builtExecutable)) { throw "Build command did not create the default executable." }
    & $builtExecutable
    if ($LASTEXITCODE -ne 0) { throw "Built executable did not link and run the library implementation." }

    Set-Content -Path (Join-Path $installed "src\smoke.cpp") -Value "modified"
    Invoke-Anvil @("remove", "smokelib") $project "n" | Out-Null
    if (!(Test-Path $installed)) { throw "Declining removal should preserve the modified install." }
    Invoke-Anvil @("remove", "smokelib") $project "y" | Out-Null
    if (Test-Path (Join-Path $project "anvil-project.json")) {
        $remaining = Get-Content (Join-Path $project "anvil-project.json") -Raw | ConvertFrom-Json
        if ($remaining.libraries.PSObject.Properties.Name -contains "SmokeLib") { throw "Library remains registered after removal." }
    }

    Invoke-Anvil @("delete", "smokelib") $testRoot "n" | Out-Null
    if (!(Test-Path (Join-Path $repository "SmokeLib"))) { throw "Declining central deletion should preserve the library." }
    Invoke-Anvil @("delete", "smokelib") $testRoot "y" | Out-Null
    if (Test-Path (Join-Path $repository "SmokeLib")) { throw "Confirmed central deletion did not remove the library." }

    Write-Output "anvil smoke tests passed."
}
finally {
    Remove-Item Env:\ANVIL_CONFIG -ErrorAction SilentlyContinue
    Remove-Item Env:\ANVIL_TEST_CAPTURE -ErrorAction SilentlyContinue
    if (Test-Path $testRoot) { Remove-Item $testRoot -Recurse -Force }
}
