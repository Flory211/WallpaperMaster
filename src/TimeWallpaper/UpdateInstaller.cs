using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TimeWallpaper;

internal static class UpdateInstaller
{
    private const string ProductCode = "{11FB0AE1-AE64-48F0-8C01-B2C94EF2BA99}";
    private const int InstalledProduct = 5;

    internal static bool IsInstalled => string.Equals(Environment.ProcessPath, InstalledPath, StringComparison.OrdinalIgnoreCase)
        && MsiQueryProductState(ProductCode) == InstalledProduct;

    private static string InstalledPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "TimeWallpaper", "TimeWallpaper.exe");

    internal static void Start(DownloadedUpdate update, bool background)
    {
        if (!IsInstalled)
            throw new InvalidOperationException("Обновлять можно установленную копию WallpaperMaster.");

        var systemDirectory = Environment.SystemDirectory;
        var start = new ProcessStartInfo(Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = systemDirectory
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(InstallScript)));
        using var parent = Process.GetCurrentProcess();
        start.Environment["WALLPAPERMASTER_PARENT_PID"] = parent.Id.ToString(CultureInfo.InvariantCulture);
        start.Environment["WALLPAPERMASTER_PARENT_STARTED"] = parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
        start.Environment["WALLPAPERMASTER_MSI"] = update.Path;
        start.Environment["WALLPAPERMASTER_SHA256"] = update.Sha256;
        start.Environment["WALLPAPERMASTER_EXE"] = InstalledPath;
        start.Environment["WALLPAPERMASTER_BACKGROUND"] = background ? "--background" : "";

        using var helper = Process.Start(start) ?? throw new Win32Exception("Не удалось запустить помощник обновления.");
        update.HandedOff = true;
    }

    [DllImport("msi.dll", EntryPoint = "MsiQueryProductStateW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiQueryProductState(string productCode);

    // Paths and the expected digest are passed as data in the child process environment.
    private const string InstallScript = """
        $ErrorActionPreference = 'Stop'
        $parentExited = $false
        $message = $null
        $msi = $env:WALLPAPERMASTER_MSI
        $exe = $env:WALLPAPERMASTER_EXE
        try {
            $parent = Get-Process -Id ([int]$env:WALLPAPERMASTER_PARENT_PID) -ErrorAction SilentlyContinue
            if ($null -ne $parent) {
                try {
                    if (-not $parent.HasExited -and $parent.StartTime.ToUniversalTime().Ticks -eq [long]$env:WALLPAPERMASTER_PARENT_STARTED) {
                        if (-not $parent.WaitForExit(30000)) { throw 'WallpaperMaster не закрылся вовремя.' }
                    }
                }
                catch [InvalidOperationException] { if (-not $parent.HasExited) { throw } }
            }
            $parentExited = $true

            # Keep the verified file open for reading throughout the installer run.
            $stream = [IO.File]::Open($msi, 'Open', 'Read', 'Read')
            try {
                $sha = [Security.Cryptography.SHA256]::Create()
                try { $digest = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
                finally { $sha.Dispose() }
                if ($digest -cne $env:WALLPAPERMASTER_SHA256) { throw 'Проверка SHA-256 установщика не пройдена.' }

                $installer = [IO.Path]::Combine([Environment]::SystemDirectory, 'msiexec.exe')
                $arguments = '/i "' + $msi + '" REINSTALL=ALL REINSTALLMODE=vomus /qn /norestart'
                $result = Start-Process -FilePath $installer -ArgumentList $arguments -PassThru -Wait
                switch ($result.ExitCode) {
                    0 { }
                    3010 { $message = 'Обновление установлено. Чтобы завершить его, перезагрузи Windows.' }
                    default { throw ('Код Windows Installer: ' + $result.ExitCode) }
                }
            }
            finally { $stream.Dispose() }
        }
        catch { $message = 'Не удалось установить обновление WallpaperMaster. ' + $_.Exception.Message }
        finally {
            try { [IO.File]::Delete($msi); [IO.Directory]::Delete([IO.Path]::GetDirectoryName($msi)) }
            catch { }
            if ($parentExited) {
                try {
                    $restart = [Diagnostics.ProcessStartInfo]::new($exe)
                    $restart.UseShellExecute = $false
                    $restart.WorkingDirectory = [IO.Path]::GetDirectoryName($exe)
                    $restart.Arguments = $env:WALLPAPERMASTER_BACKGROUND
                    if ($message) { $restart.Arguments += ' --skip-startup-update-check' }
                    [Diagnostics.Process]::Start($restart).Dispose()
                }
                catch { $message = ($message + ' Не удалось снова запустить WallpaperMaster.').Trim() }
            }
        }
        if ($message) {
            Add-Type -AssemblyName System.Windows.Forms
            [void][Windows.Forms.MessageBox]::Show($message, 'WallpaperMaster')
        }
        """;
}
