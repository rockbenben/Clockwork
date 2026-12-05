<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Metti in pilota automatico le parti ripetitive del tuo PC**

Avvia le tue app automaticamente all'accesso · promemoria a tempo · un tocco per eseguire un'intera routine

**[⬇ Scarica per Windows](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · **Italiano** · [Nederlands](README.nl.md) · [Português](README.pt.md) · [Русский](README.ru.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Elenco di avvio di Clockwork con riferimenti alle azioni condivise](../../assets/screenshot.png)

## Cosa fa

- 🚀 **Elenco di avvio** — apre in ordine le tue app di tutti i giorni all'accesso, con ritardo, condizione sui giorni e stile della finestra per ogni passo; chiude, mette in primo piano o silenzia lungo il percorso. I passi possono anche dipendere da cosa sta facendo il computer: solo se un'app è in esecuzione (o non lo è), solo con l'alimentatore o solo a batteria, solo se un file o una cartella esiste.
- ⏰ **Attività pianificate** — Pianifica promemoria o esegui un’azione condivisa oppure un’azione modificabile salvata con l’attività. Le stesse opzioni sono disponibili dopo **Sì**. Usa un orario o eventi come sblocco, riattivazione o inattività; le nuove attività vengono eseguite una sola volta per impostazione predefinita. I promemoria rapidi nell’area di notifica offrono 5–60 minuti.
- 🎛️ **Azioni** — l’elenco principale mostra le definizioni condivise della libreria. Crea, modifica o copia azioni composte, oppure combinale tramite riferimenti. Pannelli, scorciatoie, avvio e attività pianificate usano lo stesso motore; la visualizzazione nel menu dell’area di notifica aggiunge una voce indipendente. Variabili, associazioni di parametri, If/Else e cicli gestiscono il flusso di dati. Modelli inclusi.
- 🧹 **Elementi di avvio del sistema** — tutto ciò che si avvia da solo sul tuo PC, in un unico elenco: disattiva ciò che non ti serve (disattivato, non eliminato) oppure prendilo in carico nel tuo elenco di avvio.
- 🔌 **Porte** — ogni porta TCP in ascolto, accanto al processo che la occupa e al progetto da cui proviene: fai doppio clic su una riga per aprire `localhost:3000` nel browser, tasto destro per liberare la porta, terminando tutti i processi che la occupano insieme ai loro processi figli. Per impostazione predefinita compaiono solo i servizi avviati dalle tue cartelle di progetto, così il dev server che hai dimenticato di chiudere non resta sepolto sotto app di chat e servizi di sistema.
- ⚡ **Pannello rapido** — un tasto (predefinito `Ctrl+Alt+Space`) apre una griglia di riquadri proprio dove si trova già il mouse: le tue azioni, più riesegui l'elenco, ferma, non disturbare e apri la finestra. Clicca un riquadro, oppure raggiungilo con le frecce e premi Invio; **Esc** o un clic altrove lo chiude. C'è anche nel menu dell'area di notifica, quindi cancellare il tasto spegne la scorciatoia, non la funzione. Preferisci il mouse? Attiva **tieni premuto il tasto centrale** e si apre senza toccare la tastiera; il clic centrale normale continua a funzionare. Le pagine del pannello le crei e le disponi tu nel gestore dei pannelli, e ogni casella di una pagina è una singola operazione: blocca schermo, muto, avvia un’app, apri un URL e «esegui un intero gruppo» stanno così fianco a fianco. Quando le pagine diventano tante, raggruppale: **la riga in alto sceglie una categoria, la colonna a sinistra elenca le pagine di quella categoria**, e le riordini entrambe trascinando; senza categorie finisce tutto in *Senza categoria* e la riga delle categorie non compare nemmeno. Non lo usi affatto? **Impostazioni → Usa il pannello rapido** disattiva la funzione stessa, scorciatoia e tasto centrale insieme.
- 🖱️ **Gesti del mouse** — forme condivise a otto direzioni collegate alle azioni della libreria in scene globali o di programma. Disegna, associa e salva. Le regole possono sostituire o bloccare l’ereditarietà; eliminarle la ripristina. Interruttore inizialmente disattivato; stili, esclusioni e stato di ascolto disponibili. Attendi circa 0,2 s prima di trascinare con il tasto destro.

> **Ferma quando vuoi** — il pulsante di stop all'estremità destra della barra delle schede (compare solo mentre qualcosa è in esecuzione), area di notifica → **Arresta azioni in corso**, oppure la scorciatoia di emergenza globale (predefinita `Ctrl+Alt+Q`). Le attese lunghe vengono troncate, non subite.

## Requisiti

| Aspetto | Dettaglio |
| --- | --- |
| **Sistema** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Installazione** | Installer x64 o ZIP portatile per x64 e ARM64 |
| **Amministratore** | Solo per «Avvia all'accesso» e per i passi che marchi **esegui come amministratore** |
| **Le tue impostazioni** | `clockwork.settings.json` + `clockwork.actions.json` accanto all'exe (o `%APPDATA%\Clockwork\` se quella cartella era di sola lettura al primo avvio; poi resta dov'è finita) — nulla lascia la macchina |
| **Interfaccia** | 18 lingue e tema chiaro / scuro. La lingua segue Windows al primo avvio; il tema parte scuro e può seguire Windows |

**Limiti.** Per aggiornare la copia installata, esegui il nuovo installer. Per la versione portatile, chiudi Clockwork e sostituisci l’eseguibile. Clockwork può scaricare l’aggiornamento portatile (disattivato per impostazione predefinita; spunta **Controlla gli aggiornamenti all'avvio** in **Impostazioni**). I launcher in sandbox bloccano invio tasti, azioni del mouse, azioni finestra, attiva-se-in-esecuzione e volume (riceverai un avviso chiaro; il semplice «avvia programma» funziona comunque). Rimappare i tasti ed espandere il testo restano fuori ambito — quello è il mestiere di AutoHotkey.

## Per iniziare

1. Scegli il pacchetto adatto tra i file della versione su [Releases](https://github.com/rockbenben/Clockwork/releases).
   - **`Clockwork-<versione>-setup.exe`** — Installa Clockwork per l’utente corrente su x64 e include il runtime .NET.
   - **`Clockwork-<versione>-win-{x64,arm64}.zip`** — Include il runtime. Scarica ed estrai lo ZIP per la tua architettura.
   - **`Clockwork-<versione>-win-{x64,arm64}-needs-dotnet10.zip`** — ZIP compatto. Installa prima il [runtime desktop di .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) per la tua architettura.
2. Fai doppio clic per aprire le impostazioni. Gli esempi di promemoria e l’interruttore generale dei gesti del mouse sono inizialmente disattivati. Crea azioni nella libreria o dai modelli, quindi configura le relative voci.
3. Per eseguirlo a ogni accensione: nella scheda **Impostazioni** spunta **Avvia all'accesso** (registra un'operazione pianificata con diritti di amministratore, così niente valanga di richieste UAC all'avvio).

Poi se ne sta nell'area di notifica: doppio clic sull'icona per aprire la finestra, e il pulsante di chiusura la nasconde soltanto. Per uscire davvero, usa **Esci** dal clic destro sull'area di notifica.

> [!IMPORTANT]
> **L'exe non è firmato**, quindi al primo avvio SmartScreen mostra «Windows ha protetto il PC» — fai clic su **Ulteriori informazioni → Esegui comunque**. Anche un antivirus può segnalarlo: scrivere chiavi Run del registro e attività pianificate è esattamente ciò che fa un gestore dell'avvio — ed è anche ciò che fa il malware; dall'esterno non si distinguono. Se preferisci non accettarlo sulla fiducia, [compilalo tu](../../CONTRIBUTING.md) — stesso risultato, binario tuo. Ogni release include anche un `SHA256SUMS.txt` e un'attestazione di build GitHub: `gh attestation verify <file> -R rockbenben/Clockwork` dimostra che il download è stato compilato dalla CI di questo repository, non sul portatile di qualcuno.

**Guida completa** — ogni campo, ogni caso limite: [English](../USAGE.md) · [中文](../USAGE.zh.md)

## Suggerimenti

- **Modifica le azioni salvate** dalla pagina delle azioni. I promemoria usano una definizione condivisa o un contenuto privato.
- **Riordina le righe trascinandole.** Usa i comandi dell’editor composto per spostare passaggi e blocchi.
- **Prova la bozza prima di salvare.** Salva la libreria per pubblicare la definizione nelle voci condivise.
- **Duplicare crea un contenuto indipendente.** I riferimenti di pannello, scorciatoie, avvio e gesti si rimuovono separatamente; le dipendenze vengono mostrate prima dell’eliminazione.
- Fare doppio clic su `Clockwork.exe` apre solo la finestra; **non** riesegue l'elenco di avvio. Per quello usa **Riesegui elenco di avvio** dall'area di notifica. — chiede prima e mostra cosa rifarebbe questa esecuzione.

## Informazioni sul 365 Open Source Plan

Progetto **#020** del [365 Open Source Plan](https://github.com/rockbenben/365opensource) — una persona + l'IA, oltre 300 progetti open source in un anno.

[Proponi la tua idea →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
