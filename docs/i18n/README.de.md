<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Schalte die wiederkehrenden Aufgaben deines PCs auf Autopilot**

Apps beim Anmelden automatisch starten · zeitgesteuerte Erinnerungen · eine ganze Routine per Fingertipp ausführen

**[⬇ Für Windows herunterladen](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · **Deutsch** · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Nederlands](README.nl.md) · [Português](README.pt.md) · [Русский](README.ru.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Clockwork-Startliste mit Verweisen auf gemeinsame Aktionen](../../assets/screenshot.png)

## Was es kann

- 🚀 **Startliste** — öffnet beim Anmelden deine alltäglichen Apps der Reihe nach, mit Verzögerung, Wochentagsbedingung und Fensterstil pro Schritt; schließt, fokussiert oder schaltet unterwegs etwas stumm. Schritte lassen sich auch daran knüpfen, was der Rechner gerade tut: nur wenn ein Programm läuft (oder nicht), nur am Netzteil oder nur im Akkubetrieb, nur wenn eine Datei oder ein Ordner existiert.
- ⏰ **Geplante Aufgaben** — Erinnerungen planen oder eine gemeinsame Aktion beziehungsweise eine mit der Aufgabe gespeicherte, bearbeitbare Aktion ausführen. Dieselben Aktionen stehen nach **Ja** zur Verfügung. Zeit- oder Ereignisauslösung, etwa beim Entsperren, Aufwachen oder bei Inaktivität; neue Aufgaben laufen standardmäßig einmal. Schnellerinnerungen im Infobereich bieten 5–60 Minuten.
- 🎛️ **Aktionen** — die Hauptliste zeigt gemeinsame Definitionen aus der Aktionsbibliothek. Zusammengesetzte Aktionen erstellen, bearbeiten, kopieren oder als Verweise kombinieren. Panel, Hotkeys, Startliste und geplante Aufgaben nutzen dieselbe Laufzeit; die Anzeige im Taskleistenmenü fügt einen eigenen Eintrag hinzu. Variablen, Parameterbindungen, If/Else und Schleifen bilden den Datenfluss. Vorlagen sind enthalten.
- 🧹 **System-Autostart-Einträge** — alles, was auf deinem PC automatisch startet, in einer Liste: abschalten, was du nicht brauchst (deaktiviert, nicht gelöscht), oder in die eigene Startliste übernehmen.
- 🔌 **Ports** — jeder TCP-Port, auf dem gerade gelauscht wird, samt dem Prozess, der ihn hält, und dem Projekt, aus dem er stammt: Doppelklick auf eine Zeile öffnet `localhost:3000` im Browser, Rechtsklick gibt den Port frei und beendet dabei jeden belegenden Prozess samt Unterprozessen. Standardmäßig erscheinen nur Dienste, die aus deinen eigenen Projektverzeichnissen gestartet wurden — der vergessene Dev-Server liegt damit nicht unter Chat-Apps und Systemdiensten begraben.
- ⚡ **Schnellpanel** — eine Taste (Standard `Ctrl+Alt+Space`) öffnet ein Kachelraster genau dort, wo die Maus ohnehin steht: Ihre eigenen Aktionen, dazu Startliste erneut ausführen, Stoppen, Nicht stören und Fenster öffnen. Kachel anklicken oder mit den Pfeiltasten ansteuern und Enter drücken; **Esc** oder ein Klick daneben schließt es. Es steht auch im Infobereichsmenü – die Taste zu löschen schaltet also die Tastenkombination ab, nicht die Funktion. Lieber mit der Maus? Schalten Sie **mittlere Taste halten** ein und es geht ganz ohne Tastatur – ein normaler Mittelklick funktioniert weiterhin. Panel-Seiten legen Sie im Panel-Manager selbst an und ordnen sie dort auch; jede Kachel darauf ist ein einzelner Vorgang – Bildschirm sperren, stummschalten, App starten, URL öffnen und eine ganze Aktionsgruppe ausführen stehen damit nebeneinander. Sind es viele Seiten geworden, gruppieren Sie sie: **die obere Reihe wählt eine Kategorie, die linke Reihe listet deren Seiten**, beide Reihen sortieren Sie per Ziehen; ohne Kategorien liegt alles unter *Ohne Kategorie* und die Kategoriereihe erscheint gar nicht erst. Gar nicht in Gebrauch? **Einstellungen → Schnellpanel verwenden** schaltet die Funktion selbst ab – Tastenkürzel und mittlere Maustaste zusammen.
- 🖱️ **Mausgesten** — gemeinsame Formen mit acht Richtungen verweisen auf Bibliotheksaktionen in globalen oder Programmszenen. Formen zeichnen, Aktionen zuweisen und speichern. Programmregeln können die Vererbung überschreiben oder sperren; Löschen stellt sie wieder her. Hauptschalter anfangs aus; Darstellung, Programmausschlüsse und Listenerstatus bleiben verfügbar. Vor dem Ziehen mit rechts etwa 0,2 s warten.

> **Jederzeit stoppen** — die Stopp-Schaltfläche rechts in der Registerleiste (erscheint nur, während etwas läuft), Tray → **Laufende Aktionen stoppen** oder der globale Notfall-Hotkey (Standard `Ctrl+Alt+Q`). Lange Wartezeiten werden abgekürzt, nicht abgewartet.

## Voraussetzungen

| Aspekt | Detail |
| --- | --- |
| **System** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Installation** | x64-Installer oder portables ZIP für x64 und ARM64 |
| **Adminrechte** | Nur für „Beim Anmelden starten“ und für Schritte, die du als **als Administrator ausführen** markierst |
| **Deine Einstellungen** | `clockwork.settings.json` + `clockwork.actions.json` neben der exe (oder `%APPDATA%\Clockwork\`, falls dieser Ordner beim ersten Start schreibgeschützt war; danach bleibt sie, wo sie gelandet ist) — nichts verlässt den Rechner |
| **Oberfläche** | 18 Sprachen sowie helles / dunkles Design. Die Sprache folgt beim ersten Start Windows; das Design startet dunkel und kann Windows folgen |

**Grenzen.** Ein installiertes Clockwork aktualisierst du mit dem neueren Installer. Bei der portablen Ausgabe beendest du Clockwork und ersetzt die Programmdatei. Clockwork kann das portable Update für dich herunterladen (standardmäßig aus; unter **Einstellungen** **Beim Start nach Updates suchen** anhaken). Launcher mit Sandbox blockieren Tasteneingaben, Mausaktionen, Fensteraktionen, Aktivieren-falls-läuft und Lautstärke (du bekommst einen klaren Hinweis; das schlichte „Programm starten“ funktioniert weiterhin). Tastenbelegung ändern und Textbausteine bleiben außerhalb des Umfangs — das ist AutoHotkeys Aufgabe.

## Erste Schritte

1. Wähle auf [Releases](https://github.com/rockbenben/Clockwork/releases) das passende Paket aus den Dateien der jeweiligen Version.
   - **`Clockwork-<Version>-setup.exe`** — Installiert Clockwork für den aktuellen Benutzer auf x64, einschließlich .NET-Laufzeit.
   - **`Clockwork-<Version>-win-{x64,arm64}.zip`** — Enthält die Laufzeit. Lade das ZIP für deine Architektur herunter und entpacke es.
   - **`Clockwork-<Version>-win-{x64,arm64}-needs-dotnet10.zip`** — Kleineres ZIP. Installiere zuerst die passende [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) für x64 oder ARM64.
2. Doppelklicke, um die Einstellungen zu öffnen. Erinnerungsbeispiele und der Hauptschalter für Mausgesten sind zunächst deaktiviert. Erstelle Aktionen in der Bibliothek oder aus Vorlagen und richte dann ihre Einträge ein.
3. Für jeden Start: hake auf dem Tab **Einstellungen** **Beim Anmelden starten** an (registriert eine geplante Aufgabe mit Administratorrechten, sodass beim Start keine Flut von UAC-Abfragen erscheint).

Danach sitzt es im Tray: Doppelklick auf das Symbol öffnet das Fenster, und die Schließen-Schaltfläche des Fensters blendet es nur wieder aus. Wirklich beenden über den Rechtsklick im Tray → **Beenden**.

> [!IMPORTANT]
> **Die exe ist nicht signiert**, daher zeigt SmartScreen beim ersten Start „Der Computer wurde durch Windows geschützt“ — klicke auf **Weitere Informationen → Trotzdem ausführen**. Auch Virenscanner können anschlagen: Registry-Run-Schlüssel und geplante Aufgaben zu schreiben ist genau das, was ein Autostart-Manager tut und zugleich das, was Schadsoftware tut; von außen ist das nicht zu unterscheiden. Wer das nicht auf Vertrauen hin hinnehmen will, [baut es selbst](../../CONTRIBUTING.md) — gleiches Ergebnis, eigene Binärdatei. Jedes Release enthält außerdem eine `SHA256SUMS.txt` und eine GitHub-Build-Attestierung: `gh attestation verify <Datei> -R rockbenben/Clockwork` belegt, dass ein Download von der CI dieses Repositories gebaut wurde — nicht auf irgendeinem Laptop.

**Vollständige Anleitung** — jedes Feld, jeder Sonderfall: [English](../USAGE.md) · [中文](../USAGE.zh.md)

## Tipps

- **Gespeicherte Aktionen bearbeiten:** auf der Aktionsseite öffnen. Erinnerungen verwenden eine gemeinsame Definition oder einen eigenen Inhalt.
- **Listen per Ziehen umordnen.** Schritte und Blöcke mit den Verschiebefunktionen des Kombinationseditors anordnen.
- **Den Entwurf vor dem Speichern testen.** Erst das Speichern der Bibliothek veröffentlicht die Definition für ihre Einträge.
- **Duplizieren erstellt einen unabhängigen Inhalt.** Panel-, Tastenkürzel-, Start- und Gestenverweise lassen sich einzeln entfernen; vor dem Löschen werden Abhängigkeiten angezeigt.
- Ein Doppelklick auf `Clockwork.exe` öffnet nur das Fenster; er führt die Startliste **nicht** erneut aus. Nutze dafür **Startliste erneut ausführen** im Tray. — Er fragt erst und legt dar, was dieser Durchlauf erneut tun würde.

## Über den 365 Open Source Plan

Projekt **#020** des [365 Open Source Plan](https://github.com/rockbenben/365opensource) — eine Person + KI, über 300 Open-Source-Projekte in einem Jahr.

[Reiche deine Idee ein →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
