# Fake ArduPilot SITL for testing ArduPilotBridge without ArduPilot.
# Sends 40-byte JSON-backend servo packets to 127.0.0.1:9002 in lockstep (next packet only after
# a reply), exactly like SITL, and prints the measured rate plus the latest state reply.
#
#   powershell -ExecutionPolicy Bypass -File Docs\fake_sitl.ps1                 # neutral, 10 s
#   powershell -ExecutionPolicy Bypass -File Docs\fake_sitl.ps1 -Throttle 1700 -Steer 1600 -Seconds 20
#   ... -Repeat      also resends every 50th frame unchanged, to exercise the cached-reply path
#   ... -Disarmed    throttle pulse 0 (what a disarmed Rover sends with MOT_SAFE_DISARM=1)
#   ... -Gap         skips one frame number after 3 s: Forge must PAUSE with a sequence-gap fault
#
# In Forge: F7 allows ArduPilot to drive. Without it the vehicle stays braked whatever this sends.
param(
    [int]$Steer = 1500,
    [int]$Throttle = 1500,
    [int]$Seconds = 10,
    [int]$FrameRate = 400,
    [switch]$Repeat,
    [switch]$Disarmed,
    [switch]$Gap
)
if ($Disarmed) { $Throttle = 0 }
$gapDone = $false

$udp = New-Object System.Net.Sockets.UdpClient(0)
$udp.Client.ReceiveTimeout = 2000
$target = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Loopback, 9002)
$from = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)

function Packet([uint32]$frame) {
    $b = New-Object byte[] 40
    [BitConverter]::GetBytes([uint16]18458).CopyTo($b, 0)
    [BitConverter]::GetBytes([uint16]$FrameRate).CopyTo($b, 2)
    [BitConverter]::GetBytes([uint32]$frame).CopyTo($b, 4)
    [BitConverter]::GetBytes([uint16]$Steer).CopyTo($b, 8)        # channel 1
    [BitConverter]::GetBytes([uint16]$Throttle).CopyTo($b, 12)    # channel 3
    return ,$b
}

Write-Host "Fake SITL -> 127.0.0.1:9002  steer=$Steer throttle=$Throttle for $Seconds s. Launch Forge with ARDUPILOT on first."
$sw = [Diagnostics.Stopwatch]::StartNew()
[uint32]$frame = 0; $replies = 0; $timeouts = 0; $lastTs = -1.0; $nonIncreasing = 0; $last = ""
$windowStart = 0.0; $windowReplies = 0

while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
    $frame++
    if ($Gap -and -not $gapDone -and $sw.Elapsed.TotalSeconds -gt 3) { $frame++; $gapDone = $true; Write-Host "  skipped a frame number - Forge should now show PAUSED - FAULT" -ForegroundColor Yellow }
    $p = Packet $frame
    [void]$udp.Send($p, $p.Length, $target)
    try {
        $r = $udp.Receive([ref]$from)
        $replies++; $windowReplies++
        $last = [Text.Encoding]::ASCII.GetString($r).Trim()
        $ts = [double](($last | ConvertFrom-Json).timestamp)
        if ($ts -le $lastTs) { $nonIncreasing++ }
        $lastTs = $ts
        if ($Repeat -and ($frame % 50 -eq 0)) {          # same frame again: expect the identical reply
            [void]$udp.Send($p, $p.Length, $target)
            $r2 = $udp.Receive([ref]$from)
            if ([Text.Encoding]::ASCII.GetString($r2).Trim() -ne $last) { Write-Host "  repeat frame $frame got a DIFFERENT reply" -ForegroundColor Red }
        }
    } catch { $timeouts++ }

    $t = $sw.Elapsed.TotalSeconds
    if ($t - $windowStart -ge 1.0) {
        Write-Host ("{0,5:F1} s  {1,5:F1} Hz   frames {2}  timeouts {3}  non-increasing timestamps {4}" -f $t, ($windowReplies / ($t - $windowStart)), $frame, $timeouts, $nonIncreasing)
        $windowStart = $t; $windowReplies = 0
    }
}

$udp.Close()
Write-Host "`nLast reply:`n$last"
if ($last) {
    $j = $last | ConvertFrom-Json
    Write-Host ("quaternion [w,x,y,z] = {0}   (level + facing north = [1,0,0,0])" -f ($j.quaternion -join ', '))
    Write-Host ("accel_body          = {0}   (at rest ~ [0,0,-9.81])" -f ($j.imu.accel_body -join ', '))
}
