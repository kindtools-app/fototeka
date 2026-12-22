# Test okna Fototeki

Testy z `tests\Fototeka.Tests` pilnują silnika (kopiowanie, duplikaty, daty, tłumaczenia), ale nie widzą ekranu.
Ten test uruchamia gotowy `Fototeka.exe` na jednorazowym profilu, ze zdjęciami i filmami demo z `media\`, klika jak
człowiek i patrzy na piksele ekranu. Twoich zdjęć, ustawień i zadań nie dotyka.

```
dotnet run --project tests\Fototeka.WindowTest -- <ścieżka do Fototeka.exe> [--vlc both|installed|bundled] [--start]
```

Domyślnie wszystko idzie dwa razy: z zainstalowanym VLC i z wbudowanym (jak na komputerze bez VLC), razem ok. 2 min.
W trakcie okno testu jest na wierzchu: nie zasłaniaj go i nie zmieniaj jego rozmiaru. Myszy test nie przejmuje, ale okno
przy starcie dostaje klawiaturę, jak każdy uruchomiony program: nie pisz wtedy w innym oknie. Po błędzie zostaje folder
ze śladami (klatki, dziennik) w `.test-tmp\window`, jego ścieżkę test wypisuje na końcu.

„TEST NIEWAŻNY, okno zasłania …” to nie błąd Fototeki: inny program leżał na oknie testu. Odsłoń je i puść test od nowa.

## Procedura przed każdym wydaniem

1. `dotnet test tests\Fototeka.Tests` – wszystkie testy.
2. `tools\smoke.ps1 -Exe <exe>` – składnia skryptów i zakładki.
3. Test okna na **tym samym exe, który ma być wydany**, oba przebiegi (`--vlc both`). Samo otwieranie okna po ponownym uruchomieniu: `--start` (ok. 20 s).
4. Ręcznie to, czego żaden test nie widzi: nowości z tego wydania, dźwięk filmu, kopia z telefonu, jeśli coś się w niej zmieniło.
5. Test użytkownika i jego „wydajemy”.

**Każdy zgłoszony błąd dostaje najpierw test, który na starej wersji nie przechodzi, a potem poprawkę.**

`make_media.sh` tworzy pliki demo od nowa (ffmpeg z libx264 i libx265, Python z Pillow).
