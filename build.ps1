# 打包成安裝檔：dist\Danono_Mic_Setup_<版本>.exe。版本號改 src\PD200X.csproj 裡的 <Version>。
param([string]$Iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Iscc)) { throw '找不到 Inno Setup 6，請用 -Iscc 指定 ISCC.exe' }

$version = ([xml](Get-Content "$PSScriptRoot\src\PD200X.csproj" -Raw -Encoding UTF8)).Project.PropertyGroup.Version
$out = Join-Path $env:TEMP "danonomic-build-$version-$(Get-Date -Format yyyyMMddHHmmss)"

dotnet publish "$PSScriptRoot\src" -c Release -p:DebugType=none -o $out -v q -nologo
if ($LASTEXITCODE) { throw '編譯失敗' }
& $Iscc /Q "/DAppVersion=$version" "/DDistDir=$out" "$PSScriptRoot\installer\DanonoMic.iss"
if ($LASTEXITCODE) { throw '打包失敗' }

$setup = Get-Item "$PSScriptRoot\dist\Danono_Mic_Setup_$version.exe"
"{0}  {1:0.0} MB" -f $setup.Name, ($setup.Length / 1MB)
"SHA-256  " + (Get-FileHash $setup -Algorithm SHA256).Hash.ToLower()
