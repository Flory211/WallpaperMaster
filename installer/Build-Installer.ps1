param(
    [ValidatePattern('^10\.0\.\d+$')]
    [string]$RuntimeVersion = '10.0.15',
    [string]$DotNet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'artifacts'
$publish = Join-Path $output 'publish'
$build = Join-Path $output ('installer-build\' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $build -Force | Out-Null

$publishOptions = @(
    (Join-Path $root 'src\TimeWallpaper\TimeWallpaper.csproj'), '-c', 'Release', '-r', 'win-x64',
    '--self-contained', '-o', $publish, '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableSingleFileAnalyzer=false', '-p:PublishTrimmed=false', "-p:RuntimeFrameworkVersion=$RuntimeVersion",
    '--ignore-failed-sources'
)
& $DotNet publish @publishOptions
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать WallpaperMaster.' }

function Invoke-ComMember($object, [string]$member, [string]$kind, [object[]]$arguments = @()) {
    try {
        $plain = [object[]]::new($arguments.Count)
        for ($index = 0; $index -lt $arguments.Count; $index++) {
            if ($null -ne $arguments[$index]) { $plain[$index] = $arguments[$index].PSObject.BaseObject }
        }
        $object.GetType().InvokeMember($member, $kind, $null, $object, $plain)
    }
    catch {
        throw "Windows Installer: $member ($($arguments | ForEach-Object { if ($null -ne $_) { $_.GetType().Name } })). $_"
    }
}

function Invoke-Sql([string]$sql, $record = $null) {
    try {
        $view = Invoke-ComMember $database 'OpenView' 'InvokeMethod' @($sql)
        $parameters = if ($null -eq $record) { @() } else { ,$record }
        Invoke-ComMember $view 'Execute' 'InvokeMethod' @($parameters) | Out-Null
    }
    catch {
        throw "$sql — $_"
    }
    finally {
        if ($null -ne $view) {
            Invoke-ComMember $view 'Close' 'InvokeMethod' | Out-Null
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($view)
        }
    }
}

$columns = @{}
function New-Table([string]$schema) {
    Invoke-Sql $schema
    if ($schema -notmatch '^CREATE TABLE (\w+) \((.+) PRIMARY KEY') { throw "Не удалось разобрать схему MSI." }
    $columns[$Matches[1]] = ($Matches[2] -split ', ' | ForEach-Object {
        '`' + ($_ -split ' ', 2)[0].Trim('`') + '`'
    }) -join ', '
}

function Add-Row([string]$table, [object[]]$fields) {
    $record = Invoke-ComMember $installer 'CreateRecord' 'InvokeMethod' @($fields.Count)
    try {
        for ($index = 0; $index -lt $fields.Count; $index++) {
            $value = $fields[$index]
            if ($null -eq $value) { continue }
            $property = if ($value -is [int]) { 'IntegerData' } else { 'StringData' }
            Invoke-ComMember $record $property 'SetProperty' @(($index + 1), $value) | Out-Null
        }
        $parameters = (('?' * $fields.Count).ToCharArray()) -join ', '
        Invoke-Sql ('INSERT INTO `' + $table + '` (' + $columns[$table] + ') VALUES (' + $parameters + ')') $record
    }
    finally {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($record)
    }
}

$appFile = Join-Path $publish 'TimeWallpaper.exe'
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $null
$tempMsi = Join-Path $build 'TimeWallpaper.msi'

try {
    $dotnetCache = & $DotNet nuget locals global-packages --list
    if ($LASTEXITCODE -ne 0) { throw 'Не удалось определить папку пакетов .NET.' }
    $dotnetCache = ($dotnetCache -split ': ', 2)[1].Trim()
    $coreRuntime = Join-Path $dotnetCache "microsoft.netcore.app.runtime.win-x64\$RuntimeVersion"
    $desktopRuntime = Join-Path $dotnetCache "microsoft.windowsdesktop.app.runtime.win-x64\$RuntimeVersion"
    $files = @(
        @{ Id = 'ApplicationExe'; Name = 'TIMEWA~1.EXE|TimeWallpaper.exe'; Path = $appFile },
        @{ Id = 'DotNetLicense'; Name = 'NETLIC~1.TXT|dotnet-license.txt'; Path = (Join-Path $coreRuntime 'LICENSE.TXT') },
        @{ Id = 'DotNetNotices'; Name = 'NETNOT~1.TXT|dotnet-third-party-notices.txt'; Path = (Join-Path $coreRuntime 'THIRD-PARTY-NOTICES.TXT') },
        @{ Id = 'DesktopLicense'; Name = 'WINLIC~1.TXT|windowsdesktop-license.txt'; Path = (Join-Path $desktopRuntime 'LICENSE') }
    )

    $cabinet = Join-Path $build 'payload.cab'
    foreach ($entry in $files) {
        Copy-Item -LiteralPath $entry.Path -Destination (Join-Path $build $entry.Id)
    }
    @(
        '.Set CabinetNameTemplate=payload.cab'
        '.Set Cabinet=ON'
        '.Set Compress=ON'
        '.Set CompressionType=MSZIP'
        '.Set MaxDiskSize=0'
        '.Set DiskDirectoryTemplate=.'
        '.Set RptFileName=payload.rpt'
        '.Set InfFileName=payload.inf'
        $files.Id
    ) | Set-Content -LiteralPath (Join-Path $build 'payload.ddf') -Encoding Ascii
    Push-Location $build
    try {
        & "$env:SystemRoot\System32\makecab.exe" /V0 /F payload.ddf > makecab.log
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $cabinet)) { throw 'Не удалось упаковать файлы приложения.' }
    }
    finally { Pop-Location }

    $database = Invoke-ComMember $installer 'OpenDatabase' 'InvokeMethod' @($tempMsi, 3)
    [IO.File]::WriteAllText((Join-Path $build 'codepage.idt'), "`r`n`r`n1251`t_ForceCodepage`r`n")
    Invoke-ComMember $database 'Import' 'InvokeMethod' @($build, 'codepage.idt') | Out-Null
    $schemas = @(
        'CREATE TABLE Property (Property CHAR(72) NOT NULL, Value CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY Property)'
        'CREATE TABLE Directory (Directory CHAR(72) NOT NULL, Directory_Parent CHAR(72), DefaultDir CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY Directory)'
        'CREATE TABLE Component (Component CHAR(72) NOT NULL, ComponentId CHAR(38), Directory_ CHAR(72) NOT NULL, Attributes SHORT NOT NULL, Condition CHAR(255), KeyPath CHAR(72) PRIMARY KEY Component)'
        'CREATE TABLE Feature (Feature CHAR(38) NOT NULL, Feature_Parent CHAR(38), Title CHAR(64) LOCALIZABLE, Description CHAR(255) LOCALIZABLE, Display SHORT, Level SHORT NOT NULL, Directory_ CHAR(72), Attributes SHORT NOT NULL PRIMARY KEY Feature)'
        'CREATE TABLE FeatureComponents (Feature_ CHAR(38) NOT NULL, Component_ CHAR(72) NOT NULL PRIMARY KEY Feature_, Component_)'
        'CREATE TABLE File (File CHAR(72) NOT NULL, Component_ CHAR(72) NOT NULL, FileName CHAR(255) NOT NULL LOCALIZABLE, FileSize LONG NOT NULL, Version CHAR(72), Language CHAR(20), Attributes SHORT, Sequence SHORT NOT NULL PRIMARY KEY File)'
        'CREATE TABLE Media (DiskId SHORT NOT NULL, LastSequence SHORT NOT NULL, DiskPrompt CHAR(64) LOCALIZABLE, Cabinet CHAR(255), VolumeLabel CHAR(32), Source CHAR(72) PRIMARY KEY DiskId)'
        'CREATE TABLE Shortcut (Shortcut CHAR(72) NOT NULL, Directory_ CHAR(72) NOT NULL, Name CHAR(128) NOT NULL LOCALIZABLE, Component_ CHAR(72) NOT NULL, Target CHAR(72) NOT NULL, Arguments CHAR(255), Description CHAR(255) LOCALIZABLE, Hotkey SHORT, Icon_ CHAR(72), IconIndex SHORT, ShowCmd SHORT, WkDir CHAR(72), DisplayResourceDLL CHAR(255), DisplayResourceId LONG, DescriptionResourceDLL CHAR(255), DescriptionResourceId LONG PRIMARY KEY Shortcut)'
        'CREATE TABLE Registry (Registry CHAR(72) NOT NULL, Root SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, Name CHAR(255) LOCALIZABLE, Value CHAR(0) LOCALIZABLE, Component_ CHAR(72) NOT NULL PRIMARY KEY Registry)'
        'CREATE TABLE RemoveFile (FileKey CHAR(72) NOT NULL, Component_ CHAR(72) NOT NULL, FileName CHAR(255) LOCALIZABLE, DirProperty CHAR(72) NOT NULL, InstallMode SHORT NOT NULL PRIMARY KEY FileKey)'
        'CREATE TABLE LaunchCondition (Condition CHAR(255) NOT NULL, Description CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY Condition)'
        'CREATE TABLE AppSearch (Property CHAR(72) NOT NULL, Signature_ CHAR(72) NOT NULL PRIMARY KEY Property, Signature_)'
        'CREATE TABLE Signature (Signature CHAR(72) NOT NULL, FileName CHAR(255) NOT NULL, MinVersion CHAR(20), MaxVersion CHAR(20), MinSize LONG, MaxSize LONG, MinDate LONG, MaxDate LONG, Languages CHAR(255) PRIMARY KEY Signature)'
        'CREATE TABLE RegLocator (Signature_ CHAR(72) NOT NULL, Root SHORT NOT NULL, `Key` CHAR(255) NOT NULL, Name CHAR(255), Type SHORT PRIMARY KEY Signature_)'
        'CREATE TABLE CustomAction (Action CHAR(72) NOT NULL, Type SHORT NOT NULL, Source CHAR(72), Target CHAR(255) PRIMARY KEY Action)'
    )
    foreach ($sql in $schemas) { New-Table $sql }
    foreach ($sequence in @('InstallExecuteSequence', 'InstallUISequence', 'AdminExecuteSequence')) {
        New-Table "CREATE TABLE $sequence (Action CHAR(72) NOT NULL, Condition CHAR(255), Sequence SHORT PRIMARY KEY Action)"
    }

    $version = (Get-Item -LiteralPath $appFile).VersionInfo.ProductVersion.Split('+')[0]
    @{
        ProductCode = '{11FB0AE1-AE64-48F0-8C01-B2C94EF2BA99}'
        UpgradeCode = '{E135DB91-1816-4ED7-B011-D5E36B6452DB}'
        ProductName = 'WallpaperMaster'
        ProductVersion = $version
        ProductLanguage = '1049'
        Manufacturer = 'WallpaperMaster'
        ARPNOMODIFY = '1'
        MSIRESTARTMANAGERCONTROL = 'DisableShutdown'
        SecureCustomProperties = 'INSTALLFOLDER'
    }.GetEnumerator() | ForEach-Object { Add-Row Property @($_.Key, $_.Value) }

    Add-Row RegLocator @('WindowsBuildNumber', 2, 'Software\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber', 18)
    Add-Row AppSearch @('TIMEWALLPAPER_WINDOWS_BUILD', 'WindowsBuildNumber')
    Add-Row LaunchCondition @('Installed OR (VersionNT64 AND TIMEWALLPAPER_WINDOWS_BUILD >= 19044)',
        'WallpaperMaster требует Windows 10 версии 21H2 или новее либо Windows 11. Нужна система x64.')
    Add-Row Directory @('TARGETDIR', $null, 'SourceDir')
    Add-Row Directory @('LocalAppDataFolder', 'TARGETDIR', '.')
    Add-Row Directory @('UserPrograms', 'LocalAppDataFolder', 'Programs')
    Add-Row Directory @('INSTALLFOLDER', 'UserPrograms', 'TIMEWA~1|TimeWallpaper')
    Add-Row Directory @('ProgramMenuFolder', 'TARGETDIR', '.')
    Add-Row Feature @('Main', $null, 'WallpaperMaster', $null, 1, 1, 'INSTALLFOLDER', 0)
    Add-Row Component @('Application', '{6942C86A-BA3D-497E-AD2C-8DD5A428B6E3}', 'INSTALLFOLDER', 256, $null, 'ApplicationExe')
    Add-Row Component @('StartMenu', '{A0D9DFD8-E7E8-4C17-88A2-54C6732FADE0}', 'INSTALLFOLDER', 4, $null, 'InstalledMarker')
    Add-Row FeatureComponents @('Main', 'Application')
    Add-Row FeatureComponents @('Main', 'StartMenu')
    Add-Row Registry @('InstalledMarker', 1, 'Software\TimeWallpaper', 'Installed', '#1', 'StartMenu')
    Add-Row RemoveFile @('LegacyShortcut', 'StartMenu', 'TIMEWA~1.LNK|TimeWallpaper.lnk', 'ProgramMenuFolder', 1)
    Add-Row Shortcut @('StartShortcut', 'ProgramMenuFolder', 'WALLPA~1|WallpaperMaster', 'StartMenu', '[#ApplicationExe]',
        $null, 'WallpaperMaster', $null, $null, $null, 1, 'INSTALLFOLDER', $null, $null, $null, $null)

    $number = 0
    foreach ($entry in $files) {
        $number++
        $fileVersion = if ($entry.Id -eq 'ApplicationExe') { (Get-Item -LiteralPath $appFile).VersionInfo.FileVersion } else { $null }
        Add-Row File @($entry.Id, 'Application', $entry.Name, [int](Get-Item -LiteralPath $entry.Path).Length,
            $fileVersion, $null, 512, $number)
    }
    Add-Row Media @(1, $number, $null, '#payload.cab', $null, $null)

    $costing = [ordered]@{ AppSearch = 50; LaunchConditions = 100; CostInitialize = 800; FileCost = 900; CostFinalize = 1000 }
    $execute = [ordered]@{
        InstallValidate = 1400; InstallInitialize = 1500; ProcessComponents = 1600; UnpublishFeatures = 1800
        RemoveRegistryValues = 2600; RemoveShortcuts = 3200; RemoveFiles = 3500
        InstallFiles = 4000; CreateShortcuts = 4500; WriteRegistryValues = 5000
        RegisterUser = 6000; RegisterProduct = 6100; PublishFeatures = 6300; PublishProduct = 6400; InstallFinalize = 6600
    }
    $admin = [ordered]@{
        InstallValidate = 1400; InstallInitialize = 1500; InstallAdminPackage = 3900; InstallFiles = 4000; InstallFinalize = 6600
    }
    foreach ($action in $costing.GetEnumerator()) {
        Add-Row InstallExecuteSequence @($action.Key, $null, $action.Value)
        Add-Row AdminExecuteSequence @($action.Key, $null, $action.Value)
    }
    Add-Row InstallUISequence @('ExecuteAction', $null, 1300)
    Add-Row CustomAction @('ClearStartup', 82, 'ApplicationExe', '--clear-startup')
    Add-Row InstallExecuteSequence @('ClearStartup', 'Installed AND REMOVE="ALL"', 2550)
    foreach ($action in $execute.GetEnumerator()) {
        Add-Row InstallExecuteSequence @($action.Key, $null, $action.Value)
    }
    foreach ($action in $admin.GetEnumerator()) {
        Add-Row AdminExecuteSequence @($action.Key, $null, $action.Value)
    }

    $stream = Invoke-ComMember $installer 'CreateRecord' 'InvokeMethod' @(2)
    Invoke-ComMember $stream 'StringData' 'SetProperty' @(1, 'payload.cab') | Out-Null
    Invoke-ComMember $stream 'SetStream' 'InvokeMethod' @(2, $cabinet) | Out-Null
    Invoke-Sql 'INSERT INTO _Streams (Name, Data) VALUES (?, ?)' $stream
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($stream)

    $summary = Invoke-ComMember $database 'SummaryInformation' 'GetProperty' @(12)
    try {
        $values = @{
            1 = 1251; 2 = 'Installation Database'; 3 = 'WallpaperMaster'; 4 = 'WallpaperMaster'
            7 = 'x64;1049'; 9 = '{' + [Guid]::NewGuid().ToString().ToUpperInvariant() + '}'
            14 = 500; 15 = 10; 19 = 2
        }
        foreach ($entry in $values.GetEnumerator()) {
            Invoke-ComMember $summary 'Property' 'SetProperty' @($entry.Key, $entry.Value) | Out-Null
        }
        Invoke-ComMember $summary 'Persist' 'InvokeMethod' | Out-Null
    }
    finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($summary) }
    Invoke-ComMember $database 'Commit' 'InvokeMethod' | Out-Null
}
finally {
    if ($null -ne $database) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($database) }
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
}

$result = Join-Path $output "WallpaperMaster-$version-win-x64.msi"
Copy-Item -LiteralPath $tempMsi -Destination $result -Force
Get-ChildItem -LiteralPath $build -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
Remove-Item -LiteralPath $build
Get-Item -LiteralPath $result
