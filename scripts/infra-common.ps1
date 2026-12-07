# Shared settings for start-infra.ps1 and stop-infra.ps1. Everything listens on 127.0.0.1 only.
$ErrorActionPreference = 'Stop'

$Infra = Join-Path (Split-Path $PSScriptRoot) '.infra'
$LogDir = Join-Path $Infra 'logs'
$PidDir = Join-Path $Infra 'run'
$RabbitSbin = Join-Path $Infra 'rabbitmq\rabbitmq_server-4.4.1\sbin'

$env:JAEGER_LISTEN_HOST = '127.0.0.1'
$env:ERLANG_HOME =Join-Path $Infra 'erlang'
$env:ERL_EPMD_ADDRESS = '127.0.0.1'
$env:RABBITMQ_BASE = Join-Path $Infra 'data\rabbitmq'
$env:RABBITMQ_NODENAME = 'rabbit@localhost'
$env:RABBITMQ_SERVER_ADDITIONAL_ERL_ARGS = '-kernel inet_dist_use_interface {127,0,0,1}'

function Test-Port([int]$Port) {
    $client = New-Object Net.Sockets.TcpClient
    try { $client.Connect('127.0.0.1', $Port); return $true }
    catch { return $false }
    finally { $client.Close() }
}
