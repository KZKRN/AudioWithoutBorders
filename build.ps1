$ErrorActionPreference='Stop'
if(Test-Path .sdk/dotnet.exe){$env:DOTNET_ROOT="$PWD\.sdk";$env:PATH="$env:DOTNET_ROOT;$env:PATH"}
dotnet publish App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o dist/v0.1.1/win-x64
if($LASTEXITCODE){throw 'publish failed'}
$deps=(Get-Content App/obj/project.assets.json -Raw | ConvertFrom-Json)
$packages=$deps.packageFolders.PSObject.Properties.Name | Select-Object -First 1
$runtime=$deps.libraries.PSObject.Properties.Name | Where-Object {$_ -match '^Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.win-x64/'}
if(!$runtime){$runtime='microsoft.netcore.app.runtime.win-x64','microsoft.windowsdesktop.app.runtime.win-x64' | ForEach-Object {(Get-ChildItem (Join-Path $packages $_) -Directory | Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1).FullName}}
$notice=@('NAudio 3.4.0 (MIT) Copyright (c) Mark Heath 2026','https://github.com/naudio/NAudio','')
foreach($folder in $runtime){
    $path=if([IO.Path]::IsPathRooted($folder)){$folder}else{Join-Path $packages $folder}
    $notice+=Get-ChildItem $path -File | Where-Object Name -Match '^(LICENSE|THIRD-PARTY-NOTICES)' | Get-Content
}
$notice | Set-Content NOTICE.txt -Encoding utf8
Copy-Item NOTICE.txt dist/v0.1.1/win-x64/
dotnet build Setup/Setup.wixproj -c Release
if($LASTEXITCODE){throw 'MSI failed'}
Get-ChildItem Setup/bin/Release -Recurse -Filter *.msi | Copy-Item -Destination dist/v0.1.1/
