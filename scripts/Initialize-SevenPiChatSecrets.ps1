param(
    [string]$SecretDirectory = "C:\ProgramData\SevenPi\Chat"
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Security

function ConvertTo-PlainText([Security.SecureString]$Value) {
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    }
}

function Write-MachineProtectedJson([string]$Path, [object]$Value) {
    $json = $Value | ConvertTo-Json -Compress
    $plainBytes = [Text.Encoding]::UTF8.GetBytes($json)
    try {
        $protectedBytes = [Security.Cryptography.ProtectedData]::Protect(
            $plainBytes,
            $null,
            [Security.Cryptography.DataProtectionScope]::LocalMachine)
        [IO.File]::WriteAllBytes($Path, $protectedBytes)
    }
    finally {
        [Array]::Clear($plainBytes, 0, $plainBytes.Length)
    }
}

New-Item -ItemType Directory -Path $SecretDirectory -Force | Out-Null
$chatSecretPath = Join-Path $SecretDirectory "mysql-chat-app.dpapi"
$chatPassword = $null
$employeeConnectionString = $null
try {
    if (Test-Path -LiteralPath $chatSecretPath) {
        $existingCipher = [IO.File]::ReadAllBytes($chatSecretPath)
        $existingPlain = [Security.Cryptography.ProtectedData]::Unprotect(
            $existingCipher,
            $null,
            [Security.Cryptography.DataProtectionScope]::LocalMachine)
        try {
            $existingSecret = [Text.Encoding]::UTF8.GetString($existingPlain) | ConvertFrom-Json
            if ($existingSecret.Database -ne "sevenpi_chat" -or $existingSecret.Username -ne "sevenpi_chat_app") {
                throw "The existing MySQL chat credential has unexpected database or user values."
            }
            $chatPassword = [string]$existingSecret.Password
        }
        finally {
            [Array]::Clear($existingPlain, 0, $existingPlain.Length)
        }
    }
    else {
        $chatPassword = ConvertTo-PlainText (Read-Host "MySQL password for sevenpi_chat_app" -AsSecureString)
    }

    $employeeConnectionString = ConvertTo-PlainText (Read-Host "aes_datastore employee database connection string (TLS required)" -AsSecureString)
    if ([string]::IsNullOrWhiteSpace($chatPassword) -or [string]::IsNullOrWhiteSpace($employeeConnectionString)) {
        throw "Both service credentials are required."
    }

    if (-not (Test-Path -LiteralPath $chatSecretPath)) {
        Write-MachineProtectedJson $chatSecretPath ([ordered]@{
            Version = 1
            Database = "sevenpi_chat"
            Username = "sevenpi_chat_app"
            Host = "127.0.0.1"
            Port = 3306
            Password = $chatPassword
        })
    }
    Write-MachineProtectedJson (Join-Path $SecretDirectory "employee-db.dpapi") ([ordered]@{
        Version = 1
        ConnectionString = $employeeConnectionString
    })

    & icacls.exe $SecretDirectory /inheritance:r /grant:r `
        "*S-1-5-18:(OI)(CI)F" `
        "*S-1-5-32-544:(OI)(CI)F" `
        "*S-1-5-20:(OI)(CI)RX" /T /C | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not secure the chat service credentials directory (icacls exit $LASTEXITCODE)."
    }
    Write-Host "Encrypted chat service credentials written to $SecretDirectory"
}
finally {
    $chatPassword = $null
    $employeeConnectionString = $null
    $existingSecret = $null
}
