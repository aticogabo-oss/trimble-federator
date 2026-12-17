param(
    [Parameter(Mandatory = $true)]
    [string]$GitHubUser,
    [string]$RepoName = "trimble-federator"
)

$baseUrl = "https://$($GitHubUser.Trim()).github.io/$($RepoName.Trim())"
$manifestPath = Join-Path $PSScriptRoot "web\manifest.json"

$manifest = [ordered]@{
    title       = "Trimble Federation Gabotoxic"
    icon        = "$baseUrl/icon.svg"
    url         = "$baseUrl/index.html?v=6"
    description = "Descarga limpia sin duplicados desde Trimble Connect y federación automática para Navisworks (2024-2027+)."
    extensionType = @("project")
    enabled     = $true
}

$manifest | ConvertTo-Json -Depth 5 | Set-Content -Path $manifestPath -Encoding UTF8
Write-Host "Actualizado: $manifestPath" -ForegroundColor Green
Write-Host "Tu Capability Manifest URL para Trimble Connect será:" -ForegroundColor Cyan
Write-Host "$baseUrl/manifest.json" -ForegroundColor Yellow
