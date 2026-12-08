param(
    [Parameter(Mandatory = $true)]
    [string]$PackagePath,
    [string]$InstallPath = "C:\Program Files\7Pi\ChatService",
    [Parameter(Mandatory = $true)]
    [string]$TlsThumbprint,
    [int]$Port = 5443,
    # Networks allowed through the firewall: the server's own subnet plus the branch office
    # reached over the IPsec tunnel.
    [string[]]$AllowedRemoteAddresses = @("LocalSubnet", "172.16.0.0/24"),
    # Reverse proxies allowed to pass on the visitor's real address. Internet access
    # (https://chat.7pi.in:8443) goes through nginx on 10.10.1.156, which forwards to this service.
    # Use -TrustedProxies @() if there is no proxy.
    [string[]]$TrustedProxies = @("10.10.1.156"),
    # Firebase service-account JSON for mobile push notifications. Leave empty to keep push off.
    # The file is locked down to Administrators, SYSTEM and Network Service (the service account).
    [string]$FcmServiceAccountFile = ""
)

$ErrorActionPreference = "Stop"
$serviceName = "SevenPiChatService"
$resolvedPackagePath = [IO.Path]::GetFullPath($PackagePath)
$resolvedInstallPath = [IO.Path]::GetFullPath($InstallPath)
$allowedInstallRoot = [IO.Path]::GetFullPath("C:\Program Files\7Pi") + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedInstallPath.StartsWith($allowedInstallRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "InstallPath must stay under C:\Program Files\7Pi."
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this installer from an elevated PowerShell prompt."
}

$serviceExecutable = Join-Path $resolvedPackagePath "SevenPi.ChatService.exe"
if (-not (Test-Path -LiteralPath $serviceExecutable)) {
    throw "The published service executable was not found in PackagePath."
}
foreach ($secretName in @("mysql-chat-app.dpapi", "employee-db.dpapi")) {
    if (-not (Test-Path -LiteralPath (Join-Path "C:\ProgramData\SevenPi\Chat" $secretName))) {
        throw "The required protected credential is missing: $secretName"
    }
}

$normalizedThumbprint = $TlsThumbprint.Replace(" ", "")
$certificate = Get-ChildItem -LiteralPath "Cert:\LocalMachine\My\$normalizedThumbprint" -ErrorAction SilentlyContinue
$hasServerAuth = $certificate -and @($certificate.Extensions | Where-Object {
    $_.Oid.Value -eq "2.5.29.37" -and $_.Format($false).Contains("1.3.6.1.5.5.7.3.1")
}).Count -gt 0
$hasIpSan = $certificate -and $certificate.DnsNameList.Unicode -contains "10.10.1.153"
if ($null -eq $certificate -or -not $certificate.HasPrivateKey -or $certificate.NotBefore -gt (Get-Date) -or $certificate.NotAfter -le (Get-Date) -or -not $hasServerAuth -or -not $hasIpSan) {
    throw "The TLS certificate must be current, include a private key and server-auth usage, and contain the 10.10.1.153 IP subject alternative name."
}
$privateKey = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($certificate)
if ($privateKey -is [Security.Cryptography.RSACng]) {
    $privateKeyPath = Join-Path $env:ProgramData ("Microsoft\Crypto\Keys\" + $privateKey.Key.UniqueName)
}
elseif ($privateKey -is [Security.Cryptography.RSACryptoServiceProvider]) {
    $privateKeyPath = Join-Path $env:ProgramData ("Microsoft\Crypto\RSA\MachineKeys\" + $privateKey.CspKeyContainerInfo.UniqueKeyContainerName)
}
else {
    throw "The chat TLS certificate must use an RSA machine key that Windows can grant to Network Service."
}
if (-not (Test-Path -LiteralPath $privateKeyPath)) {
    throw "The TLS certificate private key file could not be located."
}

New-Item -ItemType Directory -Path (Split-Path -Parent $resolvedInstallPath) -Force | Out-Null
$existingService = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existingService) {
    if ($existingService.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
        try {
            (Get-Service -Name $serviceName).WaitForStatus("Stopped", [TimeSpan]::FromSeconds(30))
        }
        catch {
            Write-Warning "The chat service is slow to stop; ending its process."
        }
    }

    # A slow shutdown keeps the service files locked: make sure the process is really gone.
    $serviceProcessId = (Get-CimInstance Win32_Service -Filter "Name='$serviceName'").ProcessId
    if ($serviceProcessId -gt 0) {
        Stop-Process -Id $serviceProcessId -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }

    $backupPath = "$resolvedInstallPath.previous.$(Get-Date -Format 'yyyyMMddHHmmss')"
    if (Test-Path -LiteralPath $resolvedInstallPath) {
        for ($attempt = 1; ; $attempt++) {
            try {
                Move-Item -LiteralPath $resolvedInstallPath -Destination $backupPath -ErrorAction Stop
                break
            }
            catch {
                if ($attempt -ge 5) {
                    # Never leave chat down: put the old version back in service before giving up.
                    Start-Service -Name $serviceName -ErrorAction SilentlyContinue
                    throw "Could not replace $resolvedInstallPath. Close any window or program using files in that folder and run the installer again. The previous chat service version has been restarted. ($($_.Exception.Message))"
                }
                Start-Sleep -Seconds 3
            }
        }
    }
}

try {
    New-Item -ItemType Directory -Path $resolvedInstallPath -Force | Out-Null
    Copy-Item -Path (Join-Path $resolvedPackagePath "*") -Destination $resolvedInstallPath -Recurse -Force
    & icacls.exe $resolvedInstallPath /grant "*S-1-5-20:(OI)(CI)RX" /T /C | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not grant Network Service access to the installed service files."
    }

    if (-not $existingService) {
        $binaryPath = Join-Path $resolvedInstallPath "SevenPi.ChatService.exe"
        & sc.exe create $serviceName binPath= "`"$binaryPath`"" start= auto obj= "NT AUTHORITY\NetworkService" | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Could not register the chat service with Windows."
        }
    }
    else {
        $binaryPath = Join-Path $resolvedInstallPath "SevenPi.ChatService.exe"
        & sc.exe config $serviceName binPath= "`"$binaryPath`"" start= auto obj= "NT AUTHORITY\NetworkService" | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Could not update the Windows service configuration."
        }
    }

    & icacls.exe $privateKeyPath /grant "*S-1-5-20:R" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not grant Network Service access to the TLS certificate private key."
    }

    # Chat file attachments are stored here; the service (Network Service) must be able to write them.
    $attachmentRoot = "C:\ProgramData\SevenPi\ChatAttachments"
    New-Item -ItemType Directory -Path $attachmentRoot -Force | Out-Null
    & icacls.exe $attachmentRoot /grant "*S-1-5-20:(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not grant Network Service access to the chat attachment folder."
    }

    $serviceEnvironment = @(
        "SEVENPI_CHAT_TLS_THUMBPRINT=$normalizedThumbprint",
        "SEVENPI_CHAT_PORT=$Port",
        "SEVENPI_CHAT_TRUSTED_PROXIES=$($TrustedProxies -join ',')")
    if (-not [string]::IsNullOrWhiteSpace($FcmServiceAccountFile)) {
        $resolvedFcmFile = [IO.Path]::GetFullPath($FcmServiceAccountFile)
        if (-not (Test-Path -LiteralPath $resolvedFcmFile -PathType Leaf)) {
            throw "The Firebase service-account file was not found: $resolvedFcmFile"
        }
        & icacls.exe $resolvedFcmFile /inheritance:r /grant:r "*S-1-5-32-544:F" "*S-1-5-18:F" "*S-1-5-20:R" | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Could not restrict access to the Firebase service-account file."
        }
        $serviceEnvironment += "SEVENPI_CHAT_FCM_SERVICE_ACCOUNT=$resolvedFcmFile"
    }

    $serviceRegistryPath = "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName"
    New-ItemProperty -Path $serviceRegistryPath -Name Environment -PropertyType MultiString `
        -Value $serviceEnvironment -Force | Out-Null
    # The proxy must always get through, even if it sits outside the local subnet.
    $AllowedRemoteAddresses = @($AllowedRemoteAddresses) + @($TrustedProxies) | Select-Object -Unique
    $firewallRule = Get-NetFirewallRule -DisplayName "7Pi Chat Service HTTPS" -ErrorAction SilentlyContinue
    if (-not $firewallRule) {
        New-NetFirewallRule -DisplayName "7Pi Chat Service HTTPS" -Direction Inbound -Action Allow `
            -Protocol TCP -LocalPort $Port -RemoteAddress $AllowedRemoteAddresses -Profile Any | Out-Null
    }
    else {
        # Keep an existing rule in step with the allowed networks and port.
        $firewallRule | Set-NetFirewallRule -Direction Inbound -Action Allow -Profile Any -Enabled True
        $firewallRule | Get-NetFirewallPortFilter | Set-NetFirewallPortFilter -Protocol TCP -LocalPort $Port
        $firewallRule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedRemoteAddresses
    }

    Start-Service -Name $serviceName
    (Get-Service -Name $serviceName).WaitForStatus("Running", [TimeSpan]::FromSeconds(30))
    Write-Host "7Pi Chat Service is running on HTTPS port $Port."
}
catch {
    if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
        Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    }
    if ($backupPath -and (Test-Path -LiteralPath $backupPath)) {
        if (Test-Path -LiteralPath $resolvedInstallPath) {
            Remove-Item -LiteralPath $resolvedInstallPath -Recurse -Force
        }
        Move-Item -LiteralPath $backupPath -Destination $resolvedInstallPath
    }
    throw
}
