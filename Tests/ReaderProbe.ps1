param([ValidateSet('baseline','current','smoke','public','regression','stream','baseline-stream')][string]$Mode='current',
      [string]$SourcePath=(Join-Path $PSScriptRoot '../DocViewer'))
$ErrorActionPreference='Stop'
if ($Mode -like 'baseline*' -and !$PSBoundParameters.ContainsKey('SourcePath')) {
    throw 'Supply -SourcePath pointing at an unmodified copy of the earlier DocViewer source'
}
$root = Join-Path $PSScriptRoot '../_test'
$run = [guid]::NewGuid().ToString('N')
$work = [IO.Path]::GetFullPath((Join-Path $root "$Mode-$run"))
$src = Join-Path $work src
$data = Join-Path $work data
[void](New-Item -ItemType Directory -Path $src,$data)
Write-Output $work
foreach($name in 'Core','Skins','Themes','Assets') {
    Copy-Item -LiteralPath (Join-Path $SourcePath $name) -Destination $src -Recurse
}
Get-ChildItem -LiteralPath $SourcePath -File | Copy-Item -Destination $src
$project = Join-Path $src DocViewer.csproj
$xml = [IO.File]::ReadAllText($project).Replace('<AssemblyName>DocViewer</AssemblyName>',"<AssemblyName>ReaderProbe$run</AssemblyName>")
$xml = [regex]::Replace($xml, '(?s)<Content Include="Tools.+?</Content>', '')
$xml = $xml.Replace('<OutputType>WinExe</OutputType>','<OutputType>Exe</OutputType>')
if ($Mode -notlike 'baseline*') { $xml = $xml.Replace('</PropertyGroup>', '<DefineConstants>$(DefineConstants);READER_V2</DefineConstants></PropertyGroup>') }
[IO.File]::WriteAllText($project,$xml)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot ReaderProbe.cs) -Destination $src
Copy-Item -LiteralPath (Join-Path $PSScriptRoot ProbeChecks.cs) -Destination $src
Copy-Item -LiteralPath (Join-Path $PSScriptRoot ProbeApp.cs) -Destination (Join-Path $src 'App.xaml.cs')
dotnet build $project -c Release --nologo -v:q
if($LASTEXITCODE -ne 0){throw 'Probe build failed'}
$exe=Join-Path $src "bin/Release/net10.0-windows/ReaderProbe$run.exe"
& $exe --data-dir $data $Mode
if ($LASTEXITCODE -ne 0) { throw "Probe exit $LASTEXITCODE" }
$report=Join-Path $data 'report.json'
if (!(Test-Path -LiteralPath $report)) {throw 'No report'}
Get-Content -Raw -LiteralPath $report
if ((Get-Content -Raw -LiteralPath $report | ConvertFrom-Json).Failures.Count -and $Mode -notlike 'baseline*'){throw 'Probe checks failed'}
