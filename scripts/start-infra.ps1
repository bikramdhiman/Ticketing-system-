# Starts LocalDB, Garnet (Redis), RabbitMQ, Jaeger and smtp4dev. Safe to run twice.
. "$PSScriptRoot\infra-common.ps1"

New-Item -ItemType Directory -Force $LogDir, $PidDir, $env:RABBITMQ_BASE | Out-Null

sqllocaldb start MSSQLLocalDB | Out-Null

$rabbitConfig = Join-Path $env:RABBITMQ_BASE 'rabbitmq.conf'
Set-Content $rabbitConfig -Encoding ascii -Value @'
listeners.tcp.default = 127.0.0.1:5672
management.tcp.ip = 127.0.0.1
management.tcp.port = 15672
'@
Set-Content (Join-Path $env:RABBITMQ_BASE 'enabled_plugins') -Encoding ascii -Value '[rabbitmq_management].'

function Start-Server($Name, $Port, $Exe, $Arguments) {
    if (Test-Port $Port) { "$Name already running on port $Port"; return }
    $options = @{
        FilePath               = $Exe
        WorkingDirectory       = $Infra
        WindowStyle            = 'Hidden'
        PassThru               = $true
        RedirectStandardOutput = Join-Path $LogDir "$Name.out.log"
        RedirectStandardError  = Join-Path $LogDir "$Name.err.log"
    }
    if ($Arguments) { $options.ArgumentList = $Arguments }
    $process = Start-Process @options
    Set-Content (Join-Path $PidDir "$Name.pid") $process.Id
}

$servers = @(
    @{ Name = 'garnet'; Port = 6379; Exe = "$Infra\dotnet-tools\garnet-server.exe"; Args = @('--bind', '127.0.0.1', '--port', '6379', '--lua', '--lua-transaction-mode') }
    @{ Name = 'rabbitmq'; Port = 5672; Exe = "$RabbitSbin\rabbitmq-server.bat"; Args = $null }
    @{ Name = 'jaeger'; Port = 16686; Exe = "$Infra\jaeger\jaeger-2.23.0-windows-amd64\jaeger.exe"; Args = @('--set=extensions.jaeger_query.http.endpoint=127.0.0.1:16686', '--set=extensions.jaeger_query.grpc.endpoint=127.0.0.1:16685') }
    @{ Name = 'smtp4dev'; Port = 5080; Exe = "$Infra\dotnet-tools\smtp4dev.cmd"; Args = @('--urls=http://127.0.0.1:5080', '--smtpport=2525', '--bindaddress=127.0.0.1', '--disableipv6=true', '--imapport=""', '--pop3port=""', '--db=""') }
)
foreach ($s in $servers) { Start-Server $s.Name $s.Port $s.Exe $s.Args }

$deadline = (Get-Date).AddSeconds(90)
foreach ($s in $servers) {
    while (-not (Test-Port $s.Port) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
    if (Test-Port $s.Port) { "$($s.Name): up on port $($s.Port)" }
    else { "$($s.Name): NOT UP, see $LogDir\$($s.Name).*.log" }
}
