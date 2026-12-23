# Installs calterm, or updates it, on Windows:
#   irm https://moien.dev/calterm/install.ps1 | iex
# Puts it in %LOCALAPPDATA%\Programs\calterm; set CALTERM_BIN for another folder. No administrator needed.

# in a function, so that a download cut off halfway runs nothing and your session keeps its own settings
function Install-Calterm {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue' # the progress bar makes downloads very slow in Windows PowerShell
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $cpu = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    $arch = switch ($cpu) { 'AMD64' { 'x64' } 'ARM64' { 'arm64' } default { throw "calterm: there is no build for $cpu processors." } }
    $from = if ($env:CALTERM_DOWNLOAD) { $env:CALTERM_DOWNLOAD } else { 'https://github.com/MoienTajik/calterm/releases/latest/download' }
    $bin = if ($env:CALTERM_BIN) { $env:CALTERM_BIN } else { Join-Path $env:LOCALAPPDATA 'Programs\calterm' }
    $file = "calterm-win-$arch.zip"
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
    New-Item -ItemType Directory $tmp | Out-Null
    try {
        Write-Host "Downloading calterm for win-$arch"
        Invoke-WebRequest "$from/$file" -OutFile "$tmp\$file" -UseBasicParsing
        Invoke-WebRequest "$from/SHA256SUMS" -OutFile "$tmp\SHA256SUMS" -UseBasicParsing
        $want = Get-Content "$tmp\SHA256SUMS" | Where-Object { ($_ -split '\s+')[1] -eq $file } | ForEach-Object { ($_ -split '\s+')[0] }
        if (-not $want -or $want -ne (Get-FileHash "$tmp\$file" -Algorithm SHA256).Hash) { throw 'calterm: the download is damaged. Nothing was installed; try again.' }

        Expand-Archive "$tmp\$file" "$tmp\new"
        $version = & "$tmp\new\calterm.exe" --version
        if ($LASTEXITCODE -ne 0) { throw "calterm: it doesn't run on this computer. Nothing was installed." }
        New-Item -ItemType Directory -Force $bin | Out-Null
        # Windows can't replace a running program, but it can rename it
        Get-ChildItem $bin -Filter 'calterm.*.old' | Remove-Item -Force -ErrorAction SilentlyContinue
        $exe = Join-Path $bin 'calterm.exe'
        if (Test-Path $exe) { Move-Item $exe (Join-Path $bin "calterm.$([IO.Path]::GetRandomFileName()).old") }
        Move-Item "$tmp\new\calterm.exe" $exe
        Write-Host "Installed $version in $bin"
    }
    finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }

    # through the registry, because the simpler way would replace %VARIABLES% in the user's PATH for good
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
    try {
        $path = [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
        if (($path -split ';') -notcontains $bin) {
            $key.SetValue('Path', (@($path.TrimEnd(';'), $bin) | Where-Object { $_ }) -join ';', 'ExpandString')
            [Environment]::SetEnvironmentVariable('CALTERM_PATH_CHANGED', $null, 'User') # tells open windows that PATH changed
            Write-Host 'Added it to your PATH'
        }
    }
    finally { $key.Dispose() }
    if (($env:Path -split ';') -notcontains $bin) { $env:Path = "$env:Path;$bin" }
    Write-Host 'Try it: calterm --demo'
}

Install-Calterm
