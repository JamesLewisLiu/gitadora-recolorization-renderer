param([string]$Output, [string]$OutputDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$productName = (Get-Content -LiteralPath "$PSScriptRoot/ProductName.txt" -Raw -Encoding UTF8).Trim()
if (!$Output) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $fileName = $productName.Replace(':', [char]0xFF1A) + '.exe'
    $Output = Join-Path $OutputDirectory $fileName
}
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$references = @('WPF/WindowsBase.dll','WPF/PresentationCore.dll','WPF/PresentationFramework.dll','System.Xaml.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs' | ForEach-Object FullName
$metadata = [IO.Path]::GetTempFileName()
try {
    $literal = $productName.Replace('\', '\\').Replace('"', '\"')
    @"
[assembly: System.Reflection.AssemblyTitle(Gitadora.RecolorizationRenderer.Branding.ProductName)]
[assembly: System.Reflection.AssemblyProduct(Gitadora.RecolorizationRenderer.Branding.ProductName)]
namespace Gitadora.RecolorizationRenderer {
    internal static class Branding { public const string ProductName = "$literal"; }
}
"@ | Set-Content -LiteralPath $metadata -Encoding UTF8
    & (Join-Path $framework 'csc.exe') /nologo /platform:x64 /optimize+ /codepage:65001 /warnaserror /target:winexe "/out:$Output" "/resource:$PSScriptRoot/Studio.xaml,studio.xaml" "/resource:$PSScriptRoot/ReEvolveColors.tsv,re-evolve-colors.tsv" "/resource:$PSScriptRoot/Texts.tsv,texts.tsv" @references @sources $metadata
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
} finally {
    Remove-Item -LiteralPath $metadata -ErrorAction SilentlyContinue
}
Get-Item -LiteralPath $Output
