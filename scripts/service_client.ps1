param(
    [Parameter(Mandatory = $true)]
    [string]$Operation,

    [string]$Payload = '{}'
)

$pipeName = 'KillSwitchSupervisorPipe'
$client = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut)
$client.Connect(5000)

try
{
    $request = [PSCustomObject]@{
        request_id = [Guid]::NewGuid().Guid.Replace('-', '')
        operation = $Operation
        payload = $Payload | ConvertFrom-Json
    }

    $writer = New-Object System.IO.StreamWriter($client, [System.Text.Encoding]::UTF8)
    $writer.AutoFlush = $true
    $writer.WriteLine((ConvertTo-Json $request -Compress))

    $reader = New-Object System.IO.StreamReader($client, [System.Text.Encoding]::UTF8)
    $responseLine = $reader.ReadLine()
    if ($responseLine) {
        Write-Output $responseLine
    }
}
finally
{
    $client.Dispose()
}
