using System.Diagnostics;
using System.Text.Json.Nodes;
using Fototeka.WindowTest;
using static Fototeka.WindowTest.Screen;

// The window test: what the unit tests can't see. Starts a built Fototeka.exe on a throw-away profile with generated
// pictures and videos, uses it like a person would and looks at the screen. README.md says when to run it.
//   dotnet run --project tests\Fototeka.WindowTest -- <Fototeka.exe> [--vlc both|installed|bundled] [--start]
// --start: only the checks of how the window opens again (four short starts, about 20 s).
// --attach <port>: only the checks of the page, in a page that is already open (no window, no videos).

if (args.Length == 0) { Console.WriteLine("Użycie: Fototeka.WindowTest <Fototeka.exe> [--vlc both|installed|bundled] [--start] | --attach <port>"); return 2; }
string? Option(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
// frames and logs stay in the repository's own .test-tmp (like tools\smoke.ps1), not on the system disk
var repo = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(repo, "Fototeka.slnx"))) repo = Path.GetDirectoryName(repo) ?? throw new InvalidOperationException("uruchom test z repozytorium");
var work = Path.Combine(repo, ".test-tmp", "window");
int failed = 0;

if (Option("--attach") is { } attach)
{
    using var page = await Page.Connect(int.Parse(attach), TimeSpan.FromSeconds(5));
    var t = new Checks(page, 0, 0, work);
    await t.PageOnly();
    failed = t.Failed;
}
else
{
    UseRealPixels();
    var exe = Path.GetFullPath(args[0]);
    if (!File.Exists(exe)) { Console.WriteLine("Brak pliku: " + exe); return 2; }
    Console.WriteLine($"{exe}\nwersja {FileVersionInfo.GetVersionInfo(exe).ProductVersion}");
    failed += await Reopen(exe);
    if (!args.Contains("--start")) foreach (var vlc in Option("--vlc") switch { "installed" => new[] { "installed" }, "bundled" => ["bundled"], _ => ["installed", "bundled"] })
        failed += await Run(exe, vlc);
}
Console.WriteLine(failed == 0 ? "\nOK: wszystko przeszło" : $"\nNIE PRZESZŁO: {failed}");
return failed == 0 ? 0 : 1;

async Task<int> Run(string exe, string vlc)
{
    Console.WriteLine($"\n== {(vlc == "bundled" ? "wbudowany VLC (jak na komputerze bez VLC)" : "zainstalowany VLC")} ==");
    var dir = Path.Combine(work, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + vlc);
    var photos = Path.Combine(dir, "zdjecia");
    Directory.CreateDirectory(photos);
    foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "media"))) File.Copy(f, Path.Combine(photos, Path.GetFileName(f)));
    const int port = 9336;
    var start = new ProcessStartInfo(exe) { UseShellExecute = false };
    start.ArgumentList.Add(photos);
    // its own data folder: never the user's photos, settings or scheduled tasks
    start.Environment["FOTOTEKA_DATA"] = Path.Combine(dir, "dane");
    start.Environment["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = $"--remote-debugging-port={port}";
    if (vlc == "bundled") start.Environment["FOTOTEKA_VLC"] = "bundled"; else start.Environment.Remove("FOTOTEKA_VLC");
    using var proc = Process.Start(start)!;
    var bad = 1;
    try
    {
        using var page = await Page.Connect(port, TimeSpan.FromSeconds(30));
        if (!await page.Until("typeof S !== 'undefined' && S.photos && S.photos.length >= 23", 30000)) throw new InvalidOperationException("zdjęcia demo nie wczytały się w 30 s");
        var main = Windows(proc.Id).OrderByDescending(w => w.W * w.H).First().Hwnd;
        var t = new Checks(page, main, proc.Id, dir);
        await t.Thumbnails();
        await t.PageOnly();
        await t.WindowChecks();
        t.Log(Path.Combine(dir, "dane", "fototeka.log"));
        bad = t.Failed;
    }
    catch (Exception ex) { Console.WriteLine("  ✗ test przerwany: " + ex.Message); }
    finally
    {
        if (!proc.HasExited) { proc.Kill(true); proc.WaitForExit(10000); }
    }
    // this run's own folder; kept after a failure (frames, log)
    if (bad == 0) for (int i = 0; i < 10 && Directory.Exists(dir); i++) try { Directory.Delete(dir, true); } catch { Thread.Sleep(500); }
    else Console.WriteLine("  ślady: " + dir);
    return bad;
}

// The window opens the way it was closed: maximized or not, the same size and place (22.12.2026).
async Task<int> Reopen(string exe)
{
    Console.WriteLine("\n== okno po ponownym uruchomieniu ==");
    var dir = Path.Combine(work, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-start");
    Directory.CreateDirectory(dir);
    const int port = 9336;
    int bad = 0;
    void Say(string name, string? problem) { if (problem != null) bad++; Console.WriteLine(problem == null ? $"  ✓ {name}" : $"  ✗ {name}: {problem}"); }
    async Task Session(Func<Page, nint, Task> use)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.Environment["FOTOTEKA_DATA"] = Path.Combine(dir, "dane"); // never the user's own
        start.Environment["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = $"--remote-debugging-port={port}";
        using var proc = Process.Start(start)!;
        try
        {
            using var page = await Page.Connect(port, TimeSpan.FromSeconds(30));
            if (!await page.Until("typeof S !== 'undefined' && !!window.fotoWinState", 30000)) throw new InvalidOperationException("strona nie wczytała się w 30 s");
            await Task.Delay(500);
            await use(page, Windows(proc.Id).OrderByDescending(w => w.W * w.H).First().Hwnd);
            await Send(page, "close");
            if (!proc.WaitForExit(15000)) throw new InvalidOperationException("program nie zamknął się w 15 s");
        }
        finally { if (!proc.HasExited) { proc.Kill(true); proc.WaitForExit(10000); } }
    }
    async Task Send(Page page, string msg) { await page.Eval($"setTimeout(() => chrome.webview.postMessage('{msg}'), 0); 1"); await Task.Delay(500); }
    try
    {
        (int, int, int, int) mine = default, seen;
        await Session(async (page, w) =>
        {
            Say("pierwszy start: zwykłe okno", Maximized(w) ? "zmaksymalizowane" : null);
            var p = Place(w);
            Move(w, p.Left + 30, p.Top + 20, p.W - 60, p.H - 40);
            await Task.Delay(500);
            mine = Place(w);
            await Send(page, "max");
        });
        await Session(async (page, w) =>
        {
            Say("zamknięte zmaksymalizowane: otwiera się zmaksymalizowane", Maximized(w) ? null : "zwykłe okno");
            Say("przycisk pokazuje „Przywróć”", (bool)(await page.Eval("$('#winMax').title === t('Przywróć')"))! ? null : "pokazuje „Maksymalizuj”");
            await Send(page, "max");
            seen = Place(w);
            Say("przywrócone ma rozmiar i miejsce sprzed maksymalizacji", !Maximized(w) && seen == mine ? null : $"{mine} → {seen}");
            await Send(page, "max");
            await Send(page, "min");
        });
        await Session(async (page, w) =>
        {
            Say("zamknięte z paska zadań po zminimalizowaniu: dalej zmaksymalizowane", Maximized(w) ? null : "zwykłe okno");
            await Send(page, "max");
        });
        await Session((_, w) =>
        {
            seen = Place(w);
            Say("zamknięte jako zwykłe okno: ten sam rozmiar i miejsce", !Maximized(w) && seen == mine ? null : $"{mine} → {seen}");
            return Task.CompletedTask;
        });
    }
    catch (Exception ex) { Say("test przerwany", ex.Message); }
    if (bad == 0) for (int i = 0; i < 10 && Directory.Exists(dir); i++) try { Directory.Delete(dir, true); } catch { Thread.Sleep(500); }
    else Console.WriteLine("  ślady: " + dir);
    return bad;
}

sealed class Checks(Page page, nint main, int pid, string dir)
{
    public int Failed { get; private set; }

    async Task Check(string name, Func<Task<string?>> run)
    {
        string? problem;
        try { problem = await run(); }
        catch (Exception ex) { problem = ex.Message; try { await Close(); } catch { /* the page is gone: the next check says so */ } }
        if (problem != null) Failed++;
        Console.WriteLine(problem == null ? $"  ✓ {name}" : $"  ✗ {name}: {problem}");
    }

    /// <summary>A check that reads the screen. The window comes to the top first and is watched all the time: with another
    /// program over it the pixels say nothing about Fototeka, so the check runs again, and a window that stays covered is
    /// reported as that and not as a fault of the program.</summary>
    Task CheckScreen(string name, Func<Task<string?>> run) => Check(name, async () =>
    {
        for (int attempt = 1; ; attempt++)
        {
            string? over = await Front(), problem = null;
            if (over == null)
            {
                using var stop = new CancellationTokenSource();
                var watch = Task.Run(async () => { while (!stop.IsCancellationRequested && over == null) { over = Cover(main, pid); await Task.Delay(15); } });
                try { problem = await run(); } finally { stop.Cancel(); await watch; }
                if (over == null) return problem;
            }
            if (attempt == 3) return $"TEST NIEWAŻNY, okno zasłania {over}";
            Console.WriteLine($"    (okno zasłoniło {over}, sprawdzam jeszcze raz)");
            await Close();
        }
    });

    /// <summary>Puts the window on top; null when it really is there, else what covers it.</summary>
    async Task<string?> Front()
    {
        string? over = null;
        for (int k = 0; k < 20; k++)
        {
            OnTop(main);
            await Task.Delay(50);
            if ((over = Cover(main, pid)) == null) return null;
        }
        return over;
    }

    /// <summary>The p… files in the order of their names: white, video, black, video, white…</summary>
    const string Album = "S.photos.filter((p) => /^p\\d/.test(p.n)).sort((a, b) => a.n.localeCompare(b.n))";
    Task Open(int i) => page.Eval($"openLightbox({Album}, {i}); 1");
    async Task Close() { await page.Eval("if (!lb.hidden) closeLightbox(); clearSel(); 1"); await Task.Delay(100); }
    async Task<int> Index() => (int)(await page.Eval("LB.i"))!;

    /// <summary>First of all, right after the list is there: the grid asks for the same thumbnails at once, and later on
    /// they are ready however long they took.</summary>
    public Task Thumbnails() => Check("miniatury wszystkich filmów w 5 s od startu", async () => (string?)await page.Eval($$"""
            const videos = {{Album}}.filter((p) => p.v);
            if (videos.length !== 4) return `na liście są ${videos.length} filmy demo zamiast 4`;
            const out = await Promise.all(videos.map(async (p) => {
              const t0 = performance.now(), img = new Image();
              img.src = thumbUrl(p);
              const ok = await img.decode().then(() => true, () => false), ms = Math.round(performance.now() - t0);
              return ok && ms <= 5000 ? null : `${p.n} ${ok ? (ms / 1000).toFixed(1) + ' s' : 'brak miniatury'}`;
            }));
            return out.filter(Boolean).join(', ') || null;
            """));

    public async Task PageOnly()
    {
        await page.Eval("document.querySelectorAll('#modal:not([hidden])').forEach((m) => { m.hidden = true; }); setView('photos'); 1"); // e.g. "Co nowego"

        await Check("zaznaczenie zdjęcia nie rusza siatki", async () => (string?)await page.Eval("""
            const wait = () => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(r, 30))));
            const now = () => { const r = $('#photoGrid .tile').getBoundingClientRect(), g = $('#photoScroll').getBoundingClientRect();
              return [$('#photoGrid').clientWidth, Math.round(VG.height), VG.rows.length, Math.round(r.left - g.left), Math.round(r.top - g.top), Math.round(r.width), Math.round(r.height)].join('/'); };
            const shape = S.shape, tile = S.tile, bad = [];
            $('#photoScroll').scrollTop = 0;
            for (const s of ['ratio', 'square'])
              for (let z = 100; z <= 1000; z += z < 330 ? 15 : 150) {
                S.shape = s; setTile(z); await wait();
                const before = now();
                selectItems([S.list[0]], true); updateSelBar(); await wait();
                const on = now();
                clearSel(); await wait();
                const after = now();
                if (before !== on || before !== after) bad.push(`${s} ${S.tile}: ${before} → ${on} → ${after}`);
              }
            S.shape = shape; setTile(tile); await wait();
            return bad.length ? `${bad.length} układów, np. ${bad[0]}` : null;
            """));

        await Check("ostatni wiersz siatki da się przewinąć nad pasek zaznaczenia", async () => (string?)await page.Eval("""
            const wait = () => new Promise((r) => setTimeout(r, 150));
            const tile = S.tile;
            setTile(320); selectItems([S.list[0]], true); updateSelBar(); await wait();
            $('#photoScroll').scrollTop = 1e7; await wait();
            const last = Math.max(...[...document.querySelectorAll('#photoGrid .tile')].map((e) => e.getBoundingClientRect().bottom));
            const bar = $('#selBar').getBoundingClientRect().top;
            clearSel(); setTile(tile); $('#photoScroll').scrollTop = 0; await wait();
            return last > bar ? `kafelek kończy się na ${Math.round(last)}, pasek zaczyna na ${Math.round(bar)}` : null;
            """));

        await Check("panel danych chowa się (ⓘ, P), zdjęcie rośnie, wybór zostaje", async () =>
        {
            if ((bool)(await page.Eval("!$('#lbInfoBtn')"))!) return "nie ma przycisku ⓘ";
            await Open(0); await Task.Delay(400);
            const string state = "[lb.classList.contains('noinfo'), $('.lb-stage').clientWidth].join()";
            var shown = (string)(await page.Eval(state))!;
            await page.P(); await Task.Delay(150);
            var hidden = (string)(await page.Eval(state))!;
            await page.Right(); await page.Right(); await Task.Delay(300);
            var next = (string)(await page.Eval(state))!;
            var stored = (bool)(await page.Eval("pref('lbInfoHidden', false)"))!;
            await page.Eval("$('#lbInfoBtn').click(); 1"); await Task.Delay(150);
            var back = (string)(await page.Eval(state))!;
            await Close();
            if (!shown.StartsWith("false") || !hidden.StartsWith("true") || next != hidden || !stored || back != shown) return $"{shown} → {hidden} → {next} → {back}, zapisane: {stored}";
            return int.Parse(hidden[5..]) > int.Parse(shown[6..]) ? null : "zdjęcie nie dostało więcej miejsca";
        });

        await Check("dzwonek na ⚙ i informacja o nowej wersji", async () => (string?)await page.Eval("""
            const real = UPD, wait = () => new Promise((r) => setTimeout(r, 60)), bad = [];
            const st = (o) => ({ enabled: true, store: true, bell: false, waiting: false, auto: true, phase: 'idle', status: 'none', progress: 0, ...o });
            const bell = () => !!$('#setBtn .bell'), seen = (id) => $(id).offsetParent !== null, top = () => $('.set-body').firstElementChild.id === 'setUpdates';
            const open = async () => { $('#setBtn').click(); await wait(); };
            if (bell()) bad.push('dzwonek bez nowej wersji');
            updShow(st({ bell: true, waiting: true })); await open();
            if (!bell()) bad.push('nie ma dzwonka');
            if (!top() || !seen('#updStore') || !seen('#updLater') || seen('#updGitActs')) bad.push('Sklep: zła treść Ustawień');
            closeSettings(); updShow(st({ waiting: true })); await open(); // "Nie teraz"
            if (bell() || !seen('#updStore') || seen('#updLater')) bad.push('po „Nie teraz”: zły stan');
            closeSettings(); updShow(st({})); await open(); // updated
            if (bell() || top() || seen('#updStore') || !seen('#updAuto')) bad.push('po aktualizacji: zły stan');
            closeSettings(); updShow(st({ store: false, bell: true, waiting: true, status: 'available', version: '9.9.9', canInstall: true })); await open();
            if (!bell() || !top() || !seen('#updInstall') || seen('#updStore')) bad.push('GitHub: zła treść Ustawień');
            closeSettings(); if (real) updShow(real); else updBell(false);
            return bad.join(', ') || null;
            """));

        await Check("„Co nowego” ma całą historię i zawsze otwiera się na górze", async () => (string?)await page.Eval("""
            const wait = () => new Promise((r) => setTimeout(r, 400)), box = $('#modal .modal-box'), bad = [];
            for (let i = 0; i < 2; i++) {
              showWhatsNew(false); await wait();
              const n = box.querySelectorAll('.wn-ver').length;
              if (n < 11) bad.push('wersji: ' + n);
              if (box.scrollTop) bad.push('otwarte przewinięte: ' + box.scrollTop);
              box.scrollTop = 9999;
              if (!box.scrollTop) bad.push('lista się nie przewija');
              $('#modalActs .primary').click(); await wait();
            }
            return bad.join(', ') || null;
            """));

        await Check("największe kafelki: dalsze powiększanie niczego nie zmienia, a krok wielkości nie wyostrza od nowa", async () => (string?)await page.Eval("""
            const wait = (ms) => new Promise((r) => setTimeout(r, ms)), was = [S.tile, S.shape], bad = [];
            const wheel = (d) => $('#photoScroll').dispatchEvent(new WheelEvent('wheel', { deltaY: d, ctrlKey: true, bubbles: true, cancelable: true }));
            const seen = () => [...$('#photoGrid').querySelectorAll('.tile')].filter((t) => { const r = t.getBoundingClientRect(), s = $('#photoScroll').getBoundingClientRect(); return r.bottom > s.top && r.top < s.bottom && !t.classList.contains('video'); });
            for (const shape of ['ratio', 'square']) {
              S.shape = shape; vgridLayout(true); $('#photoScroll').scrollTop = 0; setTile(tileMax());
              for (let i = 0; i < 40 && !seen().every((t) => t.querySelector('img.big')); i++) await wait(100);
              if (!seen().length || !seen().every((t) => t.querySelector('img.big'))) { bad.push(shape + ': brak ostrej wersji'); continue; }
              const tiles = seen(), top = $('#photoScroll').scrollTop;
              for (let i = 0; i < 4; i++) { wheel(-100); await wait(30); }
              if (!tiles.every((t) => t.isConnected) || $('#photoScroll').scrollTop !== top) bad.push(shape + ': kafelki ułożone od nowa');
              setTile(tileMax() * 0.94); // one step down: what was sharp is sharp at once
              const again = seen().filter((t) => tiles.some((o) => o.dataset.id === t.dataset.id));
              if (!again.length || !again.every((t) => t.querySelector('img.big'))) bad.push(shape + ': ostra wersja wczytuje się od nowa');
            }
            S.shape = was[1]; vgridLayout(true); setTile(was[0]);
            return bad.join(', ') || null;
            """));

        await Check("Ctrl + kółko w dół wychodzi z pustego miesiąca i roku, także przy dużych kafelkach", async () => (string?)await page.Eval("""
            const wait = (ms) => new Promise((r) => setTimeout(r, ms)), was0 = S.photos, bad = [];
            // the demo files are almost all from one month: some get other dates here (only in the page's list)
            const dated = (p, k) => ({ ...p, t: k + p.t.slice(7), day: k + p.day.slice(7), y: +k.slice(0, 4), m: +k.slice(5) });
            const all = was0.map((p, i) => dated(p, i < 2 ? '2024-05' : i < 5 ? '2025-08' : '2025-09'));
            const wheel = (el, d) => el.dispatchEvent(new WheelEvent('wheel', { deltaY: d, ctrlKey: true, bubbles: true, cancelable: true }));
            const state = () => `${ZO.level} ${S.period ? S.period.y + '-' + (S.period.m || '') : 'wszystko'} ${document.querySelectorAll('#zoGrid .zo-card').length > 0}`;
            const was = [S.tile, S.period, S.cal.level], one = all.find((p) => all.some((q) => q.y === p.y && q.m !== p.m) && all.some((q) => q.y !== p.y));
            if (!one) return 'za mało zdjęć do sprawdzenia';
            const { y, m } = one;
            const go = async (name, left, P, want) => {
              S.photos = all; setPeriod(P, P.m ? 'days' : 'months');
              S.photos = left; renderPhotos(); await wait(400);
              if (S.list.length || $('#photoEmpty').hidden) bad.push(name + ': okres nie jest pusty');
              wheel($('#photoScroll'), -100); await wait(50);
              if (ZO.level) bad.push(name + ': kółko w górę też wychodzi');
              wheel($('#photoEmpty'), 100); await wait(400);
              if (state() !== want) bad.push(`${name}: ${state()} zamiast ${want}`);
              if (ZO.level) zoExit(null, null);
              await wait(400);
            };
            try {
              setTile(300);
              await go('miesiąc', all.filter((p) => p.y !== y || p.m !== m), { y, m }, `months ${y}- true`);
              await go('rok', all.filter((p) => p.y !== y), { y }, 'years wszystko true');
              await go('miesiąc w pustym roku', all.filter((p) => p.y !== y), { y, m }, 'years wszystko true');
              await go('brak zdjęć', [], { y, m }, `null ${y}-${m} false`);
            } finally { S.photos = was0; if (ZO.level) zoExit(null, null); setTile(was[0]); setPeriod(was[1], was[2]); await wait(400); }
            return bad.join(', ') || null;
            """));

        await Check("przyklejony tytuł roku ustępuje następnemu: dwa tytuły nigdy nie leżą na sobie", async () => (string?)await page.Eval("""
            const sc = $('#photoScroll'), was = [S.group, S.tile, sc.scrollTop], photos0 = S.photos, bad = [], frame = () => new Promise((r) => requestAnimationFrame(() => setTimeout(r, 20)));
            try {
              const src = photos0.filter((p) => !p.v); // three years, few photos in each
              S.photos = Array.from({ length: 60 }, (_, i) => { const y = 2024 - (i / 20 | 0); return { ...src[i % src.length], y, m: 5, t: `${y}-05-01T12:00:00`, day: `${y}-05-01` }; });
              S.group = 'year'; setTile(200); renderPhotos();
              const next = VG.rows.filter((r) => r.h)[1].top, off = $('#photoGrid').getBoundingClientRect().top - sc.getBoundingClientRect().top + sc.scrollTop;
              for (const d of [60, 46, 35, 20, 5, 0, -10, -60]) {
                sc.scrollTop = off + next - d;
                await frame();
                const heads = [...document.querySelectorAll('#photoGrid .vh')].filter((e) => e.offsetParent && getComputedStyle(e).visibility !== 'hidden').map((e) => ({ y: e.getBoundingClientRect().top, t: e.querySelector('.vt').textContent, stick: !!e.closest('#vgStick') }));
                const st = heads.find((h) => h.stick), top = sc.getBoundingClientRect().top;
                const over = st && heads.find((h) => !h.stick && h.t !== st.t && h.y > st.y && h.y < st.y + 45.5 && h.y < top + 46);
                if (over) bad.push(`${d}px przed następnym: ${st.t} i ${over.t} odległe o ${Math.round(over.y - st.y)}px`);
                if (d > 0 && st?.t !== '2024' || d < 0 && st?.t !== '2023') bad.push(`${d}px: na górze ${st?.t}`);
              }
            } finally { S.photos = photos0; S.group = was[0]; setTile(was[1]); S.dirty.photos = true; renderPhotos(); sc.scrollTop = was[2]; }
            return bad.join(', ') || null;
            """));

        await Check("pasek o niezapisanych zmianach mówi, co się stało, i znika po zapisie", async () => (string?)await page.Eval("""
            const bar = $('#unsavedBar'), bad = [], top = () => $('#photoScroll').getBoundingClientRect(), before = top();
            for (const [p, text] of [[{ reason: 'full', drive: 'D:' }, t('Dysk {0} jest pełny.', 'D:')], [{ reason: 'denied', drive: 'D:' }, t('Windows nie pozwala pisać w folderze z danymi Fototeki.')], [{ reason: 'other', drive: 'D:' }, t('Dysk z danymi Fototeki nie odpowiada albo inny program blokuje plik.')]]) {
              window.fotoUnsaved(p);
              const r = bar.getBoundingClientRect(), b = $('#unsavedRetry').getBoundingClientRect();
              if (bar.hidden || !bar.textContent.includes(text)) bad.push(p.reason + ': nie ma przyczyny');
              if (b.right > innerWidth || bar.scrollWidth > bar.clientWidth) bad.push(p.reason + ': przycisk poza oknem');
              if (r.top < $('header.top').getBoundingClientRect().bottom - 1 || top().bottom > innerHeight + 1 || top().top < r.bottom) bad.push(p.reason + ': zasłania siatkę');
            }
            window.fotoUnsaved(null);
            if (!bar.hidden || $('#toast').hidden) bad.push('nie znika albo nie mówi, że zapisano');
            if (Math.abs(top().height - before.height) > 1) bad.push('siatka nie wróciła na miejsce');
            $('#toast').hidden = true;
            return bad.join(', ') || null;
            """));

        await Check("Duplikaty: liczby przy rodzajach to tyle grup, ile lista pokaże", async () => (string?)await page.Eval("""
            const was = [S.photos, S.hash, S.dupMode], bad = [], n = (id) => $(id).textContent.trim();
            try {
              const two = was[0].slice(0, 2).map((p, i) => ({ ...p, id: 900001 + i }));
              S.photos = [...was[0], ...two]; S.byId = new Map(S.photos.map((p) => [p.id, p]));
              S.hash = { groups: two.map((p, i) => [was[0][i].id, p.id]) };
              for (const [mode, id] of [['name', '#dupNameN'], ['content', '#dupContentN']]) {
                S.dupMode = mode; computeDups();
                if (n(id) !== `(${nf.format(S.dupGroups.length)})` || S.dupGroups.length < 2) bad.push(`${mode}: ${n(id)}, a grup ${S.dupGroups.length}`);
              }
              if (n('#dupContentN') !== `(${$('#dupBadge').textContent})`) bad.push('inna liczba niż na zakładce');
              S.photos = was[0].slice(0, 1); S.hash = { groups: [] }; computeDups();
              if (n('#dupNameN') || n('#dupContentN')) bad.push('nawias przy zerze');
            } finally { [S.photos, S.hash, S.dupMode] = was; S.byId = new Map(S.photos.map((p) => [p.id, p])); computeDups(); }
            return bad.join(', ') || null;
            """));

        await Check("pusta siatka wymienia włączone filtry, każdy da się usunąć osobno i wszystkie naraz", async () => (string?)await page.Eval("""
            const bad = [], was = { f: { ...S.f }, favOnly: S.favOnly, kind: S.kind }, box = $('#photoEmpty'), day = S.photos[0].day;
            const chips = () => box.querySelectorAll('[data-foff]').length, set = (o) => { Object.assign(S, o); filtersOff([]); };
            try {
              set({ favOnly: false, kind: 'all', f: { ...NO_FILTERS, from: '2999-01-01', cam: '__none' } });
              if (box.hidden || chips() !== 2) bad.push(`etykiet: ${chips()} zamiast 2`);
              const left = S.photos.filter((p) => !p.c).length;
              if (left && !box.textContent.includes(plikow(left))) bad.push('brak podpowiedzi, ile byłoby bez filtra');
              box.querySelector('[data-foff]').click();
              if (S.f.cam || $('#fCam').value || S.f.from !== '2999-01-01' || chips() !== 1) bad.push('✕ nie usuwa jednego filtra');
              box.querySelector('[data-fall]').click();
              if (S.list.length !== S.photos.length || $('#fFrom').value || $('#filtersBadge').textContent || !box.hidden) bad.push('„Wyczyść filtry” nie czyści');
              set({ f: { ...NO_FILTERS, from: '2999-01-01', to: day } });
              box.querySelector('[data-fswap]')?.click();
              if (S.f.from !== day || S.f.to !== '2999-01-01' || !S.list.length) bad.push('„Zamień daty” nie zamienia');
            } finally { set(was); }
            return bad.join(', ') || null;
            """));

        await Check("„Cofnij” po I i S w podglądzie przywraca dokładnie poprzedni stan", async () => (string?)await page.Eval("""
            const until = async (ok) => { for (let i = 0; i < 60 && !ok(); i++) await new Promise((r) => setTimeout(r, 50)); return ok(); };
            const key = (k) => document.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));
            const p = S.photos.find((x) => !x.v && !x.o && !x.sm), state = () => [!!p.o, !!p.ss, !!p.sm].join(), bad = [];
            const go = async (k, name) => {
              const before = state();
              key(k);
              if (!await until(() => state() !== before && !$('#toastAct').hidden && !$('#toast').hidden)) { bad.push(name + ': nie ma „Cofnij”'); return; }
              $('#toastAct').click();
              if (!await until(() => state() === before)) bad.push(`${name}: ${state()} zamiast ${before}`);
            };
            openLightbox([p], 0);
            await go('i', 'I'); await go('s', 'S');
            await setShot([p], !p.ss); // chosen by hand now: Undo must bring back that, not the automatic rule
            await go('s', 'S po ręcznym wyborze');
            await undoMark('shot', [[p.id, null]]);
            closeLightbox();
            return bad.join(', ') || null;
            """));

        await Check("panel podglądu: po I, S i F nic się nie przesuwa, a „Rodzaj” jest zawsze", async () => (string?)await page.Eval("""
            const until = async (ok) => { for (let i = 0; i < 60 && !ok(); i++) await new Promise((r) => setTimeout(r, 50)); return ok(); };
            const key = (k) => document.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));
            const shape = () => [...document.querySelectorAll('#lbInfo dt, #lbInfo dd, #lbInfo .acts button')].map((e) => { const r = e.getBoundingClientRect(); return [r.x, r.y, r.width, r.height].map(Math.round).join(); }).join(' ');
            const kind = () => { const dt = [...document.querySelectorAll('#lbInfo dt')].find((e) => e.textContent === t('Rodzaj')); return dt ? dt.nextElementSibling.textContent : 'brak'; };
            const p = S.photos.find((x) => !x.v && !x.o && !x.ss && !x.sm && !x.f && !x.mp), bad = [], hidden = lb.classList.contains('noinfo');
            openLightbox([p], 0); setLbInfo(true);
            const before = shape(), want = { i: t('Inne'), s: t('Zrzut ekranu'), f: t('Zdjęcie') };
            if (kind() !== t('Zdjęcie')) bad.push('zwykłe zdjęcie: ' + kind());
            for (const [k, on] of [['i', () => p.o], ['s', () => p.ss], ['f', () => p.f]]) {
              key(k); await until(on); await new Promise((r) => setTimeout(r, 50));
              if (kind() !== want[k]) bad.push(`${k}: ${kind()} zamiast ${want[k]}`);
              if (shape() !== before) bad.push(k + ': panel się przesunął');
              key(k); await until(() => !on());
            }
            await undoMark('shot', [[p.id, null]]);
            setLbInfo(!hidden); closeLightbox();
            return bad.join(', ') || null;
            """));

        await Check("podgląd: zdjęcie obrócone w trakcie wczytywania zostaje obrócone, a długa nazwa nie przesuwa panelu", async () => (string?)await page.Eval("""
            const wait = (ms) => new Promise((r) => setTimeout(r, ms)), bad = [];
            const p = S.photos.find((x) => !x.v && !x.np && !x.mp), was = { mt: p.mt, n: p.n }, hidden = lb.classList.contains('noinfo');
            openLightbox([p], 0); setLbInfo(true); // the picture is loading now
            p.mt += 1; lbShowTurned(p);            // and the turned one comes under a new address (rotateItem)
            await wait(1500);
            if (!lbImg.src.endsWith(viewUrl(p))) bad.push('wrócił obraz sprzed obrotu');
            const top = (n) => { p.n = n; renderLbInfo(); return Math.round($('#lbInfo dl').getBoundingClientRect().y); };
            const tops = ['a.jpg', 'Screenshot_20190910-134820_upday.jpg', 'x'.repeat(150) + '.jpg'].map(top);
            if (new Set(tops).size > 1) bad.push('nazwa przesuwa panel: ' + tops.join(', '));
            Object.assign(p, was);
            setLbInfo(!hidden); closeLightbox();
            return bad.join(', ') || null;
            """));

        await Check("panel podglądu: każdy plik ma te same wiersze i przyciski w tych samych miejscach", async () => (string?)await page.Eval("""
            const base = S.photos.find((x) => !x.v && !x.np), video = S.photos.find((x) => x.v), hidden = lb.classList.contains('noinfo'), bad = [];
            const no = { la: null, lo: null, c: '', mp: false, ss: false, o: false, f: false, sm: false, e: true, w: 1200, h: 1600 };
            const make = (n, o) => ({ ...base, ...no, n, ...o });
            const all = [
              ['zrzut bez danych', make('Screenshot_20210912-140404_Samsung Experience Home.jpg', { ss: true, e: false, d: 'C:\\Users\\x\\Pictures\\Telefon\\Samsung Galaxy\\DCIM\\Screenshots\\2021' })],
              ['zdjęcie z aparatem i GPS', make('20220208_195237.jpg', { la: 52.22967, lo: 21.01223, c: 'samsung SM-G991B', d: 'D:\\Foto' })],
              ['ruchome, bez wymiarów, długi aparat', make('a.heic', { mp: true, w: 0, h: 0, c: 'Canon Canon EOS-1D X Mark III Professional' })],
              ['długa nazwa, ulubione, inne', make('x'.repeat(150) + '.jpg', { f: true, o: true, s: 12345678901 })],
              ['film', { ...(video || base), ...no, v: true, du: 20, n: 'film.mp4' }],
            ];
            const list = LB.list, at = LB.i, wasHidden = lb.hidden;
            lb.hidden = false; setLbInfo(true);
            const shape = (p) => {
              LB.list = [p]; LB.i = 0; renderLbInfo();
              return [...document.querySelectorAll('#lbInfo dt, #lbInfo dd, #lbInfo .acts button')].filter((e) => !['map', 'motion', 'vlc'].includes(e.dataset.act))
                .map((e) => { const r = e.getBoundingClientRect(); return [r.x, r.y, r.width, r.height].map(Math.round).join(); }).join(' ');
            };
            const want = shape(all[0][1]);
            for (const [name, p] of all.slice(1)) if (shape(p) !== want) bad.push(name);
            LB.list = list; LB.i = at; lb.hidden = wasHidden; setLbInfo(!hidden);
            return bad.length ? 'inny układ: ' + bad.join(', ') : null;
            """));

        // reported on 1.6.1-test8: two fingers over the photos beside the map enlarged the whole program
        await Check("dwa palce na gładziku nigdy nie powiększają całej strony, a zdjęcia w siatce tak", async () =>
        {
            async Task<string?> Pinch(string name, string sel)
            {
                var at = await page.Eval($$"""(() => { const e = $('{{sel}}'), r = e.getBoundingClientRect(); return r.width && r.height ? `${r.x + r.width / 2};${r.y + Math.min(r.height / 2, 200)}` : null; })()""");
                if ((string?)at is not { } spot) return name + ": nie widać";
                var xy = spot.Split(';').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                await page.Pinch(xy[0], xy[1], 3);
                await Task.Delay(300);
                return (double?)await page.Eval("visualViewport.scale") is > 0.99 and < 1.01 ? null : name + ": powiększyła się cała strona";
            }
            var bad = new List<string?>();
            var view = (string?)await page.Eval("S.view");
            await page.Eval("setView('photos'); 1");
            await Task.Delay(300);
            var tile = (double?)await page.Eval("S.tile");
            await page.Eval("setTile(160); 1");
            bad.Add(await Pinch("siatka", "#photoScroll"));
            if (!((double?)await page.Eval("S.tile") > 160)) bad.Add("siatka: zdjęcia się nie powiększyły");
            await page.Eval($"setTile({tile?.ToString(System.Globalization.CultureInfo.InvariantCulture)}); setView('map'); 1");
            await Task.Delay(600);
            bad.Add(await Pinch("pasek mapy", "#mapKindSeg"));
            if ((bool?)await page.Eval("$('#mapSide').getClientRects().length > 0") == true) bad.Add(await Pinch("zdjęcia obok mapy", "#mapSide"));
            await page.Eval($"setView('{view}'); 1");
            bad.RemoveAll(b => b == null);
            return bad.Count > 0 ? string.Join(", ", bad) : null;
        });

        await Check("kalendarz i mapa słuchają klawiszy od razu, bez kliknięcia", async () => (string?)await page.Eval("""
            const wait = (ms) => new Promise((r) => setTimeout(r, ms));
            const key = (k, on = document.body) => on.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));
            const bad = [], view = S.view, box = $('#calScroll');
            document.activeElement?.blur();
            setView('cal'); await wait(200);
            const small = document.createElement('style'); small.textContent = '#calScroll { flex: none !important; height: 200px !important; }'; // a short calendar must scroll too
            document.head.append(small);
            box.scrollTop = 0;
            key('ArrowDown'); await wait(50); const one = box.scrollTop;
            if (!(one > 0)) bad.push('kalendarz: strzałka w dół');
            key('End'); await wait(50); if (box.scrollTop + box.clientHeight < box.scrollHeight - 2) bad.push('kalendarz: End');
            key('Home'); await wait(50); if (box.scrollTop !== 0) bad.push('kalendarz: Home');
            key('PageDown'); await wait(50); if (!(box.scrollTop > one)) bad.push('kalendarz: Page Down');
            box.scrollTop = 0;
            openDevices(); await wait(200); key('ArrowDown'); await wait(50); if (box.scrollTop !== 0) bad.push('kalendarz przewija się pod oknem Urządzenia');
            closeDevices();
            small.remove();
            setView('map'); await wait(600);
            if (map) {
              map.setView([52, 19], 6, { animate: false });
              key('ArrowRight'); await wait(500); if (!(map.getCenter().lng > 19.1)) bad.push('mapa: strzałka w prawo');
              key('ArrowUp'); await wait(500); if (!(map.getCenter().lat > 52.1)) bad.push('mapa: strzałka w górę');
              key('+'); await wait(600); const near = map.getZoom(); if (!(near > 6)) bad.push('mapa: +');
              key('-'); await wait(600); if (!(map.getZoom() < near)) bad.push('mapa: -');
              const at = map.getCenter().lng; key('ArrowRight', $('#mapYear')); await wait(400);
              if (Math.abs(map.getCenter().lng - at) > 0.01) bad.push('mapa: strzałka w liście lat rusza mapę');
            }
            setView(view);
            return bad.join(', ') || null;
            """));

        await Check("okno Urządzenia ma wysokość treści, album mówi, czemu jest pusty, podpowiedź w wyszukiwaniu się mieści", async () => (string?)await page.Eval("""
            const wait = (ms) => new Promise((r) => setTimeout(r, ms)), bad = [];
            openDevices(); await wait(400);
            const box = $('.dev-box'), list = $('#devList'), last = list.lastElementChild;
            if (last && box.getBoundingClientRect().bottom - last.getBoundingClientRect().bottom > 40) bad.push('puste miejsce w oknie Urządzenia');
            closeDevices();
            const album = { path: 'X:\\Album', parent: null, name: 'Album', places: [], dirs: [], files: [], fileCount: 3, filesMore: false, album: true };
            fbShow(album);
            if (!$('#fbInfo').textContent.includes(albumNote())) bad.push('wybór folderu nie mówi, że to album');
            fbShow({ ...album, path: 'X:\\Inny', album: false });
            if ($('#fbInfo').textContent.includes(albumNote())) bad.push('zwykły folder opisany jako album');
            const roots = S.roots, albums = S.albumRoots;
            S.roots = ['X:\\Album']; S.albumRoots = ['X:\\Album'];
            if (!noPhotosHtml().includes(esc(albumNote()))) bad.push('pusta siatka nie mówi, że to album');
            S.roots = ['X:\\Album', 'X:\\Inny'];
            if (noPhotosHtml().includes(esc(albumNote()))) bad.push('pusta siatka: album, choć jest też zwykły folder');
            S.roots = roots; S.albumRoots = albums;
            const q = $('#q'), c = document.createElement('canvas').getContext('2d');
            c.font = getComputedStyle(q).font;
            if (c.measureText(q.placeholder).width > 184) bad.push('podpowiedź w wyszukiwaniu ucięta w wąskim oknie');
            return bad.join(', ') || null;
            """));

        await Check("wybór folderu: jeden przycisk mówi, co doda, a otwarty folder nie dodaje się zamiast zaznaczonego", async () => (string?)await page.Eval("""
            const wait = (ms) => new Promise((r) => setTimeout(r, ms)), bad = [], real = api, realRoots = setRoots;
            const desk = 'X:\\Desktop', album = desk + '\\Album';
            const l = (path, o) => ({ path, parent: null, name: path.split('\\').pop(), places: [], dirs: [], files: [], fileCount: 0, filesMore: false, album: false, ...o });
            let sent = null;
            setRoots = async (r) => { sent = r.filter((x) => !S.roots.includes(x)); return true; };
            api = async (u, o) => !u.startsWith('/api/browse') ? real(u, o) : u.startsWith('/api/browse/count') ? { photos: 340, videos: 2, folders: 9, capped: false }
              : l(desk, { dirs: [{ name: 'Album', path: album, media: 2, more: false, sub: false }] });
            try {
              FB.sel.clear(); FB.cache.clear(); FB.counts.clear(); $('#fb').hidden = false;
              await fbGo(desk); await wait(100);
              const b = $('#fbAdd');
              if (!b.textContent.includes('Desktop') || !b.textContent.includes(plikow(342))) bad.push('otwarty folder: ' + b.textContent);
              b.click(); await wait(50);
              if (String(sent) !== desk) bad.push('nie dodał otwartego folderu: ' + sent);
              if ($('#toastAct').hidden || $('#toastAct').textContent !== t('Cofnij')) bad.push('brak „Cofnij” po dodaniu');
              $('#fb').hidden = false; await fbGo(desk);
              $('#fbDirs input[type=checkbox]').click();
              if (b.textContent.includes('Desktop') || !b.textContent.includes('(1)')) bad.push('zaznaczony folder: ' + b.textContent);
              b.click(); await wait(50);
              if (String(sent) !== album) bad.push('zamiast zaznaczonego dodał: ' + sent);
            } finally { api = real; setRoots = realRoots; FB.sel.clear(); FB.cache.clear(); FB.counts.clear(); $('#fb').hidden = true; $('#toast').hidden = true; localStorage.removeItem('fbPath'); }
            return bad.join(', ') || null;
            """));

        await Check("skan bez nowych plików nie rusza siatki, a „Odśwież” rysuje ją od nowa", async () => (string?)await page.Eval("""
            const wait = (ms) => new Promise((r) => setTimeout(r, ms)), bad = [], real = api, view = S.view;
            setView('photos'); await wait(200);
            const tile = () => $('#view-photos .tile img'), one = tile(), src = one?.src, gen = S.loadGen;
            if (!one) return 'brak kafelków';
            let extra = {};
            api = async (u, o) => { const d = await real(u, o); if (u !== '/api/photos') return d; const c = { ...d, gen: d.gen + '1' }; c.photos = c.photos.map((p, i) => (i ? p : { ...p, ...extra })); return c; };
            try {
              await loadPhotos();
              if (S.loadGen !== gen || tile() !== one || one.src !== src) bad.push('siatka narysowana od nowa bez powodu');
              extra = { f: !S.photos[0].f };
              await loadPhotos();
              if (S.loadGen === gen) bad.push('zmiana w bibliotece pominięta');
              const after = S.loadGen; S.loadAll = true;
              api = async (u, o) => { const d = await real(u, o); return u === '/api/photos' ? { ...d, gen: d.gen + '2' } : d; };
              await loadPhotos();
              if (S.loadGen === after) bad.push('„Odśwież” nic nie rysuje');
            } finally { api = real; S.loadAll = true; await loadPhotos(); setView(view); }
            return bad.join(', ') || null;
            """));

        await Check("dodany album: komunikat mówi, czemu nic nie doszło, a lista w Ustawieniach go opisuje", async () => (string?)await page.Eval("""
            const bad = [], real = api, was = S.albumRoots, album = 'X:\\Album';
            const told = () => !$('#toast').hidden && $('#toastText').textContent === albumNote() && !$('#toastAct').hidden;
            const load = async (albums) => {
              api = async (u, o) => { const d = await real(u, o); return u === '/api/photos' ? { ...d, roots: [...d.roots, ...albums], albums } : d; };
              $('#toast').hidden = true;
              try { await loadPhotos(); } finally { api = real; }
            };
            await load([]); if (told()) bad.push('komunikat bez albumu');
            await load([album]); if (!told()) bad.push('brak komunikatu po dodaniu albumu');
            if ($('#rootList small')?.title !== albumNote()) bad.push('lista folderów nie opisuje albumu');
            await load([album]); if (told()) bad.push('komunikat powtarza się przy każdym odświeżeniu');
            $('#toast').hidden = true;
            await loadPhotos(); S.albumRoots = was;
            return bad.join(', ') || null;
            """));

        await Check("duplikaty: w tym samym folderze zostaje najstarszy plik, nie ten z krótszą nazwą", async () => (string?)await page.Eval("""
            const f = (n, ct, d = 'C:\\\\Z\\\\2024-11') => ({ n, d, ct }), bad = [];
            const is = (want, ...g) => { for (const l of [g, g.slice().reverse()]) if (keeperOf(l).n !== want) bad.push(`${keeperOf(l).n} zamiast ${want}`); };
            is('20241117_114212.mp4', f('20241117_114212 — kopia.mp4', 2), f('20241117_114212.mp4', 1), f('fdfgd.mp4', 3));
            is('a.mp4', f('a - Copy.mp4', 1), f('a.mp4', 2)); // a copy by its name, whatever the dates say
            is('b.mp4', f('b.mp4', 2), f('bb.mp4', 1, 'C:\\\\Z\\\\2024-11\\\\kopie')); // the folder goes before the date
            is('a.mp4', f('a.mp4', null), f('abc.mp4', null)); // a disk without that date: the shortest name, as before
            is('abc.mp4', f('a.mp4', null), f('abc.mp4', 5));
            if (!S.photos.every((p) => p.ct > 0)) bad.push('brak daty utworzenia w /api/photos');
            return bad.join(', ') || null;
            """));

        await Check("strzałki mówią, czy prowadzą do nowszych, czy do starszych", async () => (string?)await page.Eval("""
            const l = S.photos.slice().sort((a, b) => (a.t < b.t ? 1 : -1)), tips = () => $('#lbPrev').title + ' ' + $('#lbNext').title;
            openLightbox(l, 1); const desc = tips();
            openLightbox(l.slice().reverse(), 1); const asc = tips();
            openLightbox([l[3], l[1], l[5]], 1); const none = tips();
            closeLightbox();
            const want = [t('Nowsze (←)') + ' ' + t('Starsze (→)'), t('Starsze (←)') + ' ' + t('Nowsze (→)'), t('Poprzednie (←)') + ' ' + t('Następne (→)')];
            return desc === want[0] && asc === want[1] && none === want[2] ? null : [desc, asc, none].join(' | ');
            """));
    }

    public async Task WindowChecks()
    {
        await page.Eval("setPref('player', 'app'); S.player = 'app'; 1");

        await CheckScreen("powiększenie kafelków do końca nie miga", Zoom);

        foreach (var (i, what) in new[] { (0, "białym"), (2, "czarnym") })
            await CheckScreen($"przyciski i licznik podglądu widać na {what} zdjęciu", async () =>
            {
                await Open(i); await page.Eval("LB.i = " + i + "; 1");
                await page.Until("lbImg.naturalWidth > 0 && lbImg.src.includes('/view/')", 5000);
                await Task.Delay(400);
                var bad = new List<string>();
                foreach (var (id, name) in new[] { ("#lbPrev", "lewa strzałka"), ("#lbNext", "prawa strzałka"), ("#lbClose", "✕"), ("#lbInfoBtn", "ⓘ"), ("#lbPos", "licznik") })
                {
                    if (id == "#lbPrev" && i == 0) continue; // no earlier photo: the arrow is hidden
                    if ((bool)(await page.Eval($"!$('{id}')"))!) { bad.Add(name + " (nie ma)"); continue; }
                    var shot = Of(await Rect(id, 0.12));
                    // the sign against its own background: the most common shade in the button and the one furthest from it
                    var lum = shot.Pixels().Select(p => p.Luminance).ToList();
                    var bg = lum.GroupBy(l => Math.Round(l, 2)).MaxBy(g => g.Count())!.Key;
                    var sign = lum.MaxBy(l => Contrast(l, bg));
                    if (Contrast(sign, bg) < 3) { bad.Add($"{name} (kontrast {Contrast(sign, bg):0.0})"); shot.Save(Path.Combine(dir, $"przycisk-{id[1..]}-{i}.bmp")); }
                }
                await Close();
                return bad.Count == 0 ? null : string.Join(", ", bad);
            });

        await Check("kółko przechodzi po jednym przez zdjęcia i filmy, w dół i w górę", async () =>
        {
            await Open(0); await Task.Delay(500);
            int n = (int)(await page.Eval("LB.list.length"))!;
            foreach (var down in new[] { true, false })
                for (int k = 1; k < n; k++)
                {
                    int from = await Index();
                    var name = (string?)await page.Eval("LB.list[LB.i].n");
                    var video = (bool)(await page.Eval("!!LB.list[LB.i].v"))!;
                    if (video)
                    {
                        await Task.Delay(700); // the video's picture is there
                        var h = VideoWindow(main);
                        if (h == 0) { await Close(); return $"brak okna filmu ({name})"; }
                        Wheel(h, down);
                    }
                    else { var r = await Rect(".lb-stage", 0, css: true); await page.Wheel(r.X + r.W / 2, r.Y + r.H / 2, down ? 120 : -120); }
                    await Task.Delay(350);
                    int to = await Index();
                    if (to != from + (down ? 1 : -1)) { await Close(); return $"na {name} w {(down ? "dół" : "górę")}: z {from + 1} na {to + 1}"; }
                }
            await Close();
            return null;
        });

        foreach (var i in new[] { 1, 3, 5, 7 })
            foreach (var forward in new[] { true, false })
                await CheckScreen($"wejście na film {i / 2 + 1} {(forward ? "z lewej" : "z prawej")}: bez błysku, film gra w podglądzie", () => Enter(i, forward));

        await Check("klik i spacja pauzują film i wznawiają", async () =>
        {
            await Open(1);
            const string playing = "$('#vcPlay').textContent === '⏸' && VLC.on";
            if (!await page.Until("VLC.on && +$('#vcSeek').value > 0", 5000)) { await Close(); return "film nie ruszył"; }
            string? bad = null;
            foreach (var how in new[] { "klik", "spacja" })
                foreach (var want in new[] { false, true })
                {
                    if (how == "klik") Click(VideoWindow(main)); else await page.Space();
                    if (bad == null && !await page.Until(want ? playing : "$('#vcPlay').textContent === '▶'", 2000)) bad = $"{how} nie {(want ? "wznawia" : "pauzuje")}";
                }
            await Close();
            return bad;
        });

        await Check("↑ ↓ zmieniają głośność filmu co 5%, także z fokusem na suwaku, a ↑ włącza wyciszony dźwięk", async () =>
        {
            await Open(1);
            if (!await page.Until("VLC.on && +$('#vcSeek').value > 0", 5000)) { await Close(); return "film nie ruszył"; }
            var bad = (string?)await page.Eval("""
                const wait = (ms) => new Promise((r) => setTimeout(r, ms)), bad = [], i = LB.i;
                const key = (k, on = document) => on.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));
                const is = async (v, mute, what) => {
                  if ($('#lbVol').hidden) bad.push(what + ': nie ma wskaźnika');
                  await wait(2000); // the player's own report by now
                  if (Math.round(VLC.vol) !== v || !!VLC.mute !== mute) bad.push(`${what}: ${VLC.vol}${VLC.mute ? ' wyciszony' : ''} zamiast ${v}${mute ? ' wyciszony' : ''}`);
                };
                vlcSetVol(62); await wait(300);
                key('ArrowUp'); await is(65, false, '↑ z 62');
                const seek = $('#vcSeek'); seek.focus();
                key('ArrowDown', seek); key('ArrowDown', seek); await is(55, false, '↓ ↓ na suwaku'); seek.blur();
                $('#vcMute').click(); await wait(300);
                key('ArrowDown'); await is(55, true, '↓ przy wyciszonym');
                key('ArrowUp'); await is(55, false, '↑ przy wyciszonym');
                vlcSetVol(100);
                if (LB.i !== i) bad.push('strzałka zmieniła film');
                return bad.join(', ') || null;
                """);
            await Close();
            return bad;
        });

        await Check("film w zwolnionym tempie startuje bez dźwięku, inne grają normalnie", async () =>
        {
            const string slow = "S.photos.filter((p) => p.n === 's01-slow.mp4')";
            // the button in the page and what Windows really does with the program's sound
            async Task<string?> Is(bool muted, string when)
            {
                var icon = await page.Until($"VLC.on && +$('#vcSeek').value > 0 && $('#vcMute').textContent === '{(muted ? "🔇" : "🔊")}'", 4000);
                await Task.Delay(300);
                var real = Sound.Muted(pid);
                return icon && real == muted ? null : $"{when}: przycisk {await page.Eval("$('#vcMute').textContent")}, dźwięk w Windows {(real is { } m ? m ? "wyciszony" : "włączony" : "nieznany")}";
            }
            try
            {
                await Open(1);
                if (await Is(false, "zwykły film") is { } a) return a;
                await Close(); await page.Eval($"openLightbox({slow}, 0); 1");
                if (await Is(true, "zwolniony film") is { } b) return b;
                await page.Eval("$('#vcMute').click(); 1");
                if (await Is(false, "zwolniony po kliknięciu 🔇") is { } c) return c;
                await Close(); await page.Eval($"openLightbox({slow}, 0); 1");
                if (await Is(true, "zwolniony otwarty ponownie") is { } d) return d;
                // straight to another video, without closing the preview
                await page.Eval($"openLightbox([...{slow}, ...{Album}.filter((p) => p.v)], 0); 1");
                if (await Is(true, "zwolniony w albumie") is { } e) return e;
                await page.Right();
                if (await Is(false, "zwykły zaraz po zwolnionym") is { } f) return f;
                await page.Left();
                if (await Is(true, "powrót do zwolnionego") is { } g) return g;
                await Close(); await Task.Delay(700);
                return Sound.Muted(pid) == true ? "po zamknięciu podglądu program zostaje wyciszony w Windows" : null;
            }
            finally { await Close(); }
        });

        await Check("film otwarty po przerwanym pokazie slajdów gra dalej", async () =>
        {
            await page.Eval($"SS.vid = 'play'; SS.ord = 'seq'; {Album}.slice(1, 3).forEach((p) => S.sel.add(p.id)); updateSelBar(); ssStart(); 1");
            try
            {
                if (!await page.Until("SS.video && VLC.on && !VLC.hold", 8000)) return "pokaz nie doszedł do filmu";
                await Task.Delay(1200);
                await page.Right(); await Task.Delay(300); // the video starts to fade out
                await page.Esc(); await Open(1); await Task.Delay(1800);
                return (bool)(await page.Eval("!SS.on && VLC.on && !lb.hidden"))! ? null : "film w podglądzie się zatrzymał";
            }
            finally { await page.Eval("if (SS.on) ssStop(); 1"); await Close(); await Task.Delay(300); }
        });

        await Check("wybór schowanego panelu zostaje po ponownym wczytaniu", async () =>
        {
            await page.Eval("setPref('lbInfoHidden', true); 1");
            await page.Reload(); await Task.Delay(800);
            await page.Until("typeof S !== 'undefined' && S.photos && S.photos.length >= 23", 15000);
            var ok = (bool)(await page.Eval("lb.classList.contains('noinfo')"))!;
            await page.Eval("setPref('lbInfoHidden', false); 1");
            return ok ? null : "panel wrócił";
        });
    }

    /// <summary>Films the screen while the preview goes from a photo to a video.</summary>
    async Task<string?> Enter(int i, bool forward)
    {
        await Open(forward ? i - 1 : i + 1);
        await page.Until("lbImg.naturalWidth > 0 && lbImg.src.includes('/view/')", 5000);
        await Task.Delay(600);
        // a point inside every shape of photo and video: the screen shows the photo there, then the video
        var stage = await Rect(".lb-stage", 0);
        int w = Math.Max(20, stage.W / 12), h = Math.Max(20, stage.H / 24);
        int x = stage.X + stage.W / 2 - w / 2, y = stage.Y + stage.H * 74 / 100;
        var photo = Grab(x, y, w, h)[w / 2, h / 2];
        var frames = new List<(double Ms, Rgb C)>();
        using var stop = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var film = Task.Factory.StartNew(() =>
        {
            while (!stop.IsCancellationRequested) { var s = Grab(x, y, w, h); frames.Add((clock.Elapsed.TotalMilliseconds, s[w / 2, h / 2])); Thread.Sleep(2); }
        }, TaskCreationOptions.LongRunning);
        await Task.Delay(60);
        if (forward) await page.Right(); else await page.Left();
        await Task.Delay(1600);
        stop.Cancel(); await film;

        // is the video itself there and moving (its thumbnail is not), in the preview and not in a window of its own?
        var pic = await Rect("#lbVlcPic", 0);
        var a = Of(pic); await Task.Delay(120);
        var b = Of(pic);
        int changed = 0; // places where the green bar came or went
        for (int gy = 0; gy < 60; gy++)
            for (int gx = 0; gx < 60; gx++)
                if (Bar(a[a.W * gx / 60, a.H * gy / 60]) != Bar(b[b.W * gx / 60, b.H * gy / 60])) changed++;
        var moving = changed > 5;
        var whole = Grab(stage.X, stage.Y, stage.W, stage.H); // for the trace: the preview as it was, still open
        var extra = Windows(pid).Where(v => v.Hwnd != main).Select(v => $"„{v.Title}”").ToList();
        await Close();

        var bad = new List<string>();
        if (extra.Count > 0) bad.Add("osobne okno " + string.Join(", ", extra));
        if (!moving) bad.Add("obraz filmu nie porusza się w podglądzie");
        bool Video(Rgb c) => c.R > 150 && c.B > 150 && c.G < 110 || Bar(c);
        // how long the screen showed something that is neither the photo nor the video
        double grey = 0, other = 0; Rgb? seen = null;
        for (int k = 0; k + 1 < frames.Count; k++)
        {
            var (ms, c) = frames[k]; var len = frames[k + 1].Ms - ms;
            if (c.Near(photo.R, photo.G, photo.B, 25) && !frames.Take(k).Any(f => Video(f.C)) || Video(c)) continue;
            if (c.Near(105, 105, 105, 12)) grey += len; else { other += len; seen ??= c; }
        }
        if (grey > 0) bad.Add($"szara plansza {grey:0} ms");
        if (other > 35) bad.Add($"obce klatki {other:0} ms (np. {seen})"); // up to two frames of the page itself are not seen as a flash
        if (!frames.Any(f => Video(f.C))) bad.Add("ani jednej klatki filmu");
        if (bad.Count > 0) whole.Save(Path.Combine(dir, $"film-{i}-{(forward ? "l" : "p")}.bmp"));
        return bad.Count == 0 ? null : string.Join(", ", bad) + $" [{frames.Count} klatek]";
    }

    /// <summary>A white photo enlarged by one more step stays white. Every step builds the tiles again; when the browser
    /// had already dropped the thumbnail from memory, the new tile was empty and then faded in (22.12.2026: the whole grid
    /// went dark for about 0.2 s). When it drops one is up to the browser, so the check asks it to right before the step.</summary>
    async Task<string?> Zoom()
    {
        await page.Eval("window.zoomWas = [S.tile, S.shape]; S.shape = 'square'; 1");
        var bad = new List<string>();
        foreach (var name in new[] { "p01", "p05", "p09" })
        {
            string Show(double size) => $$"""
                setTile(tileMax() * {{size.ToString(System.Globalization.CultureInfo.InvariantCulture)}});
                const i = VG.list.findIndex((p) => p.n.startsWith('{{name}}'));
                $('#photoScroll').scrollTop = VG.rows.find((r) => !r.h && i >= r.start && i < r.end).top;
                vgridDraw();
                window.zoomTile = '.tile[data-id="' + VG.list[i].id + '"]';
                return 1;
                """;
            const string sharp = "$(zoomTile + ' img.ok[src*=\"/bigthumb/\"]')";
            await page.Eval(Show(0.75));
            if (!await page.Until(sharp, 5000)) { bad.Add($"{name}: brak ostrej wersji"); continue; }
            await Task.Delay(300);
            await page.FreeMemory();
            await Task.Delay(100);
            await page.Eval(Show(1));
            var clock = Stopwatch.StartNew();
            var at = await Rect((string)(await page.Eval("zoomTile"))!, 0);
            int x = at.X + at.W / 2 - 10, y = at.Y + Math.Min(at.H, 600) / 2;
            double white = -1; int n = 0;
            while (clock.ElapsedMilliseconds < 700)
            {
                var ok = Grab(x, y, 20, 4)[10, 2].Near(255, 255, 255, 12); n++;
                if (!ok) white = -1; else if (white < 0) white = clock.Elapsed.TotalMilliseconds;
                await Task.Delay(2);
            }
            // drawn at once: one or two frames; empty and faded in: 135 ms and more
            if (white < 0) bad.Add($"{name}: kafelek nie jest biały");
            else if (white > 100) bad.Add($"{name}: kafelek pusty lub ciemny przez {white:0} ms [{n} klatek]");
            if (!await page.Until(sharp, 5000)) bad.Add($"{name}: brak ostrej wersji po powiększeniu");
        }
        await page.Eval("S.shape = zoomWas[1]; setTile(zoomWas[0]); 1");
        return bad.Count == 0 ? null : string.Join(", ", bad);
    }

    public void Log(string file)
    {
        var errors = File.Exists(file) ? File.ReadLines(file).Where(l => l.Contains("strona: ")).ToList() : [];
        if (errors.Count > 0) Failed++;
        Console.WriteLine(errors.Count == 0 ? "  ✓ bez błędów strony w dzienniku" : $"  ✗ błędy strony w dzienniku: {errors[0]}");
    }

    static bool Bar(Rgb c) => c.G > 150 && c.R < 110 && c.B < 110;
    static double Contrast(double a, double b) => (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    static Shot Of((int X, int Y, int W, int H) r) => Grab(r.X, r.Y, Math.Max(1, r.W), Math.Max(1, r.H));

    /// <summary>An element's place on the screen in real pixels (or in the page's own: css), without a margin on each side.</summary>
    async Task<(int X, int Y, int W, int H)> Rect(string selector, double margin, bool css = false)
    {
        var r = (JsonArray)(await page.Eval($"(() => {{ const r = $('{selector}').getBoundingClientRect(); return [r.left, r.top, r.width, r.height, devicePixelRatio]; }})()"))!;
        var v = r.Select(n => (double)n!).ToArray();
        double k = css ? 1 : v[4];
        var (ox, oy) = css ? (0, 0) : Origin(main);
        return ((int)(ox + (v[0] + v[2] * margin) * k), (int)(oy + (v[1] + v[3] * margin) * k), (int)(v[2] * (1 - 2 * margin) * k), (int)(v[3] * (1 - 2 * margin) * k));
    }
}
