# Fototeka smoke test of the page (WebView2 window), on a throw-away test profile:
#   powershell -ExecutionPolicy Bypass -File tools\smoke.ps1 [-Exe <path>] [-Folder <photo folder, read only>]
# Starts the exe with FOTOTEKA_DATA = a new empty profile (no devices remembered: no backup can start, no scheduled
# task is touched), checks the syntax of every page script, opens every tab, then closes the instance it started and
# deletes the profile. Script errors the page reports land in the profile's fototeka.log and fail the test.
param(
    [string]$Exe = "",
    [string]$Folder = "",
    [int]$Port = 9334
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Exe) { $Exe = Join-Path $repo 'src\Fototeka\bin\Debug\net10.0-windows\win-x64\Fototeka.exe' }
if (-not (Test-Path $Exe)) { throw "Brak exe: $Exe (najpierw: dotnet build src\Fototeka)" }

$prof = Join-Path $repo ('.test-tmp\smoke-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $prof | Out-Null

function Invoke-Page([string]$expr) {
    # the page is missing from the list for a moment now and then (WebView2): look again before giving up
    for ($try = 0; $try -lt 20; $try++) {
        $targets = (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:$Port/json").Content | ConvertFrom-Json
        $page = @($targets | ForEach-Object { $_ } | Where-Object { $_.type -eq 'page' -and $_.url -like 'http://127.0.0.1*' })[0]
        if ($page) { break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $page) { throw 'brak strony Fototeki' }
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    $ws.ConnectAsync([Uri]$page.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()
    $msg = @{ id = 1; method = 'Runtime.evaluate'; params = @{ expression = $expr; awaitPromise = $true; returnByValue = $true } } | ConvertTo-Json -Depth 5 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($msg)
    $ws.SendAsync([ArraySegment[byte]]$bytes, 'Text', $true, [Threading.CancellationToken]::None).Wait()
    $buf = New-Object byte[] 1048576; $sb = New-Object Text.StringBuilder
    do {
        $r = $ws.ReceiveAsync([ArraySegment[byte]]$buf, [Threading.CancellationToken]::None); $r.Wait()
        [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $r.Result.Count))
    } while (-not $r.Result.EndOfMessage)
    $ws.Dispose()
    $res = $sb.ToString() | ConvertFrom-Json
    if ($res.result.exceptionDetails) { throw ('wyjątek na stronie: ' + $res.result.exceptionDetails.exception.description) }
    return $res.result.result.value
}

$env:FOTOTEKA_DATA = $prof
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--remote-debugging-port=$Port"
$argList = @(); if ($Folder) { $argList = @('"' + $Folder + '"') }
$proc = if ($argList.Count) { Start-Process -FilePath $Exe -ArgumentList $argList -PassThru } else { Start-Process -FilePath $Exe -PassThru }
$problems = @()
try {
    $ready = $false
    for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
        Start-Sleep -Milliseconds 500
        # the page's scripts must have run too (S comes from core.js): readyState alone raced with them once
        try { $ready = (Invoke-Page "document.readyState === 'complete' && typeof S !== 'undefined'") -eq $true } catch { }
    }
    if (-not $ready) { throw 'strona nie wystartowała w 30 s' }

    # syntax of every local script (a syntax error stops the whole file silently). The page policy (#69) forbids
    # new Function in page code; DevTools may still use it, but only before the first await: so load first, then compile.
    $count = Invoke-Page @'
(async () => {
  window.__smoke = [];
  for (const s of document.querySelectorAll('script[src]')) {
    if (/^https?:/.test(s.getAttribute('src'))) continue;
    window.__smoke.push([s.getAttribute('src'), await (await fetch(s.src)).text()]);
  }
  return window.__smoke.length;
})()
'@
    if (-not $count) { $problems += 'składnia: brak skryptów do sprawdzenia' }
    $syntax = (Invoke-Page @'
(() => {
  const out = [];
  for (const [name, src] of window.__smoke) { try { new Function(src); } catch (e) { out.push('składnia ' + name + ': ' + e.message); } }
  // the check itself must work: a broken script has to give a SyntaxError
  try { new Function('let ='); out.push('składnia: sprawdzanie nie działa'); } catch (e) { if (!(e instanceof SyntaxError)) out.push('składnia: sprawdzanie nie działa'); }
  delete window.__smoke;
  return JSON.stringify(out);
})()
'@) | ConvertFrom-Json
    $problems += @($syntax)

    $js = @'
(async () => {
  const out = [];
  // 1. the syntax of the scripts is checked before this block
  // 2. wait for the photo list (when a folder was given), then open every tab and come back
  for (let i = 0; i < 120 && S.roots.length && !S.photos.length; i++) await new Promise((r) => setTimeout(r, 500));
  for (const v of ['dups', 'map', 'cal', 'photos']) {
    try { setView(v); } catch (e) { out.push('zakładka ' + v + ': ' + e.message); }
    await new Promise((r) => setTimeout(r, 700));
  }
  // 3. category tiles: two kinds together, then back to all
  try {
    const b = (k) => document.querySelector('#kindSeg [data-kind="' + k + '"]');
    b('img').click(); b('vid').click();
    if (S.kind !== 'img,vid') out.push('kafelki: oczekiwano img,vid, jest ' + S.kind);
    b('all').click();
    if (S.kind !== 'all') out.push('kafelki: oczekiwano all, jest ' + S.kind);
  } catch (e) { out.push('kafelki: ' + e.message); }
  // 4. calendar navigator (a year, then back) and the context menu of the first tile (opened and closed, no action)
  if (S.photos.length) {
    try {
      const y = document.querySelector('#sideNav [data-y]');
      if (y) { y.click(); if (!S.period) out.push('kalendarz: klik w rok nie wybrał okresu'); setPeriod(null, 'years'); }
      await new Promise((r) => setTimeout(r, 300));
      const t = document.querySelector('#photoGrid .tile');
      if (t) {
        t.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: 200, clientY: 200 }));
        if ($('#ctx').hidden || !$('#ctx').querySelector('[data-ctx="open"]')) out.push('menu: nie otworzyło się');
        closeCtx();
      }
    } catch (e) { out.push('kalendarz / menu: ' + e.message); }
  }
  // 5. the map's own kind switches
  try {
    setView('map');
    await new Promise((r) => setTimeout(r, 500));
    const m = (k) => document.querySelector('#mapKindSeg [data-kind="' + k + '"]');
    if (kindStr(kindSet('mine')) !== 'img,vid') out.push('mapa: dawne "bez Inne i zrzutów" to nie zdjęcia + filmy');
    m('all').click(); m('shot').click(); m('other').click();
    if (S.mapKind !== 'shot,other') out.push('mapa: oczekiwano shot,other, jest ' + S.mapKind);
    m('all').click();
    if (S.mapKind !== 'all') out.push('mapa: oczekiwano all, jest ' + S.mapKind);
    setView('photos');
  } catch (e) { out.push('mapa: ' + e.message); }
  return JSON.stringify({ problems: out, photos: S.photos.length, view: S.view });
})()
'@
    $r = (Invoke-Page $js) | ConvertFrom-Json
    $problems += @($r.problems)
    Write-Host ("zdjęć na liście: {0}, widok: {1}" -f $r.photos, $r.view)
    # 6. the window never leaves our own page (a link or redirect to another site is cancelled)
    Invoke-Page "setTimeout(() => location.assign('https://example.com/'), 0); 1" | Out-Null
    Start-Sleep -Milliseconds 1500
    $origin = Invoke-Page 'location.origin'
    if ($origin -notlike 'http://127.0.0.1*') { $problems += "okno przeszło na obcą stronę: $origin" }
    Start-Sleep -Milliseconds 800 # errors reported by the page reach the log
    $log = Join-Path $prof 'fototeka.log'
    if (Test-Path $log) { $problems += @(Get-Content $log -Encoding UTF8 | Where-Object { $_ -match 'strona: ' }) }
}
catch { $problems += $_.Exception.Message }
finally {
    if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue; $proc.WaitForExit(10000) | Out-Null }
    Start-Sleep -Milliseconds 500
    Remove-Item -Recurse -Force $prof -ErrorAction SilentlyContinue
}
$problems = @($problems | Where-Object { $_ })
if ($problems.Count) { Write-Host 'PROBLEMY:'; $problems | ForEach-Object { Write-Host " - $_" }; exit 1 }
Write-Host 'OK: składnia, zakładki i kafelki bez błędów'
