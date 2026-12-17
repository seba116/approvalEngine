[CmdletBinding()]
param(
    [string]$Image = "localhost/generic-approval-engine:local",
    [string]$ContainerName = "approval-engine",
    [ValidateRange(1, 65535)]
    [int]$Port = 5080,
    [string]$DataVolume = "approval-engine-demo-data"
)

$ErrorActionPreference = "Stop"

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

$repositoryRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repositoryRoot
try {
    Invoke-Podman @("build", "-t", $Image, "-f", "Containerfile", ".")
    Invoke-Podman @(
        "run",
        "--detach",
        "--replace",
        "--name", $ContainerName,
        "-p", ("127.0.0.1:{0}:8080" -f $Port),
        "-v", ("{0}:/data" -f $DataVolume),
        "-e", "Approval__Mode=Demo",
        "-e", "ConnectionStrings__DemoApproval=Data Source=/data/approval-demo.db",
        $Image
    )
}
finally {
    Pop-Location
}

Write-Output ("Approval Engine redeployed at http://127.0.0.1:{0}" -f $Port)
