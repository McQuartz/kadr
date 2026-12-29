# <img src="docs/kadr.svg" width="36" alt=""> Kadr

Windows-Programm, das jedes einzelne Frame eines Videos zeigt und ausgewählte Frames exportiert. Auch lange Videos bleiben flüssig, weil nie das ganze Video im Speicher liegt.

![Hauptfenster](docs/kadr.png)

## Installieren

Unter [Releases](https://github.com/McQuartz/kadr/releases/latest) liegen ein Setup und ein Zip ohne Installation, beide für Windows 10 und 11 (64 Bit). Das Programm ist nicht signiert. Meldet sich SmartScreen, auf „Weitere Informationen“ und „Trotzdem ausführen“ klicken.

## Funktionen

- Videos reinziehen, über den Dialog oder mit „Öffnen mit“ öffnen, auch mehrere
- Frame für Frame blättern, zu Zeit oder Frame springen, Timeline bis auf einzelne Frames zoomen
- Frames markieren, Bereiche setzen, Rasteransicht, zwei Frames vergleichen, bis auf Pixel zoomen
- Schnitte, doppelte Frames und das schärfste Frame finden
- Export als PNG, JPG, GIF oder MP4, mit Zuschnitt, Zielbreite, jedem n-ten Frame und Dateinamen nach Muster

| Taste | Wirkung |
| --- | --- |
| ← → | ein Frame, mit Umschalt zehn, mit Strg zum nächsten Keyframe |
| Bild auf / Bild ab | voriger / nächster Schnitt |
| J K L, Leertaste | rückwärts, stopp, vorwärts; abspielen |
| M | Frame markieren |
| I O X | Bereich beginnen, beenden, aufheben |
| V | Frame für den Vergleich festhalten |
| + − | Timeline zoomen |
| Strg+G | zu Zeit oder Frame springen |
| Strg+E | exportieren |

F1 zeigt alle Tasten im Programm.

Dunkel ist Standard, unter Ansicht gibt es auch ein helles Design.

## Entwickeln

Gebraucht werden das .NET-10-SDK und ein FFmpeg-8.1-Build mit DLLs. `VIDF_FFMPEG` zeigt auf dessen `bin`-Ordner, unter Linux auf `lib`. Die Tests brauchen zusätzlich ein `ffmpeg` mit x264 und x265 im Pfad oder in `VIDF_TEST_FFMPEG`.

```
dotnet run --project src/VidF.App
dotnet test tests/VidF.Tests
Kadr --selftest video.mp4 ausgabeordner
```

`src/VidF.Core` enthält Verzeichnis, Decoder, Speicher, Analyse und Export, `src/VidF.App` die Oberfläche. GitHub Actions baut Setup und Zip, installiert das Setup auf einem Windows-Rechner und fährt dort den Selbsttest. Ein Release entsteht, sobald `<Version>` in `Directory.Build.props` erhöht wird.

Bild im Screenshot: Big Buck Bunny, © Blender Foundation, CC BY 3.0. Lizenzen der Bibliotheken liegen in `licenses`.
