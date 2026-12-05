<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Zet de repetitieve taken van je pc op de automatische piloot**

Start je apps automatisch bij het aanmelden · herinneringen op tijd · met één tik een hele routine uitvoeren

**[⬇ Downloaden voor Windows](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · **Nederlands** · [Português](README.pt.md) · [Русский](README.ru.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Clockwork-opstartlijst met verwijzingen naar gedeelde acties](../../assets/screenshot.png)

## Wat het doet

- 🚀 **Opstartlijst** — opent je dagelijkse apps op volgorde bij het aanmelden, met per stap een vertraging, weekdagvoorwaarde en vensterstijl; sluit, focust of dempt onderweg dingen. Stappen kunnen ook afhangen van wat de machine doet: alleen terwijl een app draait (of juist niet), alleen op netstroom of alleen op accu, alleen als een bestand of map bestaat.
- ⏰ **Geplande taken** — Plan herinneringen of voer een gedeelde actie of een bewerkbare actie uit die bij de taak is opgeslagen. Dezelfde opties zijn beschikbaar na **Ja**. Gebruik een tijdstip of gebeurtenissen zoals ontgrendelen, ontwaken of inactiviteit; nieuwe taken worden standaard eenmaal uitgevoerd. Snelle herinneringen in het systeemvak bieden 5–60 minuten.
- 🎛️ **Acties** — de hoofdlijst toont gedeelde definities uit de actiebibliotheek. Maak, bewerk of kopieer samengestelde acties, of combineer ze als verwijzingen. Panelen, sneltoetsen, opstarten en geplande taken gebruiken dezelfde runtime; tonen in het systeemvak voegt een aparte vermelding toe. Variabelen, parameterbindingen, If/Else en lussen vormen de gegevensstroom. Sjablonen inbegrepen.
- 🧹 **Opstartitems van het systeem** — alles op je pc dat automatisch opstart, in één lijst: schakel uit wat je niet nodig hebt (uitgeschakeld, niet verwijderd) of neem het over in je eigen opstartlijst.
- 🔌 **Poorten** — elke TCP-poort waarop wordt geluisterd, naast het proces dat hem bezet en het project waar hij vandaan komt: dubbelklik op een rij om `localhost:3000` in de browser te openen, rechtsklik om de poort vrij te geven, waarbij elk proces dat hem bezet met zijn onderliggende processen wordt beëindigd. Standaard verschijnen alleen diensten die vanuit je eigen projectmappen zijn gestart, zodat de vergeten dev-server niet bedolven raakt onder chat-apps en systeemservices.
- ⚡ **Snelpaneel** — één sneltoets (standaard `Ctrl+Alt+Space`) opent een tegelraster precies waar je muis al staat: je eigen acties, plus startlijst opnieuw uitvoeren, stoppen, niet storen en venster openen. Klik een tegel, of ga er met de pijltjestoetsen heen en druk op Enter; **Esc** of een klik ernaast sluit het. Het staat ook in het systeemvakmenu, dus de sneltoets wissen schakelt de sneltoets uit, niet de functie. Liever de muis? Zet **middelste knop vasthouden** aan en het opent zonder toetsenbord — een normale middelklik blijft werken. Paneelpagina's maak en orden je zelf in de paneelbeheerder, en elke tegel op een pagina is één handeling — scherm vergrendelen, dempen, een app starten, een URL openen en «een hele actiegroep uitvoeren» staan zo naast elkaar. Worden het veel pagina's, groepeer ze dan: **de bovenste rij kiest een categorie, de linkerkolom toont de pagina's van die categorie**, en beide sorteer je door te slepen; zonder categorieën staat alles onder *Zonder categorie* en verschijnt de categorierij helemaal niet. Gebruik je het helemaal niet? **Instellingen → Snelpaneel gebruiken** zet de functie zelf uit, sneltoets en middelste muisknop samen.
- 🖱️ **Muisgebaren** — gedeelde vormen met acht richtingen verwijzen naar bibliotheekacties in algemene of programmascènes. Teken, koppel en sla op. Programmaregels kunnen overerving vervangen of blokkeren; verwijderen herstelt die. Hoofdschakelaar standaard uit; stijlen, programma-uitsluitingen en luisterstatus beschikbaar. Wacht ongeveer 0,2 s voor slepen met rechts.

> **Stop wanneer je wilt** — de stopknop rechts in de tabbalk (alleen zichtbaar terwijl er iets loopt), systeemvak → **Lopende acties stoppen**, of de globale noodstop-sneltoets (standaard `Ctrl+Alt+Q`). Lange wachttijden worden afgekapt, niet uitgezeten.

## Vereisten

| Aspect | Detail |
| --- | --- |
| **Systeem** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Installatie** | x64-installatieprogramma of draagbaar ZIP-bestand voor x64 en ARM64 |
| **Beheerdersrechten** | Alleen voor «Bij aanmelden starten» en voor stappen die je markeert als **als beheerder uitvoeren** |
| **Jouw instellingen** | `clockwork.settings.json` + `clockwork.actions.json` naast de exe (of `%APPDATA%\Clockwork\` als die map bij de eerste start alleen-lezen was; daarna blijft hij waar hij terechtkwam) — er verlaat niets de machine |
| **Interface** | 18 talen en een licht / donker thema. De taal volgt bij de eerste start Windows; het thema begint donker en kan Windows volgen |

**Beperkingen.** Werk een geïnstalleerde versie bij met het nieuwe installatieprogramma. Sluit voor de draagbare versie Clockwork af en vervang het uitvoerbare bestand. Clockwork kan de draagbare update voor je downloaden (standaard uit; vink **Controleren op updates bij het opstarten** aan bij **Instellingen**). Sandbox-lanceerders blokkeren toetsen-versturen, muisacties, vensteracties, activeren-indien-actief en volume (je krijgt een duidelijke melding; het gewone «programma starten» werkt gewoon). Toetsen hertoewijzen en tekstuitbreiding vallen buiten de scope — dat is het werk van AutoHotkey.

## Aan de slag

1. Kies op [Releases](https://github.com/rockbenben/Clockwork/releases) het juiste bestand voor de gewenste versie.
   - **`Clockwork-<versie>-setup.exe`** — Installeert Clockwork voor de huidige gebruiker op x64, inclusief de .NET-runtime.
   - **`Clockwork-<versie>-win-{x64,arm64}.zip`** — Bevat de runtime. Download het ZIP-bestand voor je architectuur en pak het uit.
   - **`Clockwork-<versie>-win-{x64,arm64}-needs-dotnet10.zip`** — Kleiner ZIP-bestand. Installeer eerst de [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) voor je architectuur.
2. Dubbelklik om Instellingen te openen. Voorbeeldherinneringen en de hoofdschakelaar voor muisgebaren staan aanvankelijk uit. Maak acties in de bibliotheek of vanuit sjablonen en stel daarna de vermeldingen in.
3. Om hem bij elke keer opstarten uit te voeren: vink op het tabblad **Instellingen** **Bij aanmelden starten** aan (registreert een geplande taak met beheerdersrechten, dus geen stortvloed aan UAC-meldingen bij het opstarten).

Daarna zit hij in het systeemvak: dubbelklik op het pictogram om het venster te openen, en de sluitknop verbergt het alleen weer. Echt afsluiten doe je via **Afsluiten** in het rechtsklikmenu van het systeemvak.

> [!IMPORTANT]
> **De exe is niet ondertekend**, dus SmartScreen toont bij de eerste start «Windows heeft uw pc beschermd» — klik op **Meer informatie → Toch uitvoeren**. Ook een virusscanner kan aanslaan: Run-sleutels in het register en geplande taken schrijven is precies wat een opstartbeheerder doet — en ook wat malware doet; van buitenaf zijn ze niet te onderscheiden. Wil je dat niet op vertrouwen aannemen, [bouw hem dan zelf](../../CONTRIBUTING.md) — zelfde resultaat, je eigen binary. Elke release bevat ook een `SHA256SUMS.txt` en een GitHub-buildattestatie: `gh attestation verify <bestand> -R rockbenben/Clockwork` bewijst dat een download door de CI van deze repository is gebouwd — niet op iemands laptop.

**Volledige handleiding** — elk veld, elk randgeval: [English](../USAGE.md) · [中文](../USAGE.zh.md)

## Tips

- **Opgeslagen acties bewerken:** open de definitie op de actiepagina. Herinneringen gebruiken een gedeelde definitie of eigen inhoud.
- **Rijen verslepen om ze te ordenen.** Verplaats stappen en blokken met de knoppen van de samengestelde editor.
- **Probeer het concept vóór opslaan.** Sla de bibliotheek op om de definitie voor gedeelde vermeldingen te publiceren.
- **Dupliceren maakt zelfstandige inhoud.** Verwijzingen voor paneel, sneltoetsen, opstarten en gebaren zijn apart te verwijderen; afhankelijkheden worden vóór verwijdering getoond.
- Dubbelklikken op `Clockwork.exe` opent alleen het venster; het voert de opstartlijst **niet** opnieuw uit. Gebruik daarvoor **Opstartlijst opnieuw uitvoeren** in het systeemvak. — vraagt het eerst en toont wat deze run nogmaals zou doen.

## Over het 365 Open-Source Plan

Project **#020** van het [365 Open-Source Plan](https://github.com/rockbenben/365opensource) — één persoon + AI, 300+ opensourceprojecten in een jaar.

[Een verzoek indienen →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
