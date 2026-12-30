#requires -Version 5.1
param(
 [string]$Version = '3.0.32',
 [string]$OutputRoot = '',
 [string]$TemplateStage = 'D:\WAHU_WORK\WUWA_PC_V3028_PUBLIC_STAGE_20261213',
 [string]$PrebuiltUpdater = '',
 [switch]$VerifyOnly,
 [switch]$RequireAuthenticode
)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
if($Version -ne '3.0.32'){throw 'This release script is pinned to 3.0.32 / R66 bridge-safe release; review content hashes before changing version'}

if(-not $OutputRoot){
 if($VerifyOnly){$OutputRoot='D:\WAHU_WORK\WUWA_PC_R21_UNIFIED_VERIFY'}
 else{$OutputRoot='D:\WAHU_WORK\WUWA_PC_R21_UNIFIED_'+(Get-Date -Format yyyyMMdd_HHmmss)}
}
$out=[IO.Path]::GetFullPath($OutputRoot)
$stage=Join-Path $out 'stage'
$app=Join-Path $out 'app'
$up=Join-Path $out 'updater'
$zip=Join-Path $out ("VietHoa-WuWa-v"+$Version+".zip")

$pakSha='a08c46bee6f8c41d3dfba53cc8b503486f1c60224ed1bc3c2e83baf8ce366368'
$videoSha='022703c38d9d0d01e1106c959b7afc8c87bcdd6401aead77bb2e2d48b0fdf8d6'
$fontSha='48a4e2d6cc06cc403a904279b88d9c5275ef304c66d300126cca2489ca7be168'
$fontPakSha='4b4c64be3285218b7dcfb5523b7495fd06a506b13f7d00570f21e829da6b5fc4'

function CheckHash([string]$file,[string]$expected){
 if(-not (Test-Path $file -PathType Leaf)){throw "Missing file $file"}
 if((Get-FileHash $file -Algorithm SHA256).Hash -ine $expected){throw "Hash mismatch $file"}
}
function CheckExe([string]$file){
 if(-not (Test-Path $file -PathType Leaf)){throw "Missing executable $file"}
 $v=[Diagnostics.FileVersionInfo]::GetVersionInfo($file).FileVersion
 if($v -ne ($Version+'.0')){throw "Version mismatch $file = $v"}
}
function CheckAuthenticode([string]$file){
 if(-not $RequireAuthenticode){return}
 $sig=Get-AuthenticodeSignature $file
 if($sig.Status -ne 'Valid'){throw "Authenticode required but invalid for ${file}: $($sig.Status)"}
}
function FindSignTool(){
 $kit='C:\Program Files (x86)\Windows Kits\10\bin'
 $tool=Get-ChildItem $kit -Recurse -File -Filter signtool.exe -ErrorAction SilentlyContinue |
   Where-Object {$_.FullName -match '\\x64\\signtool\.exe$'} |
   Sort-Object FullName -Descending |
   Select-Object -First 1
 if(-not $tool){throw 'signtool.exe not found'}
 return $tool.FullName
}
function GetCodeSigningCertificate(){
 $thumb=$env:WAHU_WINDOWS_SIGN_CERT_THUMBPRINT
 if([string]::IsNullOrWhiteSpace($thumb)){throw 'WAHU_WINDOWS_SIGN_CERT_THUMBPRINT is required for production signing'}
 $cert=Get-ChildItem Cert:\CurrentUser\My |
   Where-Object {
     $_.Thumbprint -eq $thumb -and
     $_.HasPrivateKey -and
     $_.NotAfter -gt (Get-Date) -and
     @($_.EnhancedKeyUsageList | Where-Object {$_.ObjectId.Value -eq '1.3.6.1.5.5.7.3.3'}).Count -gt 0
   } |
   Select-Object -First 1
 if(-not $cert){throw 'Configured certificate is missing, expired, lacks a private key, or is not Code Signing'}
 return $cert
}
function SignIfRequired([string]$file){
 if(-not $RequireAuthenticode){return}
 $cert=GetCodeSigningCertificate
 $signtool=FindSignTool
 & $signtool sign /sha1 $cert.Thumbprint /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $file
 if($LASTEXITCODE -ne 0){throw "signtool failed for $file"}
 CheckAuthenticode $file
}
function CheckStage(){
 CheckExe (Join-Path $stage 'VHWuWa.exe')
 CheckExe (Join-Path $stage 'VHWuWa.Updater.exe')
 CheckAuthenticode (Join-Path $stage 'VHWuWa.exe')
 CheckAuthenticode (Join-Path $stage 'VHWuWa.Updater.exe')
 CheckHash (Join-Path $stage 'content\4.0.12\Vietnamese_R66_99_P.pak') $pakSha
 CheckHash (Join-Path $stage 'Assets\bg-video.mp4') $videoSha
 CheckHash (Join-Path $stage 'Fonts\Lexend-660.ttf') $fontSha
 CheckHash (Join-Path $stage 'content\font\VietnameseFonts_B119_100_P.pak') $fontPakSha
 foreach($relative in @(
   'editor\WuWaPakEditor.exe',
   'Config\game.json',
   'tools\repak.exe',
   'tools\font-weight-instance.exe',
   'Fonts\fonts.json',
   'content\r66-release.json'
 )){
  if(-not (Test-Path (Join-Path $stage $relative) -PathType Leaf)){throw "Missing $relative"}
 }
 $j=Get-Content (Join-Path $stage 'content\r66-release.json') -Raw | ConvertFrom-Json
 if($j.appVersion -ne $Version -or $j.translationRelease -ne 'R66' -or $j.resourceVersion -ne '4.0.12' -or $j.pakSha256 -ne $pakSha -or $j.fontPakSha256 -ne $fontPakSha -or $j.fontAssets -ne 10){throw 'Invalid release marker'}
 $fonts=Get-Content (Join-Path $stage 'Fonts\fonts.json') -Raw | ConvertFrom-Json
 if($fonts.count -ne 73 -or @($fonts.fonts).Count -ne 73){throw 'Font catalog mismatch'}
}

if($RequireAuthenticode){
 $null=GetCodeSigningCertificate
 $null=FindSignTool
}

if($VerifyOnly){
 CheckStage
 if(-not (Test-Path $zip -PathType Leaf)){throw 'Missing candidate ZIP'}
 & python (Join-Path $repo 'scripts\verify-standard-package.py') --stage $stage --zip $zip --version $Version
 if($LASTEXITCODE -ne 0){throw 'ZIP byte verification failed'}
 'VERIFY_ONLY=PASS'
 exit 0
}

if((Test-Path $stage) -or (Test-Path $app) -or (Test-Path $up) -or (Test-Path $zip)){
 throw "Output exists; never overwrite prior release candidate $out"
}

CheckHash (Join-Path $repo 'content\4.0.12\Vietnamese_R66_99_P.pak') $pakSha
CheckHash (Join-Path $repo 'Assets\bg-video.mp4') $videoSha
CheckHash (Join-Path $repo 'Fonts\Lexend-660.ttf') $fontSha
CheckHash (Join-Path $repo 'content\font\VietnameseFonts_B119_100_P.pak') $fontPakSha

[xml]$props=Get-Content (Join-Path $repo 'Directory.Build.props')
if($props.Project.PropertyGroup.Version -ne $Version){throw 'Directory.Build.props mismatch'}

New-Item -ItemType Directory -Force $app,$up,$stage | Out-Null
Push-Location $repo
try{
 foreach($proj in @(
   'tests\VHWuWa.Core.Tests\VHWuWa.Core.Tests.csproj',
   'tests\VHWuWa.Infrastructure.Tests\VHWuWa.Infrastructure.Tests.csproj'
 )){
  & dotnet test $proj -c Release -m:1 -v:minimal --nologo
  if($LASTEXITCODE -ne 0){throw "Test failed $proj"}
 }

 & dotnet publish 'src\VHWuWa.App\VHWuWa.App.csproj' -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:SatelliteResourceLanguages=en -p:DebugType=none -p:Version=$Version -o $app --nologo -v:minimal
 if($LASTEXITCODE -ne 0){throw 'App publish failed'}

 & dotnet publish 'src\VHWuWa.Updater\VHWuWa.Updater.csproj' -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:Version=$Version -o $up --nologo -v:minimal
 if($LASTEXITCODE -ne 0){throw 'Updater publish failed'}

 # The app and the bridge pin the updater by SHA-256, so the exact pinned binary must ship.
 if($PrebuiltUpdater){Copy-Item $PrebuiltUpdater (Join-Path $up 'VHWuWa.Updater.exe') -Force}
 $boot=Get-Content (Join-Path $repo 'src\VHWuWa.App\Services\ReleaseAssetBootstrapper.cs') -Raw
 if($boot -notmatch 'FullUpdaterSha256 = "([0-9a-f]{64})"'){throw 'Updater pin not found'}
 CheckHash (Join-Path $up 'VHWuWa.Updater.exe') $Matches[1]

 SignIfRequired (Join-Path $app 'VHWuWa.exe')
 SignIfRequired (Join-Path $up 'VHWuWa.Updater.exe')

 & robocopy $TemplateStage $stage /E /R:0 /W:0 /NFL /NDL /NJH /NJS /NP | Out-Null
 if($LASTEXITCODE -gt 7){throw 'Content overlay failed'}
 $oldEditor=Join-Path $stage 'editor\WahuPakEditor.exe'
 $newEditor=Join-Path $stage 'editor\WuWaPakEditor.exe'
 if(Test-Path $oldEditor -PathType Leaf){ Move-Item $oldEditor $newEditor -Force }
 & robocopy $app $stage /E /R:0 /W:0 /NFL /NDL /NJH /NJS /NP | Out-Null
 if($LASTEXITCODE -gt 7){throw 'App overlay failed'}
 Copy-Item (Join-Path $up 'VHWuWa.Updater.exe') (Join-Path $stage 'VHWuWa.Updater.exe') -Force

 # Remove stale R29/R64 payloads inherited from public v3.0.28, then overlay v3.0.32 R66 bridge-safe release.
 Remove-Item (Join-Path $stage 'content\3.8.11') -Recurse -Force -ErrorAction SilentlyContinue
 Remove-Item (Join-Path $stage 'content\3.8.13') -Recurse -Force -ErrorAction SilentlyContinue
 Remove-Item (Join-Path $stage 'content\r29-release.json') -Force -ErrorAction SilentlyContinue
 Remove-Item (Join-Path $stage 'content\font\Lexend-660_100_P.pak') -Force -ErrorAction SilentlyContinue
 Remove-Item (Join-Path $stage 'content\font\Vietnamese-MultiFont-B119_100_P.pak') -Force -ErrorAction SilentlyContinue
 New-Item -ItemType Directory -Force (Join-Path $stage 'content\4.0.12'),(Join-Path $stage 'content\font') | Out-Null
 Copy-Item (Join-Path $repo 'content\4.0.12\Vietnamese_R66_99_P.pak') (Join-Path $stage 'content\4.0.12\Vietnamese_R66_99_P.pak') -Force
 Copy-Item (Join-Path $repo 'content\r66-release.json') (Join-Path $stage 'content\r66-release.json') -Force

 Remove-Item (Join-Path $stage 'Fonts\Lexend-650.ttf') -Force -ErrorAction SilentlyContinue
 Copy-Item (Join-Path $repo 'Fonts\Lexend-660.ttf') (Join-Path $stage 'Fonts\Lexend-660.ttf') -Force
 Copy-Item (Join-Path $repo 'Fonts\Lexend-Variable.ttf') (Join-Path $stage 'Fonts\Lexend-Variable.ttf') -Force
 Copy-Item (Join-Path $repo 'Fonts\fonts.json') (Join-Path $stage 'Fonts\fonts.json') -Force
 $catalogObj=Get-Content (Join-Path $repo 'Fonts\fonts.json') -Raw -Encoding UTF8 | ConvertFrom-Json
 foreach($fItem in $catalogObj.fonts){
  if($fItem.pak -and $fItem.pak -ne 'Segoe-UI-Variable_100_P.pak'){
   $srcPak=Join-Path $repo ('Fonts\'+$fItem.pak)
   if(-not (Test-Path $srcPak -PathType Leaf)){throw "Missing bundled library font PAK: $srcPak"}
   Copy-Item $srcPak (Join-Path $stage ('Fonts\'+$fItem.pak)) -Force
  }
 }
 New-Item -ItemType Directory -Force (Join-Path $stage 'content\font') | Out-Null
 Copy-Item (Join-Path $repo 'content\font\VietnameseFonts_B119_100_P.pak') (Join-Path $stage 'content\font\VietnameseFonts_B119_100_P.pak') -Force

 $marker=Join-Path $stage 'content\r66-release.json'
 $j=Get-Content $marker -Raw | ConvertFrom-Json
 if($j.appVersion -ne $Version -or $j.translationRelease -ne 'R66' -or $j.resourceVersion -ne '4.0.12' -or $j.pakSha256 -ne $pakSha -or $j.fontPakSha256 -ne $fontPakSha -or $j.fontAssets -ne 10){
    throw 'Invalid v3.0.32 R66 release marker'
 }

 $notes="Viet Hoa WuWa PC $Version Windows x64: R66 resource 4.0.12, B119 10-game-font Vietnamese glyph fix, safe R29/R64/R65 upgrade, zero-friction conflict cleanup and MountResource* stock protection."
 [IO.File]::WriteAllText((Join-Path $stage 'README_VIET_HOA.txt'),$notes,[Text.UTF8Encoding]::new($false))

 CheckStage
 $count=@(Get-ChildItem $stage -File -Recurse).Count
 & python 'scripts\pack-portable-zip.py' $stage $zip --version $Version --expected-files $count
 if($LASTEXITCODE -ne 0){throw 'Canonical package failed'}
 & python 'scripts\verify-standard-package.py' --stage $stage --zip $zip --version $Version
 if($LASTEXITCODE -ne 0){throw 'Byte-for-byte package QA failed'}

 'WIN3_STANDARD_RELEASE_CANDIDATE_BUILD_PASS'
 'OUTPUT='+$zip
} finally {
 Pop-Location
}
