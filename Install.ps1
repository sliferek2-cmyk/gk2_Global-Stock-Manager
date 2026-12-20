param([string]$GamePath = "")
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$log = Join-Path $here 'Install.log'
$work = $null
$expected = '7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4'
function Say([string]$message) {
    Write-Host $message
    Add-Content -LiteralPath $log -Value $message -Encoding UTF8
}
function Find-Game([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return $null }
    $path = $path.Trim().Trim('"')
    if (Test-Path -LiteralPath $path -PathType Leaf) { $path = Split-Path -Parent $path }
    if (!(Test-Path -LiteralPath $path -PathType Container)) { return $null }
    $path = (Resolve-Path -LiteralPath $path).Path
    $managed = Join-Path $path 'GraveyardKeeper2_Data\Managed'
    if (!(Test-Path -LiteralPath (Join-Path $path 'GraveyardKeeper2.exe') -PathType Leaf)) { return $null }
    if (!(Test-Path -LiteralPath (Join-Path $managed 'Assembly-CSharp.dll') -PathType Leaf)) { return $null }
    return [PSCustomObject]@{ Root = $path; Managed = $managed }
}
function Find-AncestorGame([string]$path) {
    $directory = Get-Item -LiteralPath $path
    while ($directory) {
        $found = Find-Game $directory.FullName
        if ($found) { return $found }
        $directory = $directory.Parent
    }
    return $null
}
function Assert-PlainPath([string]$path) {
    if (Test-Path -LiteralPath $path) {
        $item = Get-Item -LiteralPath $path -Force
        if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw ('Odmowa instalacji przez dowiazanie: ' + $path)
        }
    }
}
function Assert-GameClosed {
    if (Get-Process -Name @('GraveyardKeeper2','GalaxyClient') -ErrorAction SilentlyContinue) {
        throw 'Zamknij gre i GOG Galaxy przed instalacja.'
    }
}
function Assert-Compatible([string]$assembly) {
    $hash = (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash.ToLowerInvariant()
    Say ('SHA256 Assembly-CSharp.dll: '+$hash)
    if ($hash -ne $expected) { throw 'Niezgodna wersja DLL. Instalacja przerwana; pliki gry nie zostaly zmienione.' }
}
try {
    Set-Content -LiteralPath $log -Value 'Global Stock Manager 0.1.7 alpha' -Encoding UTF8
    Say 'Kompilacja lokalna. Instalator niczego nie pobiera i nie podmienia plikow gry.'
    if (![string]::IsNullOrWhiteSpace($GamePath)) {
        $game = Find-Game $GamePath
        if (!$game) { throw 'Nieprawidlowa sciezka gry.' }
    } else {
        $game = Find-AncestorGame $here
        if (!$game) {
            Write-Host 'Rozpakuj mod do folderu mody wewnatrz gry lub wskaz folder gry.'
            $game = Find-Game (Read-Host 'Podaj pelna sciezke do folderu gry')
        }
    }
    if (!$game) { throw 'Nie znaleziono GraveyardKeeper2.exe i Assembly-CSharp.dll.' }
    Assert-GameClosed
    Say ('Gra: '+$game.Root)
    $assembly = Join-Path $game.Managed 'Assembly-CSharp.dll'
    Assert-Compatible $assembly
    $bep = Join-Path $game.Root 'BepInEx'
    $core = Join-Path $bep 'core'
    $plugins = Join-Path $bep 'plugins'
    $dest = Join-Path $plugins 'GK2.GlobalStockManager'
    $destDll = Join-Path $dest 'GK2.GlobalStockManager.dll'
    foreach ($path in @($bep,$core,$plugins,$dest,$destDll)) { Assert-PlainPath $path }
    if (Test-Path -LiteralPath $destDll) { throw 'Mod jest juz zainstalowany. Nie nadpisano DLL.' }
    if (Test-Path -LiteralPath (Join-Path $plugins 'GlobalStockManager\GlobalStockManager.dll')) {
        throw 'Wykryto starsza instalacje z ZIP. Zrob kopie i usun stara DLL przed instalacja.'
    }
    foreach ($dll in @('BepInEx.dll','0Harmony.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $core $dll) -PathType Leaf)) {
            throw 'Brak BepInEx 5/HarmonyX. Zainstaluj loader i uruchom gre raz przed instalacja moda.'
        }
    }
    $source = Join-Path $here 'src\GlobalStockManager.cs'
    $harvestSource = Join-Path $here 'src\HarvestLimitPolicy.cs'
    if (!(Test-Path -LiteralPath $source -PathType Leaf) -or !(Test-Path -LiteralPath $harvestSource -PathType Leaf)) { throw 'Brak kodu zrodlowego.' }
    $work = Join-Path ([System.IO.Path]::GetTempPath()) ('GK2Stock_'+[Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work | Out-Null
    $output = Join-Path $work 'GK2.GlobalStockManager.dll'
    $refs = New-Object 'System.Collections.Generic.List[string]'
    $required = @('mscorlib.dll','System.dll','System.Core.dll','Assembly-CSharp.dll','UnityEngine.CoreModule.dll','UnityEngine.IMGUIModule.dll','UnityEngine.InputLegacyModule.dll')
    foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','netstandard.dll','Assembly-CSharp.dll','LazyBearTechnology.dll','UnityEngine.dll','UnityEngine.CoreModule.dll','UnityEngine.IMGUIModule.dll','UnityEngine.InputLegacyModule.dll','UnityEngine.TextRenderingModule.dll','UnityEngine.UIModule.dll')) {
        $path = Join-Path $game.Managed $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { $refs.Add($path) }
        elseif ($required -contains $name) { throw ('Brak wymaganej biblioteki: '+$name) }
    }
    foreach ($name in @('BepInEx.dll','0Harmony.dll')) { $refs.Add((Join-Path $core $name)) }
    $facades = Join-Path $game.Managed 'Facades'
    if (Test-Path -LiteralPath $facades) {
        foreach ($dll in (Get-ChildItem -LiteralPath $facades -Filter '*.dll' -File)) {
            if (!(Test-Path -LiteralPath (Join-Path $game.Managed $dll.Name))) { $refs.Add($dll.FullName) }
        }
    }
    $csc = @((Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'), (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    $compilerArgs = @('/nologo','/nostdlib+','/target:library','/langversion:5','/optimize+','/codepage:65001',('/out:"'+$output+'"'))
    foreach ($r in $refs) { $compilerArgs += ('/reference:"'+$r+'"') }
    $compilerArgs += ('"'+$source+'"')
    $compilerArgs += ('"'+$harvestSource+'"')
    $rsp = Join-Path $work 'compile.rsp'
    [System.IO.File]::WriteAllLines($rsp,[string[]]$compilerArgs,[System.Text.Encoding]::UTF8)
    $ok = $false
    if ($csc) {
        Say ('Kompilator Windows: '+$csc)
        $compilerLog = & $csc '/noconfig' ("@"+$rsp) 2>&1
        $code = $LASTEXITCODE
        $compilerLog | ForEach-Object { Say ([string]$_) }
        $ok = $code -eq 0 -and (Test-Path -LiteralPath $output)
    }
    # Optional local .NET SDK fallback. No package restore or downloads.
    if (!$ok) {
        if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Force }
        $dotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue
        if ($dotnet) {
            $sdks = & $dotnet.Source --list-sdks
            $found = @($sdks | ForEach-Object { if ($_ -match '^([^ ]+)\s+\[(.+)\]$') { Join-Path (Join-Path $Matches[2] $Matches[1]) 'Roslyn\bincore\csc.dll' } } | Where-Object { Test-Path -LiteralPath $_ })
            if ($found.Count -gt 0) {
                Say 'Proba kompilacji Roslyn z lokalnego SDK .NET.'
                $compilerLog = & $dotnet.Source $found[-1] '/noconfig' ("@"+$rsp) 2>&1
                $code = $LASTEXITCODE
                $compilerLog | ForEach-Object { Say ([string]$_) }
                $ok = $code -eq 0 -and (Test-Path -LiteralPath $output)
            }
        }
    }
    if (!$ok) { throw 'Kompilacja nie powiodla sie. Nie zmieniono plikow pluginu. Wyslij Install.log.' }
    Assert-GameClosed
    Assert-Compatible $assembly
    foreach ($path in @($bep,$plugins,$dest,$destDll)) { Assert-PlainPath $path }
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    [System.IO.File]::Copy($output,$destDll,$false)
    Say ('ZAINSTALOWANO: '+$destDll)
    Say 'Uruchom gre, wczytaj zapis jednoosobowy i nacisnij F6.'
    Say 'Przy problemach wyslij BepInEx\LogOutput.log i Install.log.'
    exit 0
} catch {
    $message = 'BLAD: '+$_.Exception.Message
    Write-Host $message -ForegroundColor Red
    try { Add-Content -LiteralPath $log -Value $message -Encoding UTF8 } catch {}
    exit 1
} finally {
    if ($work -and (Test-Path -LiteralPath $work)) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}
