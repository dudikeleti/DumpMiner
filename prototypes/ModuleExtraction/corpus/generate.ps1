# Synthetic module-extraction corpus: build sample apps, run them, dump them, bench modx engines new/legacy/sos.
# Everything is synthetic (no PII). See README.md.
#
#   pwsh generate.ps1 -Phase setup                          # tools: modx x64/x86, SOS x64/x86, dotnet-dump, procdump
#   pwsh generate.ps1                                       # build + run every non-admin case
#   pwsh generate.ps1 -Only fx-x64 -Kinds cdb-ma            # one case, one dump type
#   pwsh generate.ps1 -Only iisexpress-fx-x64,fx-ngen-x64   # admin cases: run from an elevated shell
#   pwsh report.ps1                                         # results.md from results.csv
param(
  [ValidateSet('setup','build','run','all')] [string]$Phase = 'all',
  [string[]]$Only = @(),
  [string[]]$Kinds = @(),
  # Work folder: build output, dumps, bench output, tools. Never inside the repo.
  [string]$WorkDir = (Join-Path $env:USERPROFILE 'modx-bench\corpus'),
  # Folder with x64\cdb.exe and x86\cdb.exe (Debugging Tools for Windows / WinDbg). Default: Windows Kits.
  [string]$CdbDir = '',
  [string]$ProcDump = '',
  [string]$SymbolPath = 'srv*C:\symbols*https://msdl.microsoft.com/download/symbols',
  # Dumps bigger than this are deleted after their bench run.
  [long]$KeepDumpMaxMB = 500
)
$ErrorActionPreference = 'Stop'
$SRC    = Join-Path $PSScriptRoot 'src'
$MODXPROJ = Split-Path $PSScriptRoot -Parent
$BUILD  = "$WorkDir\build"; $DUMPS = "$WorkDir\dumps"; $OUT = "$WorkDir\out"; $TOOLS = "$WorkDir\tools"
$DN     = (Get-Command dotnet -ErrorAction SilentlyContinue).Source; if (-not $DN) { $DN = 'C:\Program Files\dotnet\dotnet.exe' }
$DN86   = 'C:\Program Files (x86)\dotnet\dotnet.exe'
$DD     = "$env:USERPROFILE\.dotnet\tools\dotnet-dump.exe"
if (-not $ProcDump) { $ProcDump = "$TOOLS\procdump\procdump64.exe" }
if (-not $CdbDir) {
  $CdbDir = @("${env:ProgramFiles(x86)}\Windows Kits\10\Debuggers", "$env:ProgramFiles\Windows Kits\10\Debuggers") | Where-Object { Test-Path "$_\x64\cdb.exe" } | Select-Object -First 1
}
$MODX64 = "$TOOLS\modx-x64\modx.exe"
$MODX86 = "$TOOLS\modx-x86\modx.exe"
$TRUTH  = @("$env:ProgramFiles\dotnet\shared", "${env:ProgramFiles(x86)}\dotnet\shared", "$env:WINDIR\Microsoft.NET", "$env:WINDIR\assembly")
$IISEXPRESS = "$env:ProgramFiles\IIS Express\iisexpress.exe"
$NGEN64 = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\ngen.exe"
$env:_NT_SYMBOL_PATH = $SymbolPath
New-Item -ItemType Directory -Force $BUILD,$DUMPS,$OUT,$TOOLS | Out-Null

# rt: core | fx | aspnet | iisexpress.  admin = needs an elevated shell.  Default dump kinds depend on rt (see Get-Kinds).
$cases = [ordered]@{
  'core10-x64'        = @{ rt='core'; arch='x64'; tfm='net10.0'; proj='CoreApp'; rid='win-x64' }
  'core10-x86'        = @{ rt='core'; arch='x86'; tfm='net10.0'; proj='CoreApp'; rid='win-x86'; kinds=@('dd-full','dd-heap','dd-mini','cdb-ma','dd64-full','pd64-ma') }
  'core8-x64'         = @{ rt='core'; arch='x64'; tfm='net8.0';  proj='CoreApp'; rid='win-x64' }
  'core10-single'     = @{ rt='core'; arch='x64'; tfm='net10.0'; proj='CoreApp'; rid='win-x64'; single=$true }
  'web10-x64'         = @{ rt='core'; arch='x64'; tfm='net10.0'; proj='CoreWeb'; rid='win-x64' }
  'win10-x64'         = @{ rt='core'; arch='x64'; tfm='net10.0-windows'; proj='CoreWin'; rid='win-x64' }
  'fx-x64'            = @{ rt='fx';   arch='x64'; proj='FxApp'; plat='x64' }
  'fx-x86'            = @{ rt='fx';   arch='x86'; proj='FxApp'; plat='x86'; kinds=@('cdb-ma','pd64-ma','pd-mm') }
  'fxwin-x64'         = @{ rt='fx';   arch='x64'; proj='FxWin'; plat='x64' }
  'fxmixed-x64'       = @{ rt='fx';   arch='x64'; proj='FxApp'; plat='x64'; mixed=$true }
  'aspnet-fx-x64'     = @{ rt='aspnet'; arch='x64' }
  'core10-2gb'        = @{ rt='core'; arch='x64'; tfm='net10.0'; proj='CoreApp'; rid='win-x64'; reuse='core10-x64'; args=@('--alloc-mb','2600'); kinds=@('dd-full','pd-ma') }
  # ---- admin cases (elevated shell) ----
  'iisexpress-fx-x64' = @{ rt='iisexpress'; arch='x64'; admin=$true; kinds=@('cdb-ma','pd-ma','dd-heap') }
  'fx-ngen-x64'       = @{ rt='fx';   arch='x64'; proj='FxApp'; plat='x64'; ngen=$true; admin=$true; kinds=@('cdb-ma','dd-heap') }
}
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$sel = if ($Only.Count) { $Only } else { @($cases.Keys | Where-Object { -not $cases[$_].admin }) }
foreach ($n in $sel) { if (-not $cases.Contains($n)) { throw "unknown case $n" } }

function Exec([string]$exe, [string[]]$a) {
  $o = & $exe @a 2>&1 | Out-String
  if ($LASTEXITCODE -ne 0) { throw "$exe $($a -join ' ') failed ($LASTEXITCODE):`n$o" }
}

function Get-Kinds($c) {
  if ($Kinds.Count) { return $Kinds }
  if ($c.kinds) { return $c.kinds }
  if ($c.rt -eq 'core') { return @('dd-full','dd-heap','dd-mini','pd-ma') }
  return @('cdb-ma','pd-ma','pd-mp','pd-mm','dd-full','dd-heap','dd-mini')   # dotnet-dump also dumps .NET Framework processes on Windows
}

# ------------------------------------------------------------------ setup
function Setup {
  "setup: modx x64 + x86"
  Exec $DN @('publish', $MODXPROJ, '-c','Release','-r','win-x64','--self-contained','false','-o',"$TOOLS\modx-x64",'-nologo')
  Exec $DN @('publish', $MODXPROJ, '-c','Release','-r','win-x86','--self-contained','false','-o',"$TOOLS\modx-x86",'-nologo')
  if (-not (Test-Path $DD)) { Exec $DN @('tool','install','-g','dotnet-dump') }
  $sosExe = "$env:USERPROFILE\.dotnet\tools\dotnet-sos.exe"
  if (-not (Test-Path $sosExe)) { Exec $DN @('tool','install','-g','dotnet-sos') }
  foreach ($a in 'x86','x64') {   # dotnet-sos installs one architecture at a time into the same folder: copy each away
    Exec $sosExe @('install','--architecture',$a)
    New-Item -ItemType Directory -Force "$TOOLS\sos-$a" | Out-Null
    Copy-Item "$env:USERPROFILE\.dotnet\sos\*" "$TOOLS\sos-$a" -Recurse -Force
  }
  if (-not (Test-Path $ProcDump)) {
    "setup: procdump from Sysinternals"
    New-Item -ItemType Directory -Force "$TOOLS\procdump" | Out-Null
    Invoke-WebRequest https://download.sysinternals.com/files/Procdump.zip -OutFile "$TOOLS\procdump\Procdump.zip" -UseBasicParsing
    Expand-Archive "$TOOLS\procdump\Procdump.zip" "$TOOLS\procdump" -Force
    if ((Get-AuthenticodeSignature "$TOOLS\procdump\procdump64.exe").Status -ne 'Valid') { throw 'procdump signature not valid' }
  }
  if (-not $CdbDir) { Write-Warning 'cdb.exe not found: install Debugging Tools for Windows or pass -CdbDir <folder with x64\cdb.exe and x86\cdb.exe>' }
}

# ------------------------------------------------------------------ build
function Build-Mixed {
  # C++/CLI mixed-mode assembly. Without the .NET Framework SDK there is no mscoree.lib: generate it from mscoree.def.
  $vc = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio","$env:ProgramFiles\Microsoft Visual Studio" -Recurse -Filter vcvars64.bat -ErrorAction SilentlyContinue | Select-Object -First 1
  if (-not $vc) { throw 'vcvars64.bat not found (needs Visual Studio / Build Tools with the C++ and C++/CLI workload)' }
  $obj = "$BUILD\_mixed"; New-Item -ItemType Directory -Force $obj | Out-Null
  Copy-Item "$SRC\MixedLib\*" $obj -Force
  cmd /c "call `"$($vc.FullName)`" >nul 2>nul && cd /d `"$obj`" && lib /nologo /def:mscoree.def /machine:x64 /out:mscoree.lib >nul && cl /nologo /clr /LD /O2 /EHa MixedLib.cpp /link /LIBPATH:`"$obj`" /out:MixedLib.dll >nul"
  if (-not (Test-Path "$obj\MixedLib.dll")) { throw 'MixedLib build failed' }
  return "$obj\MixedLib.dll"
}

function Build-Case($name, $c) {
  if ($c.reuse) { return }
  $dst = "$BUILD\$name"; if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
  if ($c.rt -in 'aspnet','iisexpress') {
    # the site: pages + App_Code from src, bin = SiteLib, SiteData and the in-process host (AspHost.exe, used by 'aspnet')
    Copy-Item "$SRC\AspNet\site" $dst -Recurse
    New-Item -ItemType Directory -Force "$dst\bin" | Out-Null
    Exec $DN @('build', "$SRC\AspNet\AspHost", '-c','Release','-o',"$dst\bin",'-nologo')
    Exec $DN @('build', "$SRC\AspNet\SiteLib", '-c','Release','-o',"$dst\bin",'-nologo')
    Get-ChildItem "$dst\bin" -Include *.pdb,*.config -Recurse | Remove-Item
    return
  }
  if ($c.rt -eq 'core') {
    $a = @('publish', "$SRC\$($c.proj)", '-c','Release','-f',$c.tfm,'-r',$c.rid,'--self-contained','false','-o',$dst,'-nologo')
    if ($c.single) { $a += '-p:PublishSingleFile=true' }
    Exec $DN $a
    if ($c.proj -eq 'CoreApp' -and -not $c.single) {
      # ReadyToRun-compile LibR2R for this TFM/RID and replace the IL-only copy
      $r2r = "$BUILD\_r2r-$name"
      Exec $DN @('publish', "$SRC\LibR2R", '-c','Release','-f',$c.tfm,'-r',$c.rid,'--self-contained','false','-p:PublishReadyToRun=true','-o',$r2r,'-nologo')
      Copy-Item "$r2r\LibR2R.dll" $dst -Force; Remove-Item $r2r -Recurse -Force
    }
    if ($c.single) {
      # originals of the bundled assemblies, for comparison (they have no file of their own next to the exe)
      Exec $DN @('build', "$SRC\$($c.proj)", '-c','Release','-f',$c.tfm,'-r',$c.rid,'--self-contained','false','-o',"$dst\_bundled-originals",'-nologo')
    }
    $ptfm = 'net8.0'; $plugins = @('LibFrom','LibBytes','LibAlcLive','LibAlcGone')
  } else {
    Exec $DN @('build', "$SRC\$($c.proj)", '-c','Release',"-p:AppPlatform=$($c.plat)",'-o',$dst,'-nologo')
    $ptfm = 'net48'; $plugins = @('LibFrom','LibBytes')
  }
  New-Item -ItemType Directory -Force "$dst\plugins" | Out-Null
  foreach ($p in $plugins) {
    Exec $DN @('build', "$SRC\$p", '-c','Release','-f',$ptfm,'-nologo')
    Copy-Item "$SRC\$p\bin\Release\$ptfm\$p.dll" "$dst\plugins\" -Force
  }
  if ($c.mixed) { Copy-Item (Build-Mixed) "$dst\plugins\" -Force }
}

# ------------------------------------------------------------------ run
function Start-Case($name, $c) {
  $ready = "$WorkDir\ready-$name.txt"; Remove-Item $ready -ErrorAction SilentlyContinue
  $log = "$WorkDir\run-$name.log"
  $dir = if ($c.reuse) { "$BUILD\$($c.reuse)" } else { "$BUILD\$name" }
  if ($c.rt -eq 'aspnet') {
    # real System.Web runtime hosted in-process (ApplicationHost.CreateApplicationHost), 300 requests
    $p = Start-Process "$dir\bin\AspHost.exe" -ArgumentList "`"$dir`"",'300' -RedirectStandardOutput $log -PassThru -WindowStyle Hidden
    for ($i = 0; $i -lt 180 -and -not (Select-String -Path $log -Pattern 'PID=' -Quiet -ErrorAction SilentlyContinue); $i++) { Start-Sleep 1 }
    if (-not (Select-String -Path $log -Pattern 'ok=300' -Quiet)) { throw "aspnet host: $(Get-Content $log -Raw)" }
    return $p
  }
  if ($c.rt -eq 'iisexpress') {
    if (-not (Test-Path $IISEXPRESS)) { throw 'IIS Express not installed (see README)' }
    $port = 8089
    $p = Start-Process $IISEXPRESS -ArgumentList "/path:`"$dir`"","/port:$port",'/clr:v4.0','/systray:false' -RedirectStandardOutput $log -PassThru -WindowStyle Hidden
    Start-Sleep 3
    $pages = 'Default.aspx','Orders.aspx','Stats.ashx'; $ok = 0
    for ($i = 0; $i -lt 300; $i++) {
      $r = Invoke-WebRequest "http://localhost:$port/$($pages[$i % 3])?n=$(10 + $i % 50)" -UseBasicParsing -TimeoutSec 60
      if ($r.Content -like '*OK:*') { $ok++ }
    }
    "iisexpress: requests=300 ok=$ok" | Add-Content $log
    if ($ok -ne 300) { throw "iisexpress: only $ok/300 requests ok" }
    return $p
  }
  if ($c.ngen) {
    if (-not $isAdmin) { throw 'ngen install needs an elevated shell' }
    Exec $NGEN64 @('install', "$dir\$($c.proj).exe", '/nologo')   # also compiles its static dependency LibRef.dll
  }
  $exe = Get-ChildItem $dir -Filter "$($c.proj).exe" | Select-Object -First 1
  $argList = @('--ready', $ready) + @($c.args | Where-Object { $_ })
  $p = Start-Process $exe.FullName -ArgumentList $argList -WorkingDirectory $dir -RedirectStandardOutput $log -PassThru -WindowStyle Hidden
  for ($i = 0; $i -lt 300 -and -not (Test-Path $ready) -and -not $p.HasExited; $i++) { Start-Sleep 1 }
  if (-not (Test-Path $ready)) { throw "$name did not become ready (exited=$($p.HasExited)): $(Get-Content $log -Raw)" }
  Start-Sleep 2
  return $p
}

function Stop-Case($name, $c, $p) {
  if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
  if ($c.ngen) { $dir = "$BUILD\$name"; & $NGEN64 uninstall "$dir\$($c.proj).exe" /nologo *> $null }
}

# Dump kinds:
#   dd-full/dd-heap/dd-mini  dotnet-dump --type Full/Heap/Mini. On Windows it writes the dump from its own process, so for an
#                            x86 target it runs under x86 dotnet (an x64 tool writes a 64-bit WOW64 view instead).
#   dd64-full, pd64-ma       deliberately an x64 tool on an x86 process: the "64-bit Task Manager" mistake.
#   cdb-ma                   cdb .dump /ma with the cdb of the target's bitness.
#   pd-ma/pd-mp/pd-mm        procdump -ma (full) / -mp (MiniPlus) / -mm (mini).
function Take-Dump($procId, $c, $kind, $file) {
  Remove-Item $file -ErrorAction SilentlyContinue
  $ddCmd = $DD; $ddPre = @()
  if ($c.arch -eq 'x86' -and $kind -like 'dd-*') {
    $env:DOTNET_ROLL_FORWARD = 'Major'
    $ddCmd = $DN86
    $ddPre = @((Get-ChildItem "$env:USERPROFILE\.dotnet\tools\.store\dotnet-dump" -Recurse -Filter dotnet-dump.dll | Select-Object -First 1).FullName)
  }
  switch ($kind) {
    'dd-full'   { Exec $ddCmd ($ddPre + @('collect','-p',$procId,'--type','Full','-o',$file)) }
    'dd-heap'   { Exec $ddCmd ($ddPre + @('collect','-p',$procId,'--type','Heap','-o',$file)) }
    'dd-mini'   { Exec $ddCmd ($ddPre + @('collect','-p',$procId,'--type','Mini','-o',$file)) }
    'dd64-full' { Exec $DD @('collect','-p',$procId,'--type','Full','-o',$file) }
    'pd64-ma'   { & $ProcDump -accepteula -64 -ma $procId $file *> $null }
    'cdb-ma'    { & "$CdbDir\$($c.arch)\cdb.exe" -pv -p $procId -c ".dump /ma $file; qd" *> $null }
    'pd-ma'     { & $ProcDump -accepteula -ma $procId $file *> $null }
    'pd-mp'     { & $ProcDump -accepteula -mp $procId $file *> $null }
    'pd-mm'     { & $ProcDump -accepteula -mm $procId $file *> $null }
    default     { throw "unknown dump kind $kind" }
  }
  if (-not (Test-Path $file)) { throw "dump $kind not written" }
}

function Bench($name, $c, $kind, $file) {
  $out = "$OUT\${name}__$kind"; if (Test-Path $out) { Remove-Item $out -Recurse -Force }
  $modx = if ($c.arch -eq 'x86') { $MODX86 } else { $MODX64 }
  $buildDir = if ($c.reuse) { "$BUILD\$($c.reuse)" } else { "$BUILD\$name" }
  $a = @('bench', $file, '--out', $out, '--engines', 'new,legacy,sos', '--cdb', "$CdbDir\$($c.arch)\cdb.exe", '--sos', "$TOOLS\sos-$($c.arch)\sos.dll",
         '--decompile', 'app', '--timeout-sec', '1800', '--no-verify-dac', '--show-names', '--legacy-exe', $MODX64, '--truth-dir', $buildDir)
  if ($c.rt -in 'aspnet','iisexpress') {
    $a += @('--truth-dir', "$env:LOCALAPPDATA\Temp\Temporary ASP.NET Files", '--truth-dir', "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\Temporary ASP.NET Files")
  }
  foreach ($t in $TRUTH) { if (Test-Path $t) { $a += @('--truth-dir', $t) } }
  $sw = [Diagnostics.Stopwatch]::StartNew()
  & $modx @a *> "$out.console.txt"
  $code = $LASTEXITCODE; $sw.Stop()
  $row = [ordered]@{ case=$name; kind=$kind; dumpMB=[math]::Round((Get-Item $file).Length / 1MB); modxExit=$code; wallSec=[math]::Round($sw.Elapsed.TotalSeconds,1) }
  if (Test-Path "$out\report.json") {
    $r = Get-Content "$out\report.json" -Raw | ConvertFrom-Json
    $row.clr = ($r.dump.clr -join ';'); $row.arch = "$($r.dump.Architecture)"; $row.managed = @($r.modules).Count
    $row.dynamic = @($r.dynamicModules).Count; $row.warnings = (@($r.warnings) -join ' | ')
    foreach ($e in 'new','legacy','sos') {
      $vs = @($r.modules | ForEach-Object { $_.Engines.$e } | Where-Object { $_ })
      $row["${e}_prod"]  = @($vs | Where-Object Produced).Count
      $row["${e}_valid"] = @($vs | Where-Object { $_.Validation.MetadataValid }).Count
      $row["${e}_truth"] = @($vs | Where-Object { $_.Validation.TruthStatus -eq 'match' }).Count
      $row["${e}_md"]    = @($vs | Where-Object { $_.Validation.MetadataIdentical -eq $true }).Count
      $row["${e}_il"]    = @($vs | Where-Object { $_.Validation.ILIdentical -eq $true }).Count
      $row["${e}_ms"]    = $r.timings."${e}_ms"
    }
    $row.legacy_exit = $r.timings.legacy_exit; $row.legacy_peak_mb = $r.timings.legacy_peak_ws_mb
  }
  [pscustomobject]$row | Export-Csv "$WorkDir\results.csv" -Append -Force
  "{0,-18} {1,-9} {2,6} MB  exit {3}  {4,6}s" -f $name, $kind, $row.dumpMB, $code, $row.wallSec
}

# ------------------------------------------------------------------ main
if ($Phase -eq 'setup') { Setup; return }
if ($Phase -in 'build','all') {
  # stale bin/obj from a build with another platform would leave an x64-only LibRef next to an x86 app
  Get-ChildItem $SRC -Directory -Recurse | Where-Object { $_.Name -in 'bin','obj' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
  foreach ($n in $sel) { "build $n"; Build-Case $n $cases[$n] }
}
if ($Phase -in 'run','all') {
  if (-not (Test-Path $MODX64)) { throw "modx not found: run '-Phase setup' first" }
  foreach ($n in $sel) {
    $c = $cases[$n]
    if ($c.admin -and -not $isAdmin) { "SKIP $n (needs an elevated shell)"; continue }
    $p = $null
    try {
      $p = Start-Case $n $c
      foreach ($k in (Get-Kinds $c)) {
        $file = "$DUMPS\${n}__$k.dmp"
        try { Take-Dump $p.Id $c $k $file; Bench $n $c $k $file }
        catch { "FAILED $n/$k : $($_.Exception.Message.Split("`n")[0])"; [pscustomobject]@{ case=$n; kind=$k; error=$_.Exception.Message.Split("`n")[0] } | Export-Csv "$WorkDir\errors.csv" -Append -Force }
        finally { if ((Test-Path $file) -and (Get-Item $file).Length -gt $KeepDumpMaxMB * 1MB) { Remove-Item $file -Force } }
      }
    }
    catch { "FAILED $n : $($_.Exception.Message.Split("`n")[0])"; [pscustomobject]@{ case=$n; kind='start'; error=$_.Exception.Message.Split("`n")[0] } | Export-Csv "$WorkDir\errors.csv" -Append -Force }
    finally { Stop-Case $n $c $p }
  }
}
