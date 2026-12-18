[CmdletBinding()]
param(
    [string]$Image = "localhost/generic-approval-engine:local",
    [string]$ContainerName = "approval-engine",
    [ValidateRange(1, 65535)]
    [int]$Port = 5080,
    [string]$DataVolume = "approval-engine-demo-data",
    [ValidateSet("SQLite", "PostgreSQL")]
    [string]$DatabaseProvider,
    [switch]$WithPgAdmin,
    [ValidateRange(1, 65535)]
    [int]$PgAdminPort = 5050
)

$ErrorActionPreference = "Stop"
# Podman uses nonzero exit codes for missing objects and database readiness.
$PSNativeCommandUseErrorActionPreference = $false

function Invoke-Podman {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    & podman @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "podman $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Test-PodmanObject {
    param([string]$Kind, [string]$Name)

    & podman $Kind exists $Name
    if ($LASTEXITCODE -eq 0) { return $true }
    if ($LASTEXITCODE -eq 1) { return $false }
    throw "Unable to check Podman $Kind '$Name' (exit code $LASTEXITCODE)."
}

function New-DemoPassword {
    param([string]$Name)

    # Pass only the variable name to Podman. No password in arguments, files or logs.
    $previous = $env:APPROVAL_DEMO_GENERATED_PASSWORD
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $bytes = New-Object byte[] 32
        $rng.GetBytes($bytes)
        $env:APPROVAL_DEMO_GENERATED_PASSWORD = [Convert]::ToBase64String($bytes)
        Invoke-Podman @("secret", "create", "--env", $Name, "APPROVAL_DEMO_GENERATED_PASSWORD")
    }
    finally {
        $env:APPROVAL_DEMO_GENERATED_PASSWORD = $previous
        $rng.Dispose()
    }
}

function Initialize-DemoStorage {
    param([string]$Name, [string]$Secret)

    $volume = "$Name-data"
    $existing = Test-PodmanObject "container" $Name
    if ($existing) {
        $owner = Invoke-Podman @("container", "inspect", "--format", "{{.Config.Labels.approval_engine_demo}}", $Name)
        if ($owner -ne $ContainerName) { throw "Container '$Name' is not managed by this script." }
    }
    if (-not (Test-PodmanObject "secret" $Secret)) {
        if ($existing -or (Test-PodmanObject "volume" $volume)) {
            throw "Restore the original Podman secret '$Secret' for '$volume' before redeploying."
        }
        New-DemoPassword $Secret
    }
}

function Start-DemoPostgres {
    param([string]$Name, [string]$Network, [string]$Secret)

    Initialize-DemoStorage $Name $Secret
    if (-not (Test-PodmanObject "network" $Network)) {
        Invoke-Podman @("network", "create", $Network)
    }
    if (Test-PodmanObject "container" $Name) {
        Invoke-Podman @("start", $Name)
    }
    else {
        Invoke-Podman @(
            "run", "--detach", "--name", $Name, "--restart=unless-stopped",
            "--label", "approval_engine_demo=$ContainerName", "--network", $Network,
            "-v", "$Name-data:/var/lib/postgresql/data",
            "-e", "POSTGRES_DB=approval_demo", "-e", "POSTGRES_USER=approval_demo",
            "--secret", "$Secret,type=env,target=POSTGRES_PASSWORD",
            "docker.io/library/postgres:17-alpine"
        )
    }

    # TCP is unavailable during the image's temporary initialization server.
    for ($i = 0; $i -lt 60; $i++) {
        & podman exec $Name pg_isready -q -h 127.0.0.1 -U approval_demo -d approval_demo
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep -Seconds 1
    }
    throw "PostgreSQL is not ready. Check 'podman logs $Name'. The application was not replaced."
}

function Start-DemoPgAdmin {
    param([string]$Name, [string]$Network, [string]$Database)

    $password = "$Name-password"
    $servers = "$Name-servers"
    Initialize-DemoStorage $Name $password

    # Podman mounts the registration inside its VM, even with a Windows client.
    # pgAdmin imports it on the first launch. The database password stays separate.
    if (-not (Test-PodmanObject "secret" $servers)) {
        $registration = @{ Servers = @{ "1" = @{
            Name = "Approval Engine"
            Group = "Servers"
            Host = $Database
            Port = 5432
            MaintenanceDB = "approval_demo"
            Username = "approval_demo"
            ConnectionParameters = @{ sslmode = "prefer" }
        } } }
        $registration | ConvertTo-Json -Depth 5 -Compress | podman secret create $servers -
        if ($LASTEXITCODE -ne 0) { throw "Could not register the PostgreSQL server for pgAdmin." }
    }

    Invoke-Podman @(
        "run", "--detach", "--replace", "--name", $Name, "--restart=unless-stopped",
        "--label", "approval_engine_demo=$ContainerName", "--network", $Network,
        "-p", ("127.0.0.1:{0}:5050" -f $PgAdminPort),
        "-v", "$Name-data:/var/lib/pgadmin",
        "-e", "PGADMIN_LISTEN_PORT=5050", "-e", "PGADMIN_DISABLE_POSTFIX=1",
        "-e", "PGADMIN_DEFAULT_EMAIL=admin@example.com",
        "--secret", "$password,type=env,target=PGADMIN_DEFAULT_PASSWORD",
        "--secret", "$servers,type=mount,target=servers.json,uid=5050,mode=0444",
        "-e", "PGADMIN_SERVER_JSON_FILE=/run/secrets/servers.json",
        "docker.io/dpage/pgadmin4:9.20.0"
    )

    Wait-DemoEndpoint $Name "http://127.0.0.1:$PgAdminPort/misc/ping" "PING"
}

function Wait-DemoEndpoint {
    param([string]$Name, [string]$Uri, [string]$ExpectedText)

    # Podman may accept a connection before the service starts listening.
    $deadline = (Get-Date).AddSeconds(90)
    do {
        try {
            $response = Invoke-WebRequest -UseBasicParsing -Uri $Uri -TimeoutSec 3
            if ($response.StatusCode -eq 200 -and
                (-not $ExpectedText -or $response.Content.Trim() -eq $ExpectedText)) {
                return
            }
        }
        catch {
            # Retry connection resets and refusals during container startup.
        }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $deadline)
    throw "$Name did not respond at $Uri. Check 'podman logs $Name'."
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repositoryRoot
try {
    if ($PSBoundParameters.ContainsKey("DataVolume")) {
        if ($DatabaseProvider -eq "PostgreSQL") {
            throw "-DataVolume is for SQLite only. PostgreSQL uses $ContainerName-postgres-data."
        }
        $DatabaseProvider = "SQLite"
    }
    if (-not $DatabaseProvider) {
        $DatabaseProvider = "PostgreSQL"
        if (Test-PodmanObject "volume" $DataVolume) {
            # Keep legacy installations on SQLite unless the user already switched.
            $current = $null
            if (Test-PodmanObject "container" $ContainerName) {
                $current = Invoke-Podman @("container", "inspect", "--format", "{{.Config.Labels.approval_engine_provider}}", $ContainerName)
            }
            if ($current -ne "PostgreSQL") {
                $DatabaseProvider = "SQLite"
                Write-Host "Keeping SQLite volume '$DataVolume'. Use -DatabaseProvider PostgreSQL for a separate sandbox. The SQLite volume will be preserved and its data will not be copied."
            }
        }
    }
    if ($WithPgAdmin) {
        if ($DatabaseProvider -ne "PostgreSQL") {
            throw "pgAdmin requires -DatabaseProvider PostgreSQL. Your SQLite volume will stay separate."
        }
        if ($PgAdminPort -eq $Port) { throw "Choose different ports for -PgAdminPort and -Port." }
    }
    Invoke-Podman @("build", "-t", $Image, "-f", "Containerfile", ".")
    $run = @(
        "run",
        "--detach",
        "--replace",
        "--name", $ContainerName,
        "--label", "approval_engine_provider=$DatabaseProvider",
        "-p", ("127.0.0.1:{0}:8080" -f $Port),
        "-e", "Approval__Mode=Demo"
    )
    if ($DatabaseProvider -eq "PostgreSQL") {
        $database = "$ContainerName-postgres"
        $network = "$database-net"
        $secret = "$database-password"
        Start-DemoPostgres $database $network $secret
        if ($WithPgAdmin) {
            Start-DemoPgAdmin "$ContainerName-pgadmin" $network $database
        }
        # Npgsql reads PGPASSWORD when Password is omitted from the connection string.
        $run += @(
            "--network", $network, "--restart=unless-stopped",
            "--secret", "$secret,type=env,target=PGPASSWORD",
            "-e", "Approval__DatabaseProvider=PostgreSQL",
            "-e", "ConnectionStrings__DemoApproval=Host=$database;Database=approval_demo;Username=approval_demo"
        )
    }
    else {
        $run += @(
            "-v", "${DataVolume}:/data",
            "-e", "ConnectionStrings__DemoApproval=Data Source=/data/approval-demo.db"
        )
    }
    Invoke-Podman ($run + $Image)
    if ($WithPgAdmin) {
        Wait-DemoEndpoint $ContainerName "http://127.0.0.1:$Port/api/schemas"
        Write-Host "pgAdmin http://127.0.0.1:$PgAdminPort  (admin@example.com)"
        Write-Host "Initial pgAdmin password command: podman exec $ContainerName-pgadmin printenv PGADMIN_DEFAULT_PASSWORD"
        Write-Host "Open Servers > Approval Engine. Database password command: podman exec $database printenv POSTGRES_PASSWORD"
    }
}
finally {
    Pop-Location
}

Write-Output ("Approval Engine ({0}) redeployed at http://127.0.0.1:{1}" -f $DatabaseProvider, $Port)
