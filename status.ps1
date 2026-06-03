param(
    [int[]]$Ports = @(5678, 5005)
)

Write-Host "=== LIS Runtime Status ==="
Write-Host ("Timestamp: {0}" -f (Get-Date))
Write-Host ""

Write-Host "1) Running LIS DLL Processes"
$lisProcs = Get-CimInstance Win32_Process |
    Where-Object { $_.CommandLine -match 'UniversaLIS.dll|Winglo-LIS.dll|REST-LIS.dll' } |
    Select-Object ProcessId, Name, CommandLine

if ($lisProcs) {
    $lisProcs | Format-Table -AutoSize
} else {
    Write-Host "No LIS DLL processes found."
}

Write-Host ""
Write-Host "2) Listening Ports"
$listeners = Get-NetTCPConnection -State Listen |
    Where-Object { $Ports -contains $_.LocalPort } |
    Select-Object LocalAddress, LocalPort, OwningProcess, State

if ($listeners) {
    $listeners | Sort-Object LocalPort | Format-Table -AutoSize
} else {
    Write-Host ("No listeners found on ports: {0}" -f ($Ports -join ", "))
}

Write-Host ""
Write-Host "3) Active TCP Sessions (for LIS ports)"
$sessions = Get-NetTCPConnection |
    Where-Object { ($Ports -contains $_.LocalPort) -or ($Ports -contains $_.RemotePort) } |
    Select-Object LocalAddress, LocalPort, RemoteAddress, RemotePort, State, OwningProcess

if ($sessions) {
    $sessions | Sort-Object LocalPort, RemotePort | Format-Table -AutoSize
} else {
    Write-Host ("No active TCP sessions for ports: {0}" -f ($Ports -join ", "))
}

Write-Host ""
Write-Host "Done."
