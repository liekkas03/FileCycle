param([string]$Destination='artifacts',[switch]$Msi)
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
$version=([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$stem="FileCycle-$version-win-x64"
$dest=(New-Item -ItemType Directory -Force -Path $Destination).FullName
$stage=(New-Item -ItemType Directory -Path "artifacts/stage-$([guid]::NewGuid())" -Force).FullName
$bin=(New-Item -ItemType Directory -Path "$stage/FileCycle").FullName
dotnet publish Desktop -o $bin -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages="zh-Hans"
if($LASTEXITCODE){throw "Publish failed"}
Copy-Item LICENSE,README*.md -Destination $bin
[IO.Compression.ZipFile]::CreateFromDirectory($bin,"$dest/$stem.zip",[IO.Compression.CompressionLevel]::Optimal,$true)
if(!$Msi){return}
$env:DOTNET_ROLL_FORWARD='Major'
$parts=[Text.StringBuilder]::new()
function Add-DirectoryContents([string]$dir){
 foreach($file in Get-ChildItem -LiteralPath $dir -File){
   $rel=[IO.Path]::GetRelativePath($bin,$file.FullName)
   $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($rel))).Substring(0,24)
   $f=[Security.SecurityElement]::Escape($file.FullName)
   [void]$parts.AppendLine("<Component Id='C$hash' Guid='*'><File Id='F$hash' Source='$f' KeyPath='yes'/></Component>")
 }
 foreach($sub in Get-ChildItem -LiteralPath $dir -Directory){
   $name=[Security.SecurityElement]::Escape($sub.Name)
   [void]$parts.AppendLine("<Directory Name='$name'>")
   Add-DirectoryContents $sub.FullName
   [void]$parts.AppendLine("</Directory>")
 }
}
Add-DirectoryContents $bin
@"
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
 <Package Name="FileCycle" Manufacturer="FileCycle contributors" Version="$version" UpgradeCode="4B556BEE-1C28-45FA-B1C2-219DF82D5BCB" Scope="perUser">
  <MajorUpgrade DowngradeErrorMessage="A newer version of FileCycle is installed."/>
  <MediaTemplate EmbedCab="yes"/>
  <StandardDirectory Id="LocalAppDataFolder">
   <Directory Name="Programs"><Directory Id="INSTALLFOLDER" Name="FileCycle">
   $parts
   </Directory></Directory>
  </StandardDirectory>
  <StandardDirectory Id="ProgramMenuFolder">
   <Component Id="Menu" Guid="A50FBC99-A828-42D3-B558-80A09F36D5CC">
    <Shortcut Id="LaunchFileCycle" Name="FileCycle" Target="[INSTALLFOLDER]FileCycle.exe" WorkingDirectory="INSTALLFOLDER"/>
    <RegistryValue Root="HKCU" Key="Software\FileCycle" Name="Installed" Type="integer" Value="1" KeyPath="yes"/>
   </Component>
  </StandardDirectory>
  <Feature Id="Main"><ComponentRef Id="Menu"/><ComponentGroupRef Id="Runtime"/></Feature>
 </Package>
</Wix>
"@ | ForEach-Object {
 $refs=[regex]::Matches($parts.ToString(),"<Component Id='(C[^']+)'")|ForEach-Object {"<ComponentRef Id='$($_.Groups[1].Value)'/>"}
 $_.Replace('</Package>',"</Package><Fragment><ComponentGroup Id='Runtime'>$($refs -join '')</ComponentGroup></Fragment>")
} | Set-Content "$stage/Installer.wxs" -Encoding utf8
wix build "$stage/Installer.wxs" -arch x64 -intermediateFolder "$stage/obj" -pdbtype none -o "$dest/$stem.msi"
if($LASTEXITCODE){throw "MSI build failed"}
