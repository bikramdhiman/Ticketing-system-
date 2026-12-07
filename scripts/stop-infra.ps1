# Stops what start-infra.ps1 started. LocalDB is left alone: it shuts itself down when idle.
. "$PSScriptRoot\infra-common.ps1"

if (Test-Port 5672) { & "$RabbitSbin\rabbitmqctl.bat" shutdown | Out-Null }

foreach ($file in Get-ChildItem $PidDir -Filter *.pid -ErrorAction SilentlyContinue) {
    $id = [int](Get-Content $file.FullName)
    # Only kill the process if it is still one of ours: Windows reuses process ids.
    $process = Get-CimInstance Win32_Process -Filter "ProcessId=$id"
    if ($process -and $process.CommandLine -like "*$Infra*") { taskkill /PID $id /T /F | Out-Null }
    Remove-Item $file.FullName
}
'stopped'
